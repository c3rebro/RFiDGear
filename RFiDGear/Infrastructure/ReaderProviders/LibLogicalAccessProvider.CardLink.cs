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

        // What LibLogicalAccess is told the card is, so that it connects to a card whose ATR it cannot name. A DESFire card has the
        // generic ATR 3B 81 80 01 80 80, which the library does not know: without this the connect throws "Wrong Class" and leaves the card
        // answering nothing until it is taken away (probed on the OMNIKEY 5422CL, with the Microsoft driver). Only the data transport of the
        // connection is used afterwards, so the DESFire commands of the type are never used.
        private const string IsoDepCardType = "DESFireEV1";

        // The type that the unit had before a session forced one, to put back when the session ends (the library's own default is
        // "UNKNOWN", not an empty text); null while no session has forced a type.
        private string cardTypeBeforeLink;

        /// <summary>
        /// Connects to the card that is on the reader (a fresh session: nothing of an earlier one is used, every step is looked at) and
        /// says what it found. The ATR is read first, without connecting (the library knows it as soon as it sees the card); only a card
        /// that talks ISO 14443-4 is connected, with the type forced (see <c>IsoDepCardType</c>), and any other card is left alone and
        /// reported by its ATR. The work of LibLogicalAccess is all here; the decisions are the caller's. Overridden by the tests.
        /// </summary>
        /// <returns>What was found; a fault of the reader is an exception.</returns>
        internal virtual async Task<PcscLinkSighting> ConnectForCardLinkAsync()
        {
            if (readerUnit == null)
            {
                return new PcscLinkSighting(CardSessionOpenStatus.NoReader, null, string.Empty, string.Empty, null);
            }

            return await Task.Run(() =>
            {
                try
                {
                    // Nothing may be connected, and then there is nothing to disconnect (the page operations do the same).
                    readerUnit.disconnect();
                }
                catch (Exception e)
                {
                    Log.ForContext<LibLogicalAccessProvider>().Debug("PC/SC disconnect before a card session failed ({ExceptionType}).", e.GetType().Name);
                }

                // A type that an operation of the provider set for a DESFire card is not the type of the card that comes now (the library
                // makes the chip when it sees the card): it is given back before the wait.
                ReleaseForcedCardType();

                if (!readerUnit.connectToReader() || !readerUnit.waitInsertion(Constants.MAX_WAIT_INSERTION))
                {
                    return new PcscLinkSighting(CardSessionOpenStatus.NoCard, null, string.Empty, string.Empty, null);
                }

                ReaderUnitName = ReaderUnitName ?? readerUnit.getConnectedName();

                var atr = (readerUnit as PCSCReaderUnit)?.getATR()?.ToArray();

                if (atr == null || atr.Length == 0)
                {
                    return new PcscLinkSighting(CardSessionOpenStatus.Failed, null, string.Empty, string.Empty, null);
                }

                var kind = PcscCardAtr.KindOf(atr);

                if (kind == PcscCardKind.Unknown || PcscCardAtr.IsMifareClassicFamily(atr))
                {
                    // Not connected: a card that is no tag, and a Classic card (which a refused access halts), is judged by its ATR, and
                    // nothing is sent to it.
                    return new PcscLinkSighting(CardSessionOpenStatus.Opened, atr, string.Empty, string.Empty, null);
                }

                if (kind == PcscCardKind.Iso14443Part4)
                {
                    // A tag of part 3 is connected with the type that the library finds itself (it names an NTAG, or calls it
                    // "unsupported unknown", and connects either way); only the generic ATR of an ISO-DEP card needs a type.
                    cardTypeBeforeLink = readerUnit.getCardType();
                    readerUnit.setCardType(IsoDepCardType);
                }

                if (!readerUnit.connect())
                {
                    return new PcscLinkSighting(CardSessionOpenStatus.NoCard, null, string.Empty, string.Empty, null);
                }

                var chip = readerUnit.getSingleChip();
                var dataTransport = readerUnit.getDefaultReaderCardAdapter()?.getDataTransport();

                if (chip == null || dataTransport == null)
                {
                    return new PcscLinkSighting(CardSessionOpenStatus.Failed, null, string.Empty, string.Empty, null);
                }

                var transport = new LlaApduTransport(dataTransport);
                var uid = UidOf(chip, transport);

                // The type that the session forced is the library's idea of the chip, not a fact about the card; a tag of part 3 has its
                // name found by the caller, from what it reads.
                return new PcscLinkSighting(CardSessionOpenStatus.Opened, atr, uid, kind == PcscCardKind.Iso14443Part4 ? "ISO 14443-4" : string.Empty, transport);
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

            // The other operations of this provider identify the card themselves: the type that the session forced goes back.
            var before = Interlocked.Exchange(ref cardTypeBeforeLink, null);

            if (before != null)
            {
                try
                {
                    readerUnit?.setCardType(before);
                }
                catch (Exception e)
                {
                    Log.ForContext<LibLogicalAccessProvider>().Debug("PC/SC could not put the card type back after a card session ({ExceptionType}).", e.GetType().Name);
                }
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// The link holds the session gate of the provider from here until it is disposed: a read of the chip, a page operation and a SAM
        /// relay wait for it, and a session is not opened while one of them runs (<c>Busy</c>, nothing is waited for). The reader is
        /// connected afresh, and the ATR says what the card is: a card that talks ISO 14443-4 is carried through the data transport of
        /// LibLogicalAccess (which keeps every status word, unlike the adapter, whose <c>sendCommand</c> throws for all but 9000). A tag
        /// of ISO 14443-A part 3 (an Ultralight, an NTAG) is connected with the type the library finds, and its pages are carried with
        /// the pseudo-APDUs of PC/SC (<see cref="PcscType2Link"/>); which chip it is, is found by reading (<see cref="PcscType2Probe"/>).
        /// A Classic card is never connected and is no tag that a session carries.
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

                switch (PcscCardAtr.KindOf(sighting.Atr))
                {
                    case PcscCardKind.Iso14443Part4:
                        // A card without an UID cannot be bound to the card that the person was shown.
                        if (sighting.Uid.Length == 0 || sighting.Transport == null)
                        {
                            return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
                        }

                        kept = true;

                        return new CardLinkOpenResult(
                            CardSessionOpenStatus.Opened,
                            new PcscCardLink(
                                this,
                                sighting.Uid,
                                string.IsNullOrEmpty(sighting.ChipTypeName) ? "ISO 14443-4" : sighting.ChipTypeName,
                                new PcscType4Link(sighting.Transport, Volatile.Read(ref nativeCardTraffic) != 0),
                                null));

                    case PcscCardKind.StorageTag:
                        // A Classic card was not connected (no transport) and is no Type 2 tag.
                        if (sighting.Transport == null)
                        {
                            return new CardLinkOpenResult(CardSessionOpenStatus.CardNotSupported);
                        }

                        // A card without an UID cannot be bound to the card that the person was shown.
                        if (sighting.Uid.Length == 0)
                        {
                            return new CardLinkOpenResult(CardSessionOpenStatus.Failed);
                        }

                        // Which chip it is, by reading (see PcscType2Probe): the reads block, so they are off the caller's thread.
                        var transport = sighting.Transport;
                        var found = await Task.Run(() => PcscType2Probe.Identify(transport)).ConfigureAwait(false);

                        if (found.Finding == PcscType2Finding.NotAType2Tag)
                        {
                            return new CardLinkOpenResult(CardSessionOpenStatus.CardNotSupported);
                        }

                        kept = true;

                        return new CardLinkOpenResult(
                            CardSessionOpenStatus.Opened,
                            new PcscCardLink(this, sighting.Uid, found.Name ?? "NFC Forum Type 2 tag", null, new PcscType2Link(transport, found.Map, found.Name)));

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

        // Set whenever this provider has connected to a card for an operation of its own (a read of the chip, a DESFire or Classic
        // command, a page operation), which talks to the card with native frames. A session of an extension starts with a spacer after
        // such frames (see PcscType4Link) and clears it when it ends, because the last frames of the card were its own ISO frames then.
        private int nativeCardTraffic;

        /// <summary>Notes that this provider is about to talk to the card with native frames. Called by every connect of an operation of the provider.</summary>
        internal void NoteNativeCardTraffic() => Volatile.Write(ref nativeCardTraffic, 1);

        /// <summary>Ends a session: lets go of the card and gives back the session gate. Called once by the link.</summary>
        /// <param name="framesWereSent">
        /// Whether the session sent a frame to the card. Only then was the card last spoken to in the frames of the session, and the note of
        /// native traffic is cleared; a session that was refused before its first frame (another UID than the one expected) or never used
        /// leaves the card as the native traffic left it, and the next session still needs the spacer.
        /// </param>
        internal void ReleaseCardLink(bool framesWereSent)
        {
            if (framesWereSent)
            {
                Volatile.Write(ref nativeCardTraffic, 0);
            }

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

        public PcscCardLink(LibLogicalAccessProvider reader, string uid, string chipTypeName, IType4Link? type4, IType2Link? type2)
        {
            _reader = reader;
            Uid = uid;
            ChipTypeName = chipTypeName;
            Type4 = type4;
            Type2 = type2;
        }

        /// <inheritdoc/>
        public string Uid { get; }

        /// <inheritdoc/>
        public string ChipTypeName { get; }

        /// <inheritdoc/>
        public CardSessionKind Kind => Type2 != null ? CardSessionKind.Type2 : CardSessionKind.Iso14443Part4;

        /// <inheritdoc/>
        public IType4Link? Type4 { get; }

        /// <inheritdoc/>
        public IType2Link? Type2 { get; }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                // A session on a Type 2 tag has sent the reads that told the chip, so it counts as one that spoke to the card.
                _reader.ReleaseCardLink((Type4 as PcscType4Link)?.FramesSent > 0 || Type2 != null);
            }
        }
    }

    /// <summary>
    /// Carries the frames of an ISO 14443-4 card through the data transport of LibLogicalAccess; the session holds the session gate.
    /// <para>
    /// <strong>The spacer.</strong> The OMNIKEY 5422CL answers <c>6E00</c> to a SELECT that comes right after another SELECT (and after a
    /// native frame), and to an UPDATE BINARY right after another UPDATE BINARY, whatever the card, and answers nothing after that until
    /// the card is taken away (seen with the HID driver 2.3.4.121 and, on 2026-12-22, with the Microsoft driver 10.0.26100.10248, with
    /// plain WinSCard as well as with LibLogicalAccess). <strong>The command may have been carried out all the same:</strong> an UPDATE
    /// that was answered 6E00 had written its data. A READ BINARY in between cures it, even one that the card refuses. So the link sends a
    /// one-byte READ BINARY (the answer is thrown away: 6985 with no file selected, one byte of the file otherwise) before every frame
    /// that is not itself a read when the frame before it was not a read either. It changes nothing on the card, the readers that do
    /// not need it do not mind it, and it is no frame of the extension: the host builds those and allows only the ones it names.
    /// </para>
    /// </summary>
    internal sealed class PcscType4Link : IType4Link
    {
        // INS of READ BINARY, and the spacer: READ BINARY of one byte at offset 0.
        private const byte ReadBinaryInstruction = 0xB0;
        private static readonly byte[] Spacer = { 0x00, 0xB0, 0x00, 0x00, 0x01 };

        private readonly ISamTransport _transport;

        // Whether the frame before was one that is not a read (a SELECT or an UPDATE). The session sends one frame at a time, so no
        // lock is needed. It starts as the caller says (see the constructor).
        private bool _previousWasNotARead;

        /// <summary>Creates the link on the data transport of a connected card.</summary>
        /// <param name="transport">The data transport.</param>
        /// <param name="afterNativeFrames">
        /// Whether the card was spoken to with native DESFire frames since the last session (a task that read or changed it). The reader
        /// answers <c>6E00</c> to the first SELECT after such frames (measured on the OMNIKEY 5422CL: 11 of 12 sessions) unless a
        /// READ BINARY goes before it, so the first frame gets the spacer then. When the card was last spoken to in ISO frames it does
        /// the opposite: the spacer before the first SELECT makes that SELECT answer <c>6E00</c> (20 of 20 sessions), so then there is none.
        /// </param>
        public PcscType4Link(ISamTransport transport, bool afterNativeFrames = false)
        {
            _transport = transport;
            _previousWasNotARead = afterNativeFrames;
        }

        // How many frames of the extension were sent (the spacer is none of them).
        private int _framesSent;

        /// <summary>Gets how many frames of the session were sent to the card.</summary>
        internal int FramesSent => Volatile.Read(ref _framesSent);

        /// <inheritdoc/>
        public Task<byte[]?> TransceiveAsync(byte[] command)
        {
            ArgumentNullException.ThrowIfNull(command);

            // The native call blocks (up to its time limit): it runs on a thread of the pool, as every call of this provider does.
            return Task.Run<byte[]?>(() =>
            {
                var isRead = command.Length > 1 && command[1] == ReadBinaryInstruction;

                if (!isRead && _previousWasNotARead)
                {
                    // Its answer says nothing that the extension needs; a fault of the reader here ends the call like any other.
                    _transport.Exchange(Spacer);
                }

                _previousWasNotARead = !isRead;
                Interlocked.Increment(ref _framesSent);

                return _transport.Exchange(command);
            });
        }
    }
}
