#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure.Ultralight;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ExtensionHost
{
    /// <summary>
    /// Serializes the calls of one session (two frames never overlap on the card) and closes it. <see cref="Close"/> waits for a
    /// frame that is on the wire, so the reader is never given back while a command is still being exchanged.
    /// </summary>
    [SuppressMessage("Major Bug", "S2931:Classes with IDisposable members should implement IDisposable", Justification = "The semaphore is never used through its wait handle, so it holds no operating system resource that would have to be released.")]
    internal sealed class CardSessionCalls
    {
        private readonly SemaphoreSlim _calls = new SemaphoreSlim(1, 1);
        private bool _closed;

        /// <summary>Runs one call after the one before it has ended, or answers that the session is closed.</summary>
        /// <param name="operation">The call; it runs with the session open and nothing else running.</param>
        /// <param name="ct">Cancels the wait for the turn, and the call if it has not started.</param>
        /// <returns>The answer of the call, or <see cref="CardIoStatus.SessionClosed"/>.</returns>
        public async Task<CardIoResult> RunAsync(Func<Task<CardIoResult>> operation, CancellationToken ct)
        {
            await _calls.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_closed)
                {
                    return new CardIoResult(CardIoStatus.SessionClosed);
                }

                ct.ThrowIfCancellationRequested();

                return await operation().ConfigureAwait(false);
            }
            finally
            {
                _calls.Release();
            }
        }

        /// <summary>Closes the session once the call that is running has ended; calls that come later answer that it is closed.</summary>
        public void Close()
        {
            _calls.Wait();
            try
            {
                _closed = true;
            }
            finally
            {
                _calls.Release();
            }
        }
    }

    /// <summary>
    /// The only ISO 7816-4 frames an extension can cause, built from numbers: the class byte is always 00, the instructions are
    /// SELECT (A4), READ BINARY (B0) and UPDATE BINARY (D6), and nothing in a frame comes from the caller but a file identifier,
    /// an offset and data of limited length.
    /// </summary>
    internal static class Type4Frames
    {
        /// <summary>The largest chunk of data in one READ BINARY or UPDATE BINARY (the limit of a short APDU that every reader takes, with room for the header).</summary>
        public const int MaxChunk = 240;

        /// <summary>The largest offset that P1 and P2 can carry (the top bit of P1 selects a short file identifier instead).</summary>
        public const int MaxOffset = 0x7FFF;

        /// <summary>The identifier of the capability container file, which extensions never write.</summary>
        public const int CapabilityContainerFileId = 0xE103;

        private static readonly byte[] DfNameVersion2 = { 0xD2, 0x76, 0x00, 0x00, 0x85, 0x01, 0x01 };
        private static readonly byte[] DfNameVersion1 = { 0xD2, 0x76, 0x00, 0x00, 0x85, 0x01, 0x00 };

        /// <summary>SELECT by DF name: <c>00 A4 04 00 07 name 00</c>.</summary>
        /// <param name="version">The mapping version, which names the application.</param>
        /// <returns>The frame, or <c>null</c> when the value is no <see cref="Type4MappingVersion"/>.</returns>
        public static byte[]? SelectNdefApplication(Type4MappingVersion version)
        {
            var name = version switch
            {
                Type4MappingVersion.Version2 => DfNameVersion2,
                Type4MappingVersion.Version1 => DfNameVersion1,
                _ => null,
            };

            if (name == null)
            {
                return null;
            }

            var frame = new byte[5 + name.Length + 1];
            frame[0] = 0x00;
            frame[1] = 0xA4;
            frame[2] = 0x04;
            frame[3] = 0x00;
            frame[4] = (byte)name.Length;
            Array.Copy(name, 0, frame, 5, name.Length);
            frame[^1] = 0x00;

            return frame;
        }

        /// <summary>SELECT by file identifier without answer data: <c>00 A4 00 0C 02 id</c>.</summary>
        /// <param name="fileId">The identifier, 0 to 0xFFFF.</param>
        /// <returns>The frame.</returns>
        public static byte[] SelectFile(int fileId) => new byte[] { 0x00, 0xA4, 0x00, 0x0C, 0x02, (byte)((fileId >> 8) & 0xFF), (byte)(fileId & 0xFF) };

        /// <summary>READ BINARY: <c>00 B0 offset(2) length</c>.</summary>
        /// <param name="offset">The offset, 0 to <see cref="MaxOffset"/>.</param>
        /// <param name="length">The length, 1 to <see cref="MaxChunk"/>.</param>
        /// <returns>The frame.</returns>
        public static byte[] ReadBinary(int offset, int length) => new byte[] { 0x00, 0xB0, (byte)((offset >> 8) & 0xFF), (byte)(offset & 0xFF), (byte)(length & 0xFF) };

        /// <summary>UPDATE BINARY: <c>00 D6 offset(2) length data</c>.</summary>
        /// <param name="offset">The offset, 0 to <see cref="MaxOffset"/>.</param>
        /// <param name="data">The data, 1 to <see cref="MaxChunk"/> bytes.</param>
        /// <returns>The frame.</returns>
        public static byte[] UpdateBinary(int offset, ReadOnlySpan<byte> data)
        {
            var frame = new byte[5 + data.Length];
            frame[0] = 0x00;
            frame[1] = 0xD6;
            frame[2] = (byte)((offset >> 8) & 0xFF);
            frame[3] = (byte)(offset & 0xFF);
            frame[4] = (byte)(data.Length & 0xFF);
            data.CopyTo(frame.AsSpan(5));

            return frame;
        }

        /// <summary>Whether a file identifier is one that extensions may select: not 0000, 3F00, 3FFF, FFFF (reserved by ISO 7816-4) and not E102 (reserved by the NFC Forum).</summary>
        /// <param name="fileId">The identifier.</param>
        /// <returns><c>true</c> when it may be selected.</returns>
        public static bool IsSelectableFileId(int fileId) =>
            fileId > 0x0000 && fileId < 0xFFFF && fileId != 0x3F00 && fileId != 0x3FFF && fileId != 0xE102;
    }

    /// <summary>
    /// <see cref="IType4TagSession"/> on a <see cref="IType4Link"/>: checks every call against the limits of the contract, builds
    /// the frame, sends it once and turns the answer into a <see cref="CardIoResult"/>.
    /// </summary>
    internal sealed class Type4TagSessionImpl : IType4TagSession
    {
        private readonly IType4Link _link;
        private readonly CardSessionCalls _calls;

        // The state of the card as the session left it: the application that was selected and the file that was selected.
        private bool _applicationSelected;
        private int _selectedFile = -1;

        public Type4TagSessionImpl(IType4Link link, CardSessionCalls calls)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
        }

        /// <inheritdoc/>
        public int MaxChunkLength => Type4Frames.MaxChunk;

        /// <inheritdoc/>
        public Task<CardIoResult> SelectNdefApplicationAsync(Type4MappingVersion version = Type4MappingVersion.Version2, CancellationToken ct = default)
        {
            return _calls.RunAsync(async () =>
            {
                var frame = Type4Frames.SelectNdefApplication(version);
                if (frame == null)
                {
                    return new CardIoResult(CardIoStatus.NotAllowed);
                }

                // A select that fails leaves nothing selected, whatever the card remembers.
                _applicationSelected = false;
                _selectedFile = -1;

                var result = await ExchangeAsync(frame).ConfigureAwait(false);
                _applicationSelected = result.IsOk;

                return result;
            }, ct);
        }

        /// <inheritdoc/>
        public Task<CardIoResult> SelectFileAsync(int fileId, CancellationToken ct = default)
        {
            return _calls.RunAsync(async () =>
            {
                if (fileId < 0 || fileId > 0xFFFF)
                {
                    return new CardIoResult(CardIoStatus.OutOfRange);
                }

                if (!Type4Frames.IsSelectableFileId(fileId))
                {
                    return new CardIoResult(CardIoStatus.NotAllowed);
                }

                if (!_applicationSelected)
                {
                    return new CardIoResult(CardIoStatus.OutOfOrder);
                }

                _selectedFile = -1;

                var result = await ExchangeAsync(Type4Frames.SelectFile(fileId)).ConfigureAwait(false);
                if (result.IsOk)
                {
                    _selectedFile = fileId;
                }

                return result;
            }, ct);
        }

        /// <inheritdoc/>
        public Task<CardIoResult> ReadBinaryAsync(int offset, int length, CancellationToken ct = default)
        {
            return _calls.RunAsync(async () =>
            {
                if (offset < 0 || offset > Type4Frames.MaxOffset || length < 1 || length > Type4Frames.MaxChunk)
                {
                    return new CardIoResult(CardIoStatus.OutOfRange);
                }

                if (_selectedFile < 0)
                {
                    return new CardIoResult(CardIoStatus.OutOfOrder);
                }

                return await ExchangeAsync(Type4Frames.ReadBinary(offset, length)).ConfigureAwait(false);
            }, ct);
        }

        /// <inheritdoc/>
        public Task<CardIoResult> UpdateBinaryAsync(int offset, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            // The data is copied before the call is queued: the caller may reuse its buffer as soon as this method returns.
            var copy = data.ToArray();

            return _calls.RunAsync(async () =>
            {
                if (offset < 0 || offset > Type4Frames.MaxOffset || copy.Length < 1 || copy.Length > Type4Frames.MaxChunk)
                {
                    return new CardIoResult(CardIoStatus.OutOfRange);
                }

                if (_selectedFile < 0)
                {
                    return new CardIoResult(CardIoStatus.OutOfOrder);
                }

                if (_selectedFile == Type4Frames.CapabilityContainerFileId)
                {
                    return new CardIoResult(CardIoStatus.NotAllowed);
                }

                return await ExchangeAsync(Type4Frames.UpdateBinary(offset, copy)).ConfigureAwait(false);
            }, ct);
        }

        // One attempt: the frame goes out once, whatever comes back.
        private async Task<CardIoResult> ExchangeAsync(byte[] frame)
        {
            byte[]? answer;
            try
            {
                answer = await _link.TransceiveAsync(frame).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Every exception of a link, a cancellation too: the link gets no token of the caller (the caller's token is looked at
                // before anything is sent), so a cancellation that comes out of it is a link that gave up, for example on a time limit
                // of its own, after the frame may have gone out. It must end as an unknown outcome and not as a cancelled call.
                // The type of the exception is all the log may hold of it (a link may carry card data in its text).
                Serilog.Log.ForContext<Type4TagSessionImpl>().Warning("A Type 4 link threw. {ExceptionType}", ex.GetType().Name);
                return new CardIoResult(CardIoStatus.TransportError);
            }

            if (answer == null || answer.Length < 2)
            {
                return new CardIoResult(CardIoStatus.TransportError);
            }

            var statusWord = (answer[^2] << 8) | answer[^1];
            var data = new byte[answer.Length - 2];
            Array.Copy(answer, data, data.Length);

            return statusWord == 0x9000
                ? new CardIoResult(CardIoStatus.Ok, statusWord, data)
                : new CardIoResult(CardIoStatus.CardStatus, statusWord, data);
        }
    }

    /// <summary>
    /// <see cref="IType2TagSession"/> on a <see cref="IType2Link"/>: reads only where a read gives the pages themselves, writes only
    /// to user pages of a chip whose layout is known (the decision is <see cref="UltralightWritePolicy"/>, without the opt-in for
    /// protected pages), and reads every written page back once.
    /// </summary>
    internal sealed class Type2TagSessionImpl : IType2TagSession
    {
        /// <summary>The largest number of pages one read takes.</summary>
        public const int MaxPagesPerRead = 64;

        private readonly IType2Link _link;
        private readonly CardSessionCalls _calls;
        private readonly UltralightMemoryMap? _map;

        public Type2TagSessionImpl(IType2Link link, CardSessionCalls calls)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _map = link.Map;
            Chip = _map == null
                ? Type2ChipInfo.Unidentified
                : new Type2ChipInfo(link.ChipName ?? NameOf(_map.Variant), _map.PageCount, UltralightMemoryMap.FirstUserPage, _map.LastUserPage);
        }

        /// <inheritdoc/>
        public Type2ChipInfo Chip { get; }

        /// <inheritdoc/>
        public int MaxReadPages => MaxPagesPerRead;

        /// <inheritdoc/>
        public Task<CardIoResult> ReadPagesAsync(int firstPage, int pageCount, CancellationToken ct = default)
        {
            return _calls.RunAsync(async () =>
            {
                if (pageCount < 1 || pageCount > MaxPagesPerRead || firstPage < 0 || !IsReadable(firstPage, pageCount))
                {
                    return new CardIoResult(CardIoStatus.OutOfRange);
                }

                var answer = await ExchangeAsync(() => _link.ReadPagesAsync(firstPage, pageCount)).ConfigureAwait(false);
                if (!answer.Answered)
                {
                    return new CardIoResult(CardIoStatus.TransportError);
                }

                if (answer.StatusWord != 0x9000)
                {
                    return new CardIoResult(CardIoStatus.CardStatus, answer.StatusWord);
                }

                // A link that returns another amount than was asked for has failed: the pages would be shifted.
                return answer.Data.Length == pageCount * UltralightMemoryMap.PageSize
                    ? new CardIoResult(CardIoStatus.Ok, answer.StatusWord, answer.Data)
                    : new CardIoResult(CardIoStatus.TransportError);
            }, ct);
        }

        /// <inheritdoc/>
        public Task<CardIoResult> WritePageAsync(int page, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            var copy = data.ToArray();

            return _calls.RunAsync(async () =>
            {
                if (copy.Length != UltralightMemoryMap.PageSize)
                {
                    return new CardIoResult(CardIoStatus.OutOfRange);
                }

                if (_map == null)
                {
                    return new CardIoResult(CardIoStatus.ChipNotIdentified);
                }

                var decision = UltralightWritePolicy.Check(_map, page, 1, allowProtectedPages: false);
                if (!decision.IsAllowed)
                {
                    return new CardIoResult(decision.Violation == UltralightWriteViolation.ProtectedPage ? CardIoStatus.NotAllowed : CardIoStatus.OutOfRange);
                }

                var written = await ExchangeAsync(() => _link.WritePageAsync(page, copy)).ConfigureAwait(false);
                if (!written.Answered)
                {
                    return new CardIoResult(CardIoStatus.TransportError);
                }

                if (written.StatusWord != 0x9000)
                {
                    return new CardIoResult(CardIoStatus.CardStatus, written.StatusWord);
                }

                // One read-back, which is the only check that the tag holds what was meant. If it cannot be made, nothing is known.
                var back = await ExchangeAsync(() => _link.ReadPagesAsync(page, 1)).ConfigureAwait(false);
                if (!back.Answered || back.StatusWord != 0x9000 || back.Data.Length != UltralightMemoryMap.PageSize)
                {
                    return new CardIoResult(CardIoStatus.TransportError);
                }

                return back.Data.AsSpan().SequenceEqual(copy)
                    ? new CardIoResult(CardIoStatus.Ok, 0x9000)
                    : new CardIoResult(CardIoStatus.ReadBackMismatch, -1, back.Data);
            }, ct);
        }

        // The layout is known: only pages that a read gives as themselves. It is not: any page a Type 2 chip can have; a read of
        // the end of the chip is refused by the tag, and a read changes nothing.
        private bool IsReadable(int firstPage, int pageCount)
        {
            return _map != null
                ? _map.ContainsReadableRange(firstPage, pageCount)
                : firstPage <= UltralightMemoryMap.MaxPageCount - pageCount;
        }

        private static async Task<CardLinkAnswer> ExchangeAsync(Func<Task<CardLinkAnswer>> call)
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // As for Type 4: a cancellation that comes out of a link, also during the read-back of a write, is a failure of the
                // link with an unknown outcome, never a cancelled call.
                Serilog.Log.ForContext<Type2TagSessionImpl>().Warning("A Type 2 link threw. {ExceptionType}", ex.GetType().Name);
                return CardLinkAnswer.NoAnswer();
            }
        }

        private static string NameOf(UltralightVariant variant)
        {
            return variant switch
            {
                UltralightVariant.Plain => "MIFARE Ultralight",
                UltralightVariant.C => "MIFARE Ultralight C",
                UltralightVariant.Ev1Mf0ul11 => "MIFARE Ultralight EV1 (MF0UL11)",
                UltralightVariant.Ev1Mf0ul21 => "MIFARE Ultralight EV1 (MF0UL21)",
                UltralightVariant.Ntag213 => "NTAG213",
                UltralightVariant.Ntag215 => "NTAG215",
                UltralightVariant.Ntag216 => "NTAG216",
                _ => variant.ToString(),
            };
        }
    }
}
