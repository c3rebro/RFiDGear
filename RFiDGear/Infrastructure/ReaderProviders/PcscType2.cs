#nullable enable
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.Ultralight;
using RFiDGear.Services.Sam;

using System;
using System.Linq;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    /// <summary>What a PC/SC reader finds out about a tag of ISO 14443-A part 3 by reading it.</summary>
    internal enum PcscType2Finding
    {
        /// <summary>Page 0 cannot be read: this is no tag with 4-byte pages (a MIFARE Classic card answers "security status not satisfied"). Nothing was written.</summary>
        NotAType2Tag,

        /// <summary>A tag with 4-byte pages whose layout is not known: it can be read and is never written.</summary>
        Unidentified,

        /// <summary>A tag with 4-byte pages whose layout is that of a chip of the table.</summary>
        Identified
    }

    /// <summary>The answer of <see cref="PcscType2Probe"/>.</summary>
    /// <param name="Finding">What was found.</param>
    /// <param name="Map">The layout, for <see cref="PcscType2Finding.Identified"/>.</param>
    /// <param name="Name">The name to show, for <see cref="PcscType2Finding.Identified"/>.</param>
    internal sealed record PcscType2Identification(PcscType2Finding Finding, UltralightMemoryMap? Map = null, string? Name = null);

    /// <summary>
    /// Finds out whether a tag on a PC/SC reader has 4-byte pages, and which layout. A PC/SC reader has no way to ask the tag for its version
    /// (the OMNIKEY has no pseudo-APDU that passes GET_VERSION on), and LibLogicalAccess names an NTAG only for some readers (the SCL3711
    /// yes, the OMNIKEY no: the chip is "unsupported unknown"), so the layout is found by its structure, with reads only: the tag has as
    /// many pages as the first start page that cannot be read, and the number of pages is that of one chip of the table.
    /// <para>
    /// <strong>What this cannot tell:</strong> a MIFARE Ultralight EV1 MF0UL11 from an NTAG210, and an MF0UL21 from an NTAG212 (the same number
    /// of pages and, by the data sheets, the same user memory; the Elatec reader tells them by GET_VERSION and the table refuses the NTAGs).
    /// Their names say so. A tag that hides pages from a read (a password with the read protection on) shows fewer pages than it has, which
    /// can only make the layout smaller, never wider; a tag whose capability container claims more NDEF area than the layout has is not
    /// identified (it is another chip), and neither is a reader that wraps around at the end instead of refusing.
    /// </para>
    /// </summary>
    internal static class PcscType2Probe
    {
        // The pseudo-APDU of PC/SC (part 3, supplemental): READ BINARY. The block number is the page; the reader returns 16 bytes (four pages)
        // or, as the SCL3711 does, one page.
        private const byte ReadInstruction = 0xB0;

        // The variants that have a layout and the name to show for each; the number of pages is that of the layout (the table of
        // UltralightMemoryMap, so that there is one place for it). The names that are two chips say so. The key pages of an Ultralight C
        // are write-only and a read that reaches them goes on at page 0 (see UltralightMemoryMap), so the chip still reads up to its
        // last page and has 48 pages here.
        private static readonly (UltralightVariant Variant, string Name)[] Layouts =
        {
            (UltralightVariant.Plain, "MIFARE Ultralight"),
            (UltralightVariant.Ev1Mf0ul11, "MIFARE Ultralight EV1 (MF0UL11) or NTAG210"),
            (UltralightVariant.Ev1Mf0ul21, "MIFARE Ultralight EV1 (MF0UL21) or NTAG212"),
            (UltralightVariant.Ntag213, "NTAG213"),
            (UltralightVariant.C, "MIFARE Ultralight C"),
            (UltralightVariant.Ntag215, "NTAG215"),
            (UltralightVariant.Ntag216, "NTAG216"),
        };

        /// <summary>
        /// Reads one start page: the pseudo-APDU <c>FF B0 00 page 10</c>.
        /// </summary>
        /// <param name="transport">The data transport of the connected card.</param>
        /// <param name="page">The page.</param>
        /// <returns>The data that the reader returned (the pages from <paramref name="page"/> on, 4 or 16 bytes), or <see langword="null"/> when the reader refused.</returns>
        internal static byte[]? ReadAt(ISamTransport transport, int page)
        {
            var answer = transport.Exchange(new byte[] { 0xFF, ReadInstruction, 0x00, (byte)(page & 0xFF), 0x10 });

            if (answer == null || answer.Length < 2 || answer[^2] != 0x90 || answer[^1] != 0x00)
            {
                return null;
            }

            var data = new byte[answer.Length - 2];
            Array.Copy(answer, data, data.Length);

            // Whole pages only: anything less cannot be a page.
            return data.Length >= UltralightMemoryMap.PageSize ? data : null;
        }

        /// <summary>
        /// Identifies the tag. Only reads are sent. Page 0 is the first read and has to be answered: a reader that refuses it ends as
        /// <see cref="PcscType2Finding.NotAType2Tag"/>. <strong>Known problem:</strong> the OMNIKEY 5x21-CL refuses the first read after
        /// every connect (<c>6400</c>), so a Type 2 tag on it is not carried; that is not worked around (see <c>DEVELOPER_NOTES.md</c>).
        /// </summary>
        /// <param name="transport">The data transport of the connected card.</param>
        /// <returns>What was found.</returns>
        internal static PcscType2Identification Identify(ISamTransport transport)
        {
            ArgumentNullException.ThrowIfNull(transport);

            if (ReadAt(transport, 0) == null)
            {
                return new PcscType2Identification(PcscType2Finding.NotAType2Tag);
            }

            // No chip of the family has the page MaxPageCount: a reader that reads it wraps around at the end instead of refusing, or the
            // tag is a chip that this table does not know. Either way the number of pages cannot be found.
            var high = UltralightMemoryMap.MaxPageCount;

            if (ReadAt(transport, high) != null)
            {
                return new PcscType2Identification(PcscType2Finding.Unidentified);
            }

            // The first start page that cannot be read, by bisection: page 0 can, page 231 cannot.
            var low = 0;

            while (high - low > 1)
            {
                var middle = (low + high) / 2;

                if (ReadAt(transport, middle) != null)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            var layout = Layouts.FirstOrDefault(candidate => UltralightMemoryMap.For(candidate.Variant).PageCount == high);

            if (layout.Name == null)
            {
                return new PcscType2Identification(PcscType2Finding.Unidentified);
            }

            var map = UltralightMemoryMap.For(layout.Variant);

            // A tag that claims more NDEF area than the layout has is another chip (a capability container is E1, the version, and the
            // size of the area in units of 8 bytes; the area starts at page 4).
            var capability = ReadAt(transport, 3);

            if (capability != null && capability[0] == 0xE1 && capability.Length >= 4 && capability[2] * 8 > (map.LastUserPage - UltralightMemoryMap.FirstUserPage + 1) * UltralightMemoryMap.PageSize)
            {
                return new PcscType2Identification(PcscType2Finding.Unidentified);
            }

            return new PcscType2Identification(PcscType2Finding.Identified, map, layout.Name);
        }
    }

    /// <summary>
    /// Reads and writes the pages of a Type 2 tag on a PC/SC reader with the pseudo-APDUs of PC/SC part 3 through the data transport of
    /// LibLogicalAccess (which keeps every status word): <c>FF B0 00 page 10</c> reads four pages (one page on the SCL3711) and
    /// <c>FF D6 00 page 04 data</c> writes one. The host has checked the page before a call gets here; the reader's own refusals come back as
    /// status words, with the two that mean "no such page" and "protected" in the form the session knows.
    /// </summary>
    internal sealed class PcscType2Link : IType2Link
    {
        private const byte WriteInstruction = 0xD6;

        private readonly ISamTransport _transport;

        public PcscType2Link(ISamTransport transport, UltralightMemoryMap? map, string? chipName)
        {
            _transport = transport;
            Map = map;
            ChipName = chipName;
        }

        /// <inheritdoc/>
        public UltralightMemoryMap? Map { get; }

        /// <inheritdoc/>
        public string? ChipName { get; }

        /// <inheritdoc/>
        public Task<CardLinkAnswer> ReadPagesAsync(int firstPage, int pageCount)
        {
            // The native call blocks (up to its time limit): it runs on a thread of the pool, as every call of this provider does.
            return Task.Run(() =>
            {
                var wanted = pageCount * UltralightMemoryMap.PageSize;
                var data = new byte[wanted];
                var have = 0;
                var page = firstPage;

                while (have < wanted)
                {
                    var answer = _transport.Exchange(new byte[] { 0xFF, 0xB0, 0x00, (byte)(page & 0xFF), 0x10 });

                    if (answer == null || answer.Length < 2)
                    {
                        return CardLinkAnswer.NoAnswer();
                    }

                    var statusWord = (answer[^2] << 8) | answer[^1];

                    if (statusWord != 0x9000)
                    {
                        return new CardLinkAnswer(true, Normalize(statusWord), null);
                    }

                    // The reader returns four pages (the OMNIKEY) or one (the SCL3711): what came back is taken, whole pages only, and the
                    // next read starts where this one ended.
                    var whole = (answer.Length - 2) / UltralightMemoryMap.PageSize * UltralightMemoryMap.PageSize;

                    if (whole == 0)
                    {
                        return CardLinkAnswer.NoAnswer();
                    }

                    var take = Math.Min(whole, wanted - have);
                    Array.Copy(answer, 0, data, have, take);
                    have += take;
                    page += take / UltralightMemoryMap.PageSize;
                }

                return CardLinkAnswer.Success(data);
            });
        }

        /// <inheritdoc/>
        public Task<CardLinkAnswer> WritePageAsync(int page, byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);

            var frame = new byte[5 + data.Length];
            frame[0] = 0xFF;
            frame[1] = WriteInstruction;
            frame[2] = 0x00;
            frame[3] = (byte)(page & 0xFF);
            frame[4] = (byte)(data.Length & 0xFF);
            Array.Copy(data, 0, frame, 5, data.Length);

            return Task.Run(() =>
            {
                var answer = _transport.Exchange(frame);

                if (answer == null || answer.Length < 2)
                {
                    return CardLinkAnswer.NoAnswer();
                }

                var statusWord = (answer[^2] << 8) | answer[^1];

                return statusWord == 0x9000 ? CardLinkAnswer.Success() : new CardLinkAnswer(true, Normalize(statusWord), null);
            });
        }

        // What a reader says for "no such page" differs a little (the OMNIKEY says 6A82; another reader may say "wrong parameters" or
        // "record not found"), so those are put into the form the session knows. 6982 is passed on as it is: the OMNIKEY says it for a
        // protected page, and the SCL3711 says it for the end of the chip as well (the host checks the range before it asks, so a
        // page past the end only gets here for a tag that is not identified). Every other word is passed on too.
        private static int Normalize(int statusWord) => statusWord is 0x6A83 or 0x6B00 ? LinkStatusWords.NoSuchPage : statusWord;
    }
}
