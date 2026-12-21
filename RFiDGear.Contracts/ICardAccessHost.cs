using System;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// Lets an extension talk to the card on the reader, within narrow limits that the host enforces. It is for extensions
    /// that read and write NFC Forum tags (NDEF): an NFC Forum Type 4 tag (a DESFire card or another ISO 14443-4 card with the
    /// NDEF application) through <see cref="IType4TagSession"/>, and an NFC Forum Type 2 tag (an NTAG or an Ultralight) through
    /// <see cref="IType2TagSession"/>.
    /// <para>
    /// <strong>What it deliberately is not:</strong> there is no way to send an arbitrary command. The host builds every frame
    /// itself from the typed methods, so what an extension can do is what the methods say and nothing else: no authentication,
    /// no key, no native DESFire command, no formatting, no change of the access rights, no write to the capability container,
    /// the lock bytes, the configuration or the password of a tag. Cards are prepared and protected with the tasks of
    /// RFiDGear itself.
    /// </para>
    /// <para>
    /// <strong>Exclusive and one attempt:</strong> a session holds the reader for as long as it lives. While one is open, a
    /// reader scan, a run, a project load or edit, another session and the reads of the main window that use the reader gate (the
    /// Read button, the polls of automatic mode) are refused as busy, and a session is refused while any of those is under way.
    /// The main window also says when it uses the reader without that gate (a quick check, a task dialog, the SAM setup): a session
    /// is refused as busy while it says so, and says so itself while it is open. A command of the window that does not use that
    /// flag is not detected: do not open a session while the user works with a card there. Every call sends at most one frame (a
    /// Type 2 write also reads the page back once) and never repeats it: what to do after a failure is the caller's decision.
    /// </para>
    /// <para>
    /// <strong>Trial of the Store edition:</strong> when the trial has ended, no session is given (<see cref="CardSessionOpenStatus.Blocked"/>),
    /// exactly like a run is refused. A session that is open when the trial ends is not cut off: the dialog of the ended trial,
    /// whose button closes the program, waits until the session is over, as it waits for a run.
    /// </para>
    /// </summary>
    public interface ICardAccessHost
    {
        /// <summary>
        /// Opens a session on the card that is on the reader now. It finds out which kind of tag it is (see
        /// <see cref="ICardSession.Kind"/>); it does not look at what is stored on it. It takes the reader for the whole life of
        /// the session: dispose the session as soon as the work is done, in a <c>finally</c> block.
        /// <para>
        /// Failures are answers, not exceptions: see <see cref="CardSessionOpenStatus"/>. If <paramref name="ct"/> is cancelled
        /// before the reader has been asked, the task is cancelled; a card that has been asked is not left half-handled.
        /// </para>
        /// </summary>
        /// <param name="request">What the caller expects of the card; <c>null</c> takes whatever card is on the reader.</param>
        /// <param name="ct">Cancels the attempt if the reader has not been asked yet.</param>
        /// <returns>
        /// The answer; <see cref="CardSessionOpenResult.Session"/> is set only when the status is
        /// <see cref="CardSessionOpenStatus.Opened"/>.
        /// </returns>
        Task<CardSessionOpenResult> OpenSessionAsync(CardSessionRequest? request = null, CancellationToken ct = default);
    }

    /// <summary>What the caller expects of the card for which it asks for a session.</summary>
    public sealed class CardSessionRequest
    {
        /// <summary>
        /// The UID of the card that the caller means, as a hex string (any letter case; spaces, colons and dashes are ignored),
        /// or <c>null</c> for any card. When it is set and the card on the reader has another UID, no session is opened
        /// (<see cref="CardSessionOpenStatus.UidMismatch"/>) and nothing is sent to that card. Set it whenever the user has
        /// been shown a card and has agreed to work on that card. A text that is not a hex string of whole bytes makes
        /// <see cref="ICardAccessHost.OpenSessionAsync"/> throw an <see cref="ArgumentException"/>: that is a mistake of the
        /// caller, not something the card did.
        /// </summary>
        public string? ExpectedUid { get; init; }
    }

    /// <summary>The answer to <see cref="ICardAccessHost.OpenSessionAsync"/>.</summary>
    public sealed class CardSessionOpenResult
    {
        /// <summary>Creates the answer.</summary>
        /// <param name="status">What happened.</param>
        /// <param name="session">The session; only for <see cref="CardSessionOpenStatus.Opened"/>.</param>
        /// <exception cref="ArgumentException">A session without the status <c>Opened</c>, or <c>Opened</c> without a session.</exception>
        public CardSessionOpenResult(CardSessionOpenStatus status, ICardSession? session = null)
        {
            if ((status == CardSessionOpenStatus.Opened) != (session != null))
            {
                throw new ArgumentException("A session goes with the status Opened and with no other.", nameof(session));
            }

            Status = status;
            Session = session;
        }

        /// <summary>Gets what happened.</summary>
        public CardSessionOpenStatus Status { get; }

        /// <summary>Gets the open session, or <c>null</c> when <see cref="Status"/> is not <see cref="CardSessionOpenStatus.Opened"/>. The caller owns it and disposes it.</summary>
        public ICardSession? Session { get; }

        /// <summary>Gets a value that says whether a session was opened.</summary>
        public bool IsOpened => Status == CardSessionOpenStatus.Opened;
    }

    /// <summary>Why a session was or was not opened. The numbers are part of the contract.</summary>
    public enum CardSessionOpenStatus
    {
        /// <summary>A session is open; the caller must dispose it.</summary>
        Opened = 0,

        /// <summary>Something else holds the reader or the host (a scan, a run, a load, an edit, a read of the main window, another session). Nothing was sent. Ask again later.</summary>
        Busy = 1,

        /// <summary>There is no reader.</summary>
        NoReader = 2,

        /// <summary>There is no card on the reader (or none that the reader could activate).</summary>
        NoCard = 3,

        /// <summary>The card is not the one in <see cref="CardSessionRequest.ExpectedUid"/>. Nothing but the activation of that card was done.</summary>
        UidMismatch = 4,

        /// <summary>The reader that RFiDGear uses cannot give a session (it has no way to carry the frames).</summary>
        ReaderNotSupported = 5,

        /// <summary>The card is of a kind that cannot be handled: it is neither an ISO 14443-4 card nor a Type 2 tag with 4-byte pages.</summary>
        CardNotSupported = 6,

        /// <summary>The host refuses card operations (the trial of the Store edition has ended).</summary>
        Blocked = 7,

        /// <summary>The reader or the card failed while the session was being opened. Nothing is known about the card.</summary>
        Failed = 8,
    }

    /// <summary>
    /// A session on one card, with the reader held. At most one of <see cref="Type4"/> and <see cref="Type2"/> is set. Dispose
    /// it to give the reader back; calls on a disposed session answer <see cref="CardIoStatus.SessionClosed"/>.
    /// </summary>
    public interface ICardSession : IDisposable
    {
        /// <summary>Gets the UID of the card as a hex string (upper case, no separators).</summary>
        string Uid { get; }

        /// <summary>Gets the card type name as the reader SDK reports it (for display and for the log; do not decide on it).</summary>
        string ChipTypeName { get; }

        /// <summary>Gets what kind of tag the card is, as far as the frames that can be sent are concerned.</summary>
        CardSessionKind Kind { get; }

        /// <summary>Gets the operations for an NFC Forum Type 4 tag; <c>null</c> unless <see cref="Kind"/> is <see cref="CardSessionKind.Iso14443Part4"/>.</summary>
        IType4TagSession? Type4 { get; }

        /// <summary>Gets the operations for an NFC Forum Type 2 tag; <c>null</c> unless <see cref="Kind"/> is <see cref="CardSessionKind.Type2"/>.</summary>
        IType2TagSession? Type2 { get; }
    }

    /// <summary>The kind of card a session is on. The numbers are part of the contract.</summary>
    public enum CardSessionKind
    {
        /// <summary>An ISO 14443-4 card (a DESFire card, an NTAG 424 DNA and the like): a candidate for an NFC Forum Type 4 tag. Whether it is one, and whether it holds an NDEF application, is for the caller to find out with <see cref="IType4TagSession"/>.</summary>
        Iso14443Part4 = 1,

        /// <summary>A tag with 4-byte pages (NTAG, Ultralight): a candidate for an NFC Forum Type 2 tag.</summary>
        Type2 = 2,
    }
}
