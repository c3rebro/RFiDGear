#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.Ultralight;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>The bytes of a hex text, for readable frames in tests.</summary>
    internal static class Hex
    {
        public static byte[] Bytes(string text) => Convert.FromHexString(text.Replace(" ", string.Empty));

        public static string Text(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);
    }

    /// <summary>
    /// An ISO 14443-4 link that answers from a function and records every frame it was given. It can hold a frame until the test
    /// lets it go, to look at what a session does while a frame is on the wire.
    /// </summary>
    internal sealed class ScriptedType4Link : IType4Link
    {
        private readonly Func<byte[], byte[]?> _answer;
        private readonly object _lock = new object();
        private int _running;

        public ScriptedType4Link(Func<byte[], byte[]?> answer)
        {
            _answer = answer;
        }

        /// <summary>The frames in the order they were sent, as hex.</summary>
        public List<string> Sent { get; } = new List<string>();

        /// <summary>The largest number of frames that were on the wire at the same time.</summary>
        public int MaxConcurrent { get; private set; }

        /// <summary>When set, a frame waits for this task before it is answered.</summary>
        public Task? Hold { get; set; }

        /// <summary>Set when the first frame is on the wire (and held).</summary>
        public TaskCompletionSource<bool> FrameOnTheWire { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<byte[]?> TransceiveAsync(byte[] command)
        {
            lock (_lock)
            {
                Sent.Add(Hex.Text(command));
                _running++;
                MaxConcurrent = Math.Max(MaxConcurrent, _running);
            }

            FrameOnTheWire.TrySetResult(true);
            try
            {
                if (Hold != null)
                {
                    await Hold.ConfigureAwait(false);
                }

                return _answer(command);
            }
            finally
            {
                lock (_lock)
                {
                    _running--;
                }
            }
        }

        /// <summary>The usual tag: every frame is answered 9000 with the given data, or the given status for a prefix.</summary>
        public static ScriptedType4Link Always9000(byte[]? data = null) => new ScriptedType4Link(_ => (data ?? Array.Empty<byte>()).Concat(new byte[] { 0x90, 0x00 }).ToArray());
    }

    /// <summary>
    /// A Type 2 chip in memory: reads wrap nothing, a read past the end answers 6A82, and every write is recorded. The knobs break a
    /// write or its read-back, so the failure rows can be tried.
    /// </summary>
    internal sealed class SimulatedType2Link : IType2Link
    {
        private readonly byte[] _memory;

        public SimulatedType2Link(UltralightMemoryMap? map, int pages)
        {
            Map = map;
            _memory = new byte[pages * 4];
        }

        public UltralightMemoryMap? Map { get; }

        public List<int> Reads { get; } = new List<int>();

        public List<(int Page, string Data)> Writes { get; } = new List<(int Page, string Data)>();

        /// <summary>Nothing is answered at all (a card that is gone).</summary>
        public bool Silent { get; set; }

        /// <summary>The tag refuses every write with this status word, when set.</summary>
        public int? RefuseWritesWith { get; set; }

        /// <summary>A write is taken but stored with the first byte changed.</summary>
        public bool CorruptWrites { get; set; }

        /// <summary>The read that follows a write finds no answer.</summary>
        public bool DropReadBack { get; set; }

        /// <summary>Reads answer with this many bytes too few.</summary>
        public int ShortenReadsBy { get; set; }

        public bool Throws { get; set; }

        /// <summary>The link gives up with a cancellation (a time limit of its own) instead of answering a write.</summary>
        public bool CancelsOnWrite { get; set; }

        /// <summary>The link gives up with a cancellation on the read that follows a write.</summary>
        public bool CancelsOnReadBack { get; set; }

        public byte[] Memory => _memory;

        public Task<CardLinkAnswer> ReadPagesAsync(int firstPage, int pageCount)
        {
            if (Throws)
            {
                throw new InvalidOperationException("card data: 04 7D 03 B2");
            }

            Reads.Add(firstPage);
            if (CancelsOnReadBack && Writes.Count > 0)
            {
                throw new TaskCanceledException("the link gave up");
            }

            if (Silent || (DropReadBack && Writes.Count > 0))
            {
                return Task.FromResult(CardLinkAnswer.NoAnswer());
            }

            if (firstPage + pageCount > _memory.Length / 4)
            {
                return Task.FromResult(new CardLinkAnswer(true, 0x6A82, null));
            }

            var data = _memory.Skip(firstPage * 4).Take(pageCount * 4 - ShortenReadsBy).ToArray();

            return Task.FromResult(CardLinkAnswer.Success(data));
        }

        public Task<CardLinkAnswer> WritePageAsync(int page, byte[] data)
        {
            if (Throws)
            {
                throw new InvalidOperationException("card data: 04 7D 03 B2");
            }

            Writes.Add((page, Hex.Text(data)));
            if (CancelsOnWrite)
            {
                throw new TaskCanceledException("the link gave up");
            }

            if (Silent)
            {
                return Task.FromResult(CardLinkAnswer.NoAnswer());
            }

            if (RefuseWritesWith != null)
            {
                return Task.FromResult(new CardLinkAnswer(true, RefuseWritesWith.Value, null));
            }

            Array.Copy(data, 0, _memory, page * 4, 4);
            if (CorruptWrites)
            {
                _memory[page * 4] ^= 0xFF;
            }

            return Task.FromResult(CardLinkAnswer.Success());
        }
    }

    /// <summary>A link that wraps one of the scripted links and records that it was disposed.</summary>
    internal sealed class TestCardLink : ICardLink
    {
        public TestCardLink(string uid, CardSessionKind kind, IType4Link? type4 = null, IType2Link? type2 = null, string chipTypeName = "TestChip")
        {
            Uid = uid;
            Kind = kind;
            Type4 = type4;
            Type2 = type2;
            ChipTypeName = chipTypeName;
        }

        public string Uid { get; }

        public string ChipTypeName { get; }

        public CardSessionKind Kind { get; }

        public IType4Link? Type4 { get; }

        public IType2Link? Type2 { get; }

        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    /// <summary>A provider that answers from a function and counts its calls.</summary>
    internal sealed class ScriptedCardLinkProvider : ICardLinkProvider
    {
        private readonly Func<CancellationToken, Task<CardLinkOpenResult>> _open;

        public ScriptedCardLinkProvider(Func<CancellationToken, Task<CardLinkOpenResult>> open)
        {
            _open = open;
        }

        public ScriptedCardLinkProvider(TestCardLink link)
            : this(_ => Task.FromResult(new CardLinkOpenResult(CardSessionOpenStatus.Opened, link)))
        {
        }

        public int Calls { get; private set; }

        public Task<CardLinkOpenResult> OpenAsync(CancellationToken ct)
        {
            Calls++;

            return _open(ct);
        }
    }
}
