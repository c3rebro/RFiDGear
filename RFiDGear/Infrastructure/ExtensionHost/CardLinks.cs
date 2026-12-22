#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure.Ultralight;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ExtensionHost
{
    /// <summary>
    /// What a reader gives the host so that an extension can have a session on the card: it activates the card on the reader
    /// that RFiDGear uses and hands back a link that carries frames. It holds no logic about what an extension may do: the
    /// limits are the host's (<see cref="Type4TagSessionImpl"/>, <see cref="Type2TagSessionImpl"/>), so a provider cannot make
    /// them weaker and a new reader cannot forget them. The host calls it only while it holds the reader gate and the
    /// card-operation slot (or, inside a run, the execution slot).
    /// </summary>
    internal interface ICardLinkProvider
    {
        /// <summary>
        /// Activates the card that is on the reader and opens a link to it. The call may take the reader's time. It never
        /// throws for a reader or a card that does not work: that is a status.
        /// </summary>
        /// <param name="ct">Cancels the call if the reader has not been asked yet.</param>
        /// <returns>
        /// <see cref="CardSessionOpenStatus.Opened"/> with a link, or one of <c>NoReader</c>, <c>NoCard</c>,
        /// <c>ReaderNotSupported</c>, <c>CardNotSupported</c>, <c>Failed</c> without one.
        /// </returns>
        Task<CardLinkOpenResult> OpenAsync(CancellationToken ct);
    }

    /// <summary>The answer of <see cref="ICardLinkProvider.OpenAsync"/>.</summary>
    internal sealed class CardLinkOpenResult
    {
        public CardLinkOpenResult(CardSessionOpenStatus status, ICardLink? link = null)
        {
            if ((status == CardSessionOpenStatus.Opened) != (link != null))
            {
                throw new ArgumentException("A link goes with the status Opened and with no other.", nameof(link));
            }

            Status = status;
            Link = link;
        }

        public CardSessionOpenStatus Status { get; }

        public ICardLink? Link { get; }
    }

    /// <summary>A way to the card on the reader. Disposing it lets go of whatever the provider holds for it.</summary>
    internal interface ICardLink : IDisposable
    {
        /// <summary>The UID of the card, hex, upper case, no separators.</summary>
        string Uid { get; }

        /// <summary>The card type name as the reader reports it.</summary>
        string ChipTypeName { get; }

        /// <summary>The kind of tag the card is.</summary>
        CardSessionKind Kind { get; }

        /// <summary>Carries ISO 14443-4 frames; set exactly when <see cref="Kind"/> is <see cref="CardSessionKind.Iso14443Part4"/>.</summary>
        IType4Link? Type4 { get; }

        /// <summary>Reads and writes pages; set exactly when <see cref="Kind"/> is <see cref="CardSessionKind.Type2"/>.</summary>
        IType2Link? Type2 { get; }
    }

    /// <summary>Carries the frames of an ISO 14443-4 card.</summary>
    internal interface IType4Link
    {
        /// <summary>
        /// Sends one command APDU and returns the answer, status word included. One attempt: it is never repeated, and it is not
        /// cancelled once it is on the wire. It gets no token of the caller; an exception, a cancellation included, ends as a
        /// failed call whose outcome is not known.
        /// </summary>
        /// <param name="command">The command APDU.</param>
        /// <returns>The answer (data and the two status bytes), or <c>null</c> when the card did not answer or the reader failed.</returns>
        Task<byte[]?> TransceiveAsync(byte[] command);
    }

    /// <summary>Reads and writes the pages of a Type 2 tag.</summary>
    internal interface IType2Link
    {
        /// <summary>
        /// The layout of the chip, or <c>null</c> when the provider could not find out which chip it is (no write is made then).
        /// </summary>
        UltralightMemoryMap? Map { get; }

        /// <summary>
        /// The name to show for the chip, or <c>null</c> to take the name of the variant of <see cref="Map"/>. A provider that finds the
        /// layout by its structure only (the number of pages, as a PC/SC reader has to) cannot tell two chips apart that have the same
        /// layout, and says so here instead of naming one of them.
        /// </summary>
        string? ChipName => null;

        /// <summary>Reads <paramref name="pageCount"/> pages from <paramref name="firstPage"/>. One attempt.</summary>
        /// <param name="firstPage">The first page.</param>
        /// <param name="pageCount">The number of pages.</param>
        /// <returns>
        /// The answer; <see cref="CardLinkAnswer.Data"/> holds exactly <c>4 * pageCount</c> bytes when it is successful. A tag that
        /// refuses a page answers with one of the <see cref="LinkStatusWords"/> (6982 protected, 6A82 no such page), whatever the
        /// reader said.
        /// </returns>
        Task<CardLinkAnswer> ReadPagesAsync(int firstPage, int pageCount);

        /// <summary>Writes one page. One attempt.</summary>
        /// <param name="page">The page.</param>
        /// <param name="data">The 4 bytes.</param>
        /// <returns>The answer, with the same status words as <see cref="ReadPagesAsync"/> for a refusal.</returns>
        Task<CardLinkAnswer> WritePageAsync(int page, byte[] data);
    }

    /// <summary>
    /// The status words that a <see cref="IType2Link"/> answers with when the tag or the reader refused a page command, whatever
    /// the reader called it (the OMNIKEY answers 6A82 and the SCL3711 6982 for the end of the chip; a TWN4 only says "access denied").
    /// </summary>
    internal static class LinkStatusWords
    {
        /// <summary>The tag refused the page: it is protected (a password, a lock).</summary>
        public const int SecurityStatusNotSatisfied = 0x6982;

        /// <summary>The call cannot be made to this chip, or not at all (another chip than the one that was identified, a reader without the operation).</summary>
        public const int ConditionsOfUseNotSatisfied = 0x6985;

        /// <summary>The tag has no such page.</summary>
        public const int NoSuchPage = 0x6A82;

        /// <summary>The reader reports a failure for which it has no cause (for example a write that its own read-back found different).</summary>
        public const int NoPreciseDiagnosis = 0x6F00;
    }

    /// <summary>What a page command of a <see cref="IType2Link"/> came back with.</summary>
    internal sealed class CardLinkAnswer
    {
        public CardLinkAnswer(bool answered, int statusWord, byte[]? data)
        {
            Answered = answered;
            StatusWord = statusWord;
            Data = data ?? Array.Empty<byte>();
        }

        /// <summary>Whether the tag or the reader answered at all.</summary>
        public bool Answered { get; }

        /// <summary>The status word: 0x9000 for success.</summary>
        public int StatusWord { get; }

        /// <summary>The data that came back.</summary>
        public byte[] Data { get; }

        public static CardLinkAnswer Success(byte[]? data = null) => new CardLinkAnswer(true, 0x9000, data);

        public static CardLinkAnswer NoAnswer() => new CardLinkAnswer(false, -1, null);
    }

    /// <summary>The provider of a host that has no reader behind it: it answers that the reader cannot give a session.</summary>
    internal sealed class NullCardLinkProvider : ICardLinkProvider
    {
        public static NullCardLinkProvider Instance { get; } = new NullCardLinkProvider();

        private NullCardLinkProvider()
        {
        }

        public Task<CardLinkOpenResult> OpenAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            return Task.FromResult(new CardLinkOpenResult(CardSessionOpenStatus.ReaderNotSupported));
        }
    }
}
