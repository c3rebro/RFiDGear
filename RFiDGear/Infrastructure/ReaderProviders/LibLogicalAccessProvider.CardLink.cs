#nullable enable
using LibLogicalAccess;
using LibLogicalAccess.Reader;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Services.Sam;

using Serilog;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is LibLogicalAccessProvider.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class LibLogicalAccessProvider
    {
        // The pseudo-APDU of PC/SC (part 3, supplemental) that makes the reader answer with the UID of the card from its own data.
        private static readonly byte[] GetUidApdu = { 0xFF, 0xCA, 0x00, 0x00, 0x00 };

        /// <summary>What the PC/SC reader found when it connected for a session of an extension.</summary>
        /// <param name="Status"><see cref="CardSessionOpenStatus.Opened"/> when a card is connected; otherwise why there is none.</param>
        /// <param name="Atr">The ATR of the card.</param>
        /// <param name="Uid">The UID, hex, upper case, no separators; empty when neither the library nor the reader gave one.</param>
        /// <param name="ChipTypeName">What LibLogicalAccess calls the chip (for display only).</param>
        /// <param name="Transport">The way to send APDUs to the connected card, which keeps every status word.</param>
        internal readonly record struct PcscLinkSighting(CardSessionOpenStatus Status, byte[]? Atr, string Uid, string ChipTypeName, ISamTransport? Transport);

        /// <summary>
        /// Connects to the card that is on the reader (a fresh session: nothing of an earlier one is used, every step is looked at) and
        /// says what it found. The work of LibLogicalAccess is all here; the decisions are the caller's. Overridden by the tests.
        /// </summary>
        /// <returns>What was found; a fault of the reader is an exception.</returns>
        internal virtual async Task<PcscLinkSighting> ConnectForCardLinkAsync()
        {
            if (readerUnit == null)
            {
                return new PcscLinkSighting(CardSessionOpenStatus.NoReader, null, string.Empty, string.Empty, null);
            }

            if (!await ConnectToAFreshChipAsync(rethrowFaults: true).ConfigureAwait(false))
            {
                return new PcscLinkSighting(CardSessionOpenStatus.NoCard, null, string.Empty, string.Empty, null);
            }

            return await Task.Run(() =>
            {
                var atr = (readerUnit as PCSCReaderUnit)?.getATR()?.ToArray();
                var chip = readerUnit.getSingleChip();
                var dataTransport = readerUnit.getDefaultReaderCardAdapter()?.getDataTransport();

                if (atr == null || atr.Length == 0 || chip == null || dataTransport == null)
                {
                    return new PcscLinkSighting(CardSessionOpenStatus.Failed, null, string.Empty, string.Empty, null);
                }

                var transport = new LlaApduTransport(dataTransport);
                var uid = UidOf(chip, transport);

                return new PcscLinkSighting(CardSessionOpenStatus.Opened, atr, uid, chip.getCardType() ?? string.Empty, transport);
            }).ConfigureAwait(false);
        }

        // The library's own identifier first (what every read of the application shows); a card whose type it does not know may give none,
        // and then the reader is asked, which every PC/SC reader that has a contactless antenna answers itself.
        private static string UidOf(Chip chip, ISamTransport transport)
        {
            var identifier = chip.getChipIdentifier()?.ToArray();

            if (identifier is { Length: > 0 })
            {
                return Convert.ToHexString(identifier);
            }

            var answer = transport.Exchange(GetUidApdu);

            return answer.Length > 2 && answer[^2] == 0x90 && answer[^1] == 0x00
                ? Convert.ToHexString(answer, 0, answer.Length - 2)
                : string.Empty;
        }

        /// <summary>Lets go of the card after a session, so that the next operation starts from a card session that it makes itself. Best effort. Overridden by the tests.</summary>
        internal virtual void DisconnectAfterCardLink()
        {
            try
            {
                readerUnit?.disconnect();
            }
            catch (Exception e)
            {
                Log.ForContext<LibLogicalAccessProvider>().Debug("PC/SC disconnect after a card session failed ({ExceptionType}).", e.GetType().Name);
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// The link holds the session gate of the provider from here until it is disposed: a read of the chip, a page operation and a SAM
        /// relay wait for it, and a session is not opened while one of them runs (<c>Busy</c>, nothing is waited for). The reader is
        /// connected afresh, and the ATR says what the card is: a card that talks ISO 14443-4 is carried through the data transport of
        /// LibLogicalAccess (which keeps every status word, unlike the adapter, whose <c>sendCommand</c> throws for all but 9000). A tag
        /// of ISO 14443-A part 3 (an Ultralight, an NTAG) is not carried yet: the PC/SC reader answers that it cannot give a session on
        /// it until the link for such tags exists.
        /// </remarks>
        internal override async Task<CardLinkOpenResult> OpenCardLinkAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (!pcscSessionGate.Wait(0))
            {
                return new CardLinkOpenResult(CardSessionOpenStatus.Busy);
            }

            var kept = false;
            var connected = false;
            try
            {
                var sighting = await ConnectForCardLinkAsync().ConfigureAwait(false);

                if (sighting.Status != CardSessionOpenStatus.Opened)
                {
                    return new CardLinkOpenResult(sighting.Status);
                }

                connected = true;

                // A card without an UID cannot be bound to the card that the person was shown.
                if (sighting.Uid.Length == 0 || sighting.Transport == null)
                {
                    return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
                }

                switch (PcscCardAtr.KindOf(sighting.Atr))
                {
                    case PcscCardKind.Iso14443Part4:
                        kept = true;

                        return new CardLinkOpenResult(
                            CardSessionOpenStatus.Opened,
                            new PcscCardLink(this, sighting.Uid, string.IsNullOrEmpty(sighting.ChipTypeName) ? "ISO 14443-4" : sighting.ChipTypeName, new PcscType4Link(sighting.Transport)));

                    case PcscCardKind.StorageTag:
                        // A Type 2 tag (or a Classic card) on a PC/SC reader: the pages are reached with other commands (the PC/SC
                        // pseudo-APDUs), and that link does not exist yet.
                        return new CardLinkOpenResult(CardSessionOpenStatus.ReaderNotSupported);

                    default:
                        return new CardLinkOpenResult(CardSessionOpenStatus.CardNotSupported);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                // Only the type: the text of the library can hold the name of the reader or the UID.
                Log.ForContext<LibLogicalAccessProvider>().Warning("PC/SC: opening a card session failed. {ExceptionType}", e.GetType().Name);

                return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
            }
            finally
            {
                if (!kept)
                {
                    if (connected)
                    {
                        DisconnectAfterCardLink();
                    }

                    pcscSessionGate.Release();
                }
            }
        }

        /// <summary>Ends a session: lets go of the card and gives back the session gate. Called once by the link.</summary>
        internal void ReleaseCardLink()
        {
            try
            {
                DisconnectAfterCardLink();
            }
            finally
            {
                pcscSessionGate.Release();
            }
        }
    }

    /// <summary>The link of a session on a PC/SC reader: it owns the session gate of the provider and gives it back once when it is disposed.</summary>
    internal sealed class PcscCardLink : ICardLink
    {
        private readonly LibLogicalAccessProvider _reader;
        private int _disposed;

        public PcscCardLink(LibLogicalAccessProvider reader, string uid, string chipTypeName, IType4Link type4)
        {
            _reader = reader;
            Uid = uid;
            ChipTypeName = chipTypeName;
            Type4 = type4;
        }

        /// <inheritdoc/>
        public string Uid { get; }

        /// <inheritdoc/>
        public string ChipTypeName { get; }

        /// <inheritdoc/>
        public CardSessionKind Kind => CardSessionKind.Iso14443Part4;

        /// <inheritdoc/>
        public IType4Link? Type4 { get; }

        /// <inheritdoc/>
        public IType2Link? Type2 => null;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _reader.ReleaseCardLink();
            }
        }
    }

    /// <summary>Carries the frames of an ISO 14443-4 card through the data transport of LibLogicalAccess; the session holds the session gate.</summary>
    internal sealed class PcscType4Link : IType4Link
    {
        private readonly ISamTransport _transport;

        public PcscType4Link(ISamTransport transport)
        {
            _transport = transport;
        }

        /// <inheritdoc/>
        public Task<byte[]?> TransceiveAsync(byte[] command)
        {
            ArgumentNullException.ThrowIfNull(command);

            // The native call blocks (up to its time limit): it runs on a thread of the pool, as every call of this provider does.
            return Task.Run<byte[]?>(() => _transport.Exchange(command));
        }
    }
}
