using System;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// The operations of a session on an NFC Forum Type 4 tag (ISO 14443-4 with the NDEF application), as the NFC Forum
    /// "Type 4 Tag" specification describes them: select the NDEF application, select a file, read and update binary. They are
    /// the only ISO 7816-4 commands an extension can cause, and the host sends them with the class byte 00 and nothing else.
    /// <para>
    /// The calls are ordered like the commands of the card: a file can only be selected after the NDEF application was
    /// selected, and a file can only be read or updated after it was selected (<see cref="CardIoStatus.OutOfOrder"/> otherwise,
    /// and nothing is sent). A call that the card refuses forgets the selection it was meant to make.
    /// </para>
    /// </summary>
    public interface IType4TagSession
    {
        /// <summary>
        /// Gets the largest number of data bytes that one <see cref="ReadBinaryAsync"/> or <see cref="UpdateBinaryAsync"/> call
        /// takes (240). The tag may allow less: its capability container tells (MLe for reading, MLc for writing, often 58 and 52),
        /// and the caller must use the smaller number.
        /// </summary>
        int MaxChunkLength { get; }

        /// <summary>
        /// Selects the NDEF tag application by its DF name (ISO SELECT, P1 04, with the name of the given mapping version).
        /// It forgets any file that was selected before.
        /// </summary>
        /// <param name="version">The mapping version whose application name is selected.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns><see cref="CardIoStatus.Ok"/> when the card answers 9000.</returns>
        Task<CardIoResult> SelectNdefApplicationAsync(Type4MappingVersion version = Type4MappingVersion.Version2, CancellationToken ct = default);

        /// <summary>
        /// Selects a file of the NDEF application by its file identifier (ISO SELECT, P1 00, P2 0C: no answer data). It needs
        /// the application to be selected. The file identifiers 0000, 3F00, 3FFF, FFFF and E102 are reserved
        /// (<see cref="CardIoStatus.NotAllowed"/>).
        /// </summary>
        /// <param name="fileId">The file identifier, 0001 to FFFE; E103 is the capability container, E104 the usual NDEF file.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns><see cref="CardIoStatus.Ok"/> when the card answers 9000.</returns>
        Task<CardIoResult> SelectFileAsync(int fileId, CancellationToken ct = default);

        /// <summary>Reads from the selected file (ISO READ BINARY with the offset in P1 and P2).</summary>
        /// <param name="offset">The offset in the file, 0 to 32767.</param>
        /// <param name="length">The number of bytes to read, 1 to <see cref="MaxChunkLength"/>.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns><see cref="CardIoResult.Data"/> holds what the card returned when the status is <see cref="CardIoStatus.Ok"/>.</returns>
        Task<CardIoResult> ReadBinaryAsync(int offset, int length, CancellationToken ct = default);

        /// <summary>
        /// Writes into the selected file (ISO UPDATE BINARY). The capability container (file E103) is never written by an
        /// extension (<see cref="CardIoStatus.NotAllowed"/>): its content is part of how the card was prepared. The call does not
        /// read anything back, and an interrupted write of an NDEF message leaves the file in the state that the NFC Forum
        /// update procedure describes (length 0 first, the new length last); following that order is the caller's job.
        /// </summary>
        /// <param name="offset">The offset in the file, 0 to 32767.</param>
        /// <param name="data">The bytes to write, 1 to <see cref="MaxChunkLength"/> of them.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns><see cref="CardIoStatus.Ok"/> when the card answers 9000.</returns>
        Task<CardIoResult> UpdateBinaryAsync(int offset, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    }

    /// <summary>The mapping version of the NFC Forum Type 4 Tag specification, which names the NDEF application. The numbers are part of the contract.</summary>
    public enum Type4MappingVersion
    {
        /// <summary>Mapping version 2.0 (and later): the application name D2760000850101. What current tags use.</summary>
        Version2 = 2,

        /// <summary>Mapping version 1.0: the application name D2760000850100.</summary>
        Version1 = 1,
    }

    /// <summary>
    /// The operations of a session on an NFC Forum Type 2 tag (an NTAG or an Ultralight, with 4-byte pages). They read pages and
    /// write user pages; they never touch the pages that describe the tag (the UID, the lock bytes, the one-time programmable
    /// capability container in page 3, the configuration, the password and the PACK), and they never authenticate: a tag that is
    /// protected with a password is not unlocked, the refusal of the tag is reported.
    /// </summary>
    public interface IType2TagSession
    {
        /// <summary>Gets what is known of the layout of the chip; see <see cref="Type2ChipInfo"/>.</summary>
        Type2ChipInfo Chip { get; }

        /// <summary>Gets the largest number of pages that one <see cref="ReadPagesAsync"/> call takes (64).</summary>
        int MaxReadPages { get; }

        /// <summary>Reads pages. A chip whose layout is known is read only where a read gives the pages themselves.</summary>
        /// <param name="firstPage">The first page.</param>
        /// <param name="pageCount">The number of pages, 1 to <see cref="MaxReadPages"/>.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns><see cref="CardIoResult.Data"/> holds <c>4 * pageCount</c> bytes when the status is <see cref="CardIoStatus.Ok"/>.</returns>
        Task<CardIoResult> ReadPagesAsync(int firstPage, int pageCount, CancellationToken ct = default);

        /// <summary>
        /// Writes one user page and reads it back once. It needs <see cref="Type2ChipInfo.IsIdentified"/>: the host writes only
        /// where it knows the layout, and only to user pages (<see cref="Type2ChipInfo.FirstUserPage"/> to
        /// <see cref="Type2ChipInfo.LastUserPage"/>).
        /// </summary>
        /// <param name="page">The page, a user page.</param>
        /// <param name="data">Exactly 4 bytes.</param>
        /// <param name="ct">Cancels the call if nothing has been sent yet.</param>
        /// <returns>
        /// <see cref="CardIoStatus.Ok"/> when the tag took the write and the page reads back as written;
        /// <see cref="CardIoStatus.ReadBackMismatch"/> when it reads back differently.
        /// </returns>
        Task<CardIoResult> WritePageAsync(int page, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    }

    /// <summary>What is known of the layout of a Type 2 chip: its name and where its user memory is.</summary>
    public sealed class Type2ChipInfo
    {
        /// <summary>Creates the description of a chip whose layout is known.</summary>
        /// <param name="name">The name of the chip, for example <c>NTAG215</c>.</param>
        /// <param name="pageCount">The number of pages of the chip.</param>
        /// <param name="firstUserPage">The first user page (4 in every chip of the family).</param>
        /// <param name="lastUserPage">The last user page.</param>
        public Type2ChipInfo(string name, int pageCount, int firstUserPage, int lastUserPage)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            IsIdentified = true;
            PageCount = pageCount;
            FirstUserPage = firstUserPage;
            LastUserPage = lastUserPage;
        }

        private Type2ChipInfo()
        {
            LastUserPage = -1;
        }

        /// <summary>Gets the description of a chip whose layout could not be found out.</summary>
        public static Type2ChipInfo Unidentified { get; } = new Type2ChipInfo();

        /// <summary>Gets a value that says whether the layout is known. When it is not, pages can be read and none can be written.</summary>
        public bool IsIdentified { get; }

        /// <summary>Gets the name of the chip, or <c>null</c> when it is not identified.</summary>
        public string? Name { get; }

        /// <summary>Gets the number of pages of the chip, 0 when it is not identified.</summary>
        public int PageCount { get; }

        /// <summary>Gets the first user page, 0 when the chip is not identified.</summary>
        public int FirstUserPage { get; }

        /// <summary>Gets the last user page, -1 when the chip is not identified.</summary>
        public int LastUserPage { get; }
    }

    /// <summary>The answer to one call of a tag session.</summary>
    public sealed class CardIoResult
    {
        /// <summary>Creates an answer.</summary>
        /// <param name="status">What happened.</param>
        /// <param name="statusWord">The status word the card answered, or -1 when there is none.</param>
        /// <param name="data">The data that came back, empty when there is none.</param>
        public CardIoResult(CardIoStatus status, int statusWord = -1, ReadOnlyMemory<byte> data = default)
        {
            Status = status;
            StatusWord = statusWord;
            Data = data;
        }

        /// <summary>Gets what happened.</summary>
        public CardIoStatus Status { get; }

        /// <summary>
        /// Gets the status word of the card (for example 0x6A82), or -1 when there is none. It is set for
        /// <see cref="CardIoStatus.CardStatus"/> and, as 0x9000, for <see cref="CardIoStatus.Ok"/> of a Type 4 call. Other
        /// answers carry -1. The refusal of a Type 2 tag is mapped to a status word as well; see <see cref="CardIoStatus.CardStatus"/>.
        /// </summary>
        public int StatusWord { get; }

        /// <summary>Gets the data that came back: the bytes of a read, empty otherwise.</summary>
        public ReadOnlyMemory<byte> Data { get; }

        /// <summary>Gets a value that says whether the call succeeded.</summary>
        public bool IsOk => Status == CardIoStatus.Ok;
    }

    /// <summary>
    /// What happened to a call of a tag session. The numbers are part of the contract. <see cref="SessionClosed"/> and everything
    /// from <see cref="NotAllowed"/> to <see cref="ChipNotIdentified"/> mean that <em>nothing was sent</em> to the card.
    /// </summary>
    public enum CardIoStatus
    {
        /// <summary>The call worked: the card answered 9000, or the Type 2 tag took the call (a write also read back as written).</summary>
        Ok = 0,

        /// <summary>
        /// The card answered and said no: <see cref="CardIoResult.StatusWord"/> is the status word. A Type 2 tag that refuses a
        /// page (it is protected, or the page is not there) is reported as 0x6982 for a protected page and 0x6A82 for a page
        /// that is not in the chip, whatever the reader said.
        /// </summary>
        CardStatus = 1,

        /// <summary>
        /// The card did not answer, or the reader failed, or the card was taken away. The state of the card is not known; for a
        /// write it may or may not have happened.
        /// </summary>
        TransportError = 2,

        /// <summary>The session was disposed.</summary>
        SessionClosed = 3,

        /// <summary>The call is outside what extensions may do: a reserved file identifier, a write to the capability container (E103), a write to a page that is not user memory.</summary>
        NotAllowed = 4,

        /// <summary>The call does not fit the state of the session: a file is selected before the application, or read or written before a file was selected.</summary>
        OutOfOrder = 5,

        /// <summary>An offset, a length or a page lies outside the limits of the call or of the chip.</summary>
        OutOfRange = 6,

        /// <summary>A Type 2 write was asked for on a chip whose layout is not known (<see cref="Type2ChipInfo.IsIdentified"/> is <c>false</c>).</summary>
        ChipNotIdentified = 7,

        /// <summary>A Type 2 page was written and reads back differently. The tag holds something else than was meant.</summary>
        ReadBackMismatch = 8,
    }
}
