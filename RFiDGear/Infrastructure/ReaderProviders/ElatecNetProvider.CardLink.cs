#nullable enable
using Elatec.NET;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.Ultralight;

using Serilog;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is ElatecNetProvider.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class ElatecNetProvider
    {
        /// <summary>What the antenna shows when a session of an extension is opened: whether a tag answered, whether it is an ISO 14443-A tag, its UID and its SAK.</summary>
        /// <param name="TagFound">Whether a tag answered the search.</param>
        /// <param name="IsIso14443A">Whether the tag is an ISO 14443-A tag (the TWN4 calls them MIFARE).</param>
        /// <param name="Uid">The UID, hex, upper case, no separators; empty when there is no tag or the reader gave none.</param>
        /// <param name="Sak">The SAK of an ISO 14443-A tag, or <see langword="null"/> when the reader gave none.</param>
        internal readonly record struct CardLinkSighting(bool TagFound, bool IsIso14443A, string Uid, byte? Sak);

        /// <summary>
        /// One search of the antenna, and for an ISO 14443-A tag its SAK: nothing is sent to the tag but the search and the question for
        /// the SAK (what <c>ElatecTwn4Ports.SearchCardAsync</c> does first). Overridden by the tests, which have no reader.
        /// </summary>
        /// <returns>What was found.</returns>
        internal virtual async Task<CardLinkSighting> SearchCardForLinkAsync()
        {
            var tag = await readerDevice.SearchTagAsync().ConfigureAwait(false);

            if (tag == null)
            {
                return new CardLinkSighting(false, false, string.Empty, null);
            }

            var uid = tag.IDBytes is { Length: > 0 } bytes ? Convert.ToHexString(bytes) : string.Empty;

            if (tag.ChipType != ChipType.MIFARE)
            {
                return new CardLinkSighting(true, false, uid, null);
            }

            return new CardLinkSighting(true, true, uid, await readerDevice.ISO14443A_GetSakAsync().ConfigureAwait(false));
        }

        /// <summary>
        /// Sends one command to the tag that the last search found, as the reader frames ISO 14443-4 itself, and returns the answer with
        /// its status word. One call of the reader. Overridden by the tests.
        /// </summary>
        /// <param name="frame">The command APDU, at most 255 bytes (the reader takes one byte for the length).</param>
        /// <returns>The answer, or <see langword="null"/> when the reader gave none.</returns>
        internal virtual async Task<byte[]?> ExchangeIso14443_4Async(byte[] frame) => await readerDevice.ISO14443_4_TdxAsync(frame).ConfigureAwait(false);

        /// <inheritdoc />
        /// <remarks>
        /// The link holds the lock of the COM port from here until it is disposed: the periodic reader check, a read and every task wait
        /// for the session, and the session waits for none of them (it is not opened while one has the port: <c>Busy</c>). A search
        /// opens it, so the card is the one on the antenna now, and a tag that talks ISO 14443-4 (SAK bit 5) is carried through the
        /// frames of <c>ISO14443_4_Tdx</c>, as the SAM relay does. A tag with 4-byte pages is carried through the page engine of the
        /// Ultralight task, which tells the chip again before every call and refuses another chip than the one that was identified.
        /// </remarks>
        internal override async Task<CardLinkOpenResult> OpenCardLinkAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (!IsConnected)
            {
                return new CardLinkOpenResult(CardSessionOpenStatus.NoReader);
            }

            // Not waited for: a task dialog or a read that has the port says so, and a session that waited for it would hold the
            // reader of a user who is working with it.
            if (!_comPortLock.Wait(0))
            {
                return new CardLinkOpenResult(CardSessionOpenStatus.Busy);
            }

            var kept = false;
            try
            {
                var sighting = await SearchCardForLinkAsync().ConfigureAwait(false);

                if (!sighting.TagFound)
                {
                    return new CardLinkOpenResult(CardSessionOpenStatus.NoCard);
                }

                // A card of another technology (ISO 14443-B, ISO 15693, LEGIC) is no tag of the two kinds, and nothing is sent to it.
                if (!sighting.IsIso14443A)
                {
                    return new CardLinkOpenResult(CardSessionOpenStatus.CardNotSupported);
                }

                // A tag whose UID or SAK the reader could not give cannot be told, and the host binds a session to a UID.
                if (sighting.Uid.Length == 0 || sighting.Sak == null)
                {
                    return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
                }

                ICardLink link;

                if ((sighting.Sak.Value & 0x20) != 0)
                {
                    link = new ElatecCardLink(this, sighting.Uid, "ISO 14443-4", CardSessionKind.Iso14443Part4, new ElatecType4Link(this), null);
                }
                else
                {
                    var (error, map) = await DetectUltralightChipAsync(UltralightExpectation.Auto).ConfigureAwait(false);

                    if (error == ERROR.ProtocolConstraint)
                    {
                        // Not of the family, or a chip whose layout is not in the table: refused, not guessed at.
                        return new CardLinkOpenResult(CardSessionOpenStatus.CardNotSupported);
                    }

                    if (error != ERROR.NoError || map == null)
                    {
                        return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
                    }

                    link = new ElatecCardLink(this, sighting.Uid, map.Variant.ToString(), CardSessionKind.Type2, null, new ElatecType2Link(this, map));
                }

                kept = true;

                return new CardLinkOpenResult(CardSessionOpenStatus.Opened, link);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                // Only the type: the text of the reader library can hold a UID or the name of the port.
                Log.ForContext<ElatecNetProvider>().Warning("Elatec: opening a card session failed. {ExceptionType}", e.GetType().Name);

                return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
            }
            finally
            {
                if (!kept)
                {
                    _comPortLock.Release();
                }
            }
        }

        /// <summary>Lets go of the lock of the port when a session ends. Called once by the link.</summary>
        internal void ReleaseCardLink() => _comPortLock.Release();
    }

    /// <summary>
    /// The link of a session on a TWN4: it owns the lock of the COM port that <see cref="ElatecNetProvider.OpenCardLinkAsync"/> took, and
    /// gives it back once when it is disposed.
    /// </summary>
    internal sealed class ElatecCardLink : ICardLink
    {
        private readonly ElatecNetProvider _reader;
        private int _disposed;

        public ElatecCardLink(ElatecNetProvider reader, string uid, string chipTypeName, CardSessionKind kind, IType4Link? type4, IType2Link? type2)
        {
            _reader = reader;
            Uid = uid;
            ChipTypeName = chipTypeName;
            Kind = kind;
            Type4 = type4;
            Type2 = type2;
        }

        /// <inheritdoc/>
        public string Uid { get; }

        /// <inheritdoc/>
        public string ChipTypeName { get; }

        /// <inheritdoc/>
        public CardSessionKind Kind { get; }

        /// <inheritdoc/>
        public IType4Link? Type4 { get; }

        /// <inheritdoc/>
        public IType2Link? Type2 { get; }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _reader.ReleaseCardLink();
            }
        }
    }

    /// <summary>Carries the frames of an ISO 14443-4 tag through <c>ISO14443_4_Tdx</c> of the TWN4; the session holds the lock of the port.</summary>
    internal sealed class ElatecType4Link : IType4Link
    {
        private readonly ElatecNetProvider _reader;

        public ElatecType4Link(ElatecNetProvider reader)
        {
            _reader = reader;
        }

        /// <inheritdoc/>
        public Task<byte[]?> TransceiveAsync(byte[] command)
        {
            ArgumentNullException.ThrowIfNull(command);

            // The reader takes one byte for the length of the frame; the host never builds a longer one.
            return command.Length > byte.MaxValue
                ? Task.FromResult<byte[]?>(null)
                : _reader.ExchangeIso14443_4Async(command);
        }
    }

    /// <summary>
    /// Reads and writes the pages of a Type 2 tag through the page engine of the Ultralight task. The engine tells the chip again before
    /// each call and checks it against the one that was identified (a tag that was swapped for another kind is refused), refuses the
    /// pages that are not user memory a second time (the host has done it before), and reads every page it wrote back once.
    /// </summary>
    internal sealed class ElatecType2Link : IType2Link
    {
        private readonly ElatecNetProvider _reader;
        private readonly UltralightExpectation _expected;

        public ElatecType2Link(ElatecNetProvider reader, UltralightMemoryMap map)
        {
            _reader = reader;
            Map = map;

            // The numbers of the two enums are the same by design (and by a test).
            _expected = (UltralightExpectation)(int)map.Variant;
        }

        /// <inheritdoc/>
        public UltralightMemoryMap? Map { get; }

        /// <inheritdoc/>
        public async Task<CardLinkAnswer> ReadPagesAsync(int firstPage, int pageCount) =>
            Answer(await _reader.RunUltralightUnderLockAsync(UltralightRequest.ForRead(UltralightAccess.Open(_expected), firstPage, pageCount)).ConfigureAwait(false));

        /// <inheritdoc/>
        public async Task<CardLinkAnswer> WritePageAsync(int page, byte[] data) =>
            Answer(await _reader.RunUltralightUnderLockAsync(UltralightRequest.ForWrite(UltralightAccess.Open(_expected), page, data)).ConfigureAwait(false));

        // What the TWN4 says is a normalized error, not a status word: a refusal of the chip (it said no, and is still there) is
        // "security status not satisfied", a call that cannot be made to this chip is "conditions of use not satisfied", and a
        // write that the reader's own read-back found different has no cause to name. Everything else (no tag, a fault of the
        // reader) is no answer.
        private static CardLinkAnswer Answer(UltralightResult result)
        {
            switch (result.Error)
            {
                case ERROR.NoError:
                    return CardLinkAnswer.Success(result.Data);

                case ERROR.PermissionDenied:
                case ERROR.AuthFailure:
                    return new CardLinkAnswer(true, LinkStatusWords.SecurityStatusNotSatisfied, null);

                case ERROR.ProtocolConstraint:
                    return new CardLinkAnswer(true, LinkStatusWords.ConditionsOfUseNotSatisfied, null);

                case ERROR.Unknown:
                    return new CardLinkAnswer(true, LinkStatusWords.NoPreciseDiagnosis, null);

                default:
                    return CardLinkAnswer.NoAnswer();
            }
        }
    }
}
