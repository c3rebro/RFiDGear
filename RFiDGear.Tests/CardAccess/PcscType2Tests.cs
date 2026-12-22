#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.Ultralight;
using RFiDGear.Tests.Sam;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>How a PC/SC reader answers a read of a Type 2 tag (both were measured on a bench).</summary>
    public enum PcscReaderStyle
    {
        /// <summary>The OMNIKEY 5422CL: <c>FF B0</c> returns four pages (wrapping at the end), a start page past the end is 6A82.</summary>
        Omnikey,

        /// <summary>The SCL3711: <c>FF B0</c> returns one page, a start page past the end is 6982.</summary>
        Scl3711
    }

    /// <summary>
    /// A tag with 4-byte pages behind a PC/SC reader, as a script: it answers the pseudo-APDUs <c>FF B0</c> (read) and <c>FF D6</c>
    /// (write) the way the readers were seen to, keeps its memory, and can be made to hide pages, refuse writes, wrap around at the end
    /// or refuse every read (a Classic card does).
    /// </summary>
    public sealed class SimulatedPcscTag
    {
        public SimulatedPcscTag(int pageCount, PcscReaderStyle style = PcscReaderStyle.Omnikey, string capability = "00000000")
        {
            PageCount = pageCount;
            Style = style;
            Memory = new byte[pageCount * 4];

            for (var i = 0; i < Memory.Length; i++)
            {
                Memory[i] = (byte)(i * 7 + 3);
            }

            Array.Copy(Convert.FromHexString(capability), 0, Memory, 12, 4);
        }

        public int PageCount { get; }

        public PcscReaderStyle Style { get; }

        public byte[] Memory { get; }

        /// <summary>Pages from this one on cannot be read (a password with the read protection on).</summary>
        public int? HiddenFrom { get; set; }

        /// <summary>Every read is refused with 6982 (a Classic card without a login).</summary>
        public bool RefusesEveryRead { get; set; }

        /// <summary>The reader never refuses a start page: it goes on at page 0 (a reader that cannot tell the end of the chip).</summary>
        public bool WrapsInsteadOfRefusing { get; set; }

        /// <summary>Pages that refuse a write with 6982.</summary>
        public HashSet<int> ProtectedPages { get; } = new HashSet<int>();

        public byte[] PageBytes(int index) => Memory.AsSpan(index * 4, 4).ToArray();

        public byte[] Handle(byte[] frame)
        {
            if (frame.Length == 5 && frame[0] == 0xFF && frame[1] == 0xB0 && frame[2] == 0x00 && frame[4] == 0x10)
            {
                return Read(frame[3]);
            }

            if (frame.Length == 9 && frame[0] == 0xFF && frame[1] == 0xD6 && frame[2] == 0x00 && frame[4] == 0x04)
            {
                return Write(frame[3], frame.AsSpan(5, 4));
            }

            return new byte[] { 0x6D, 0x00 };
        }

        private byte[] Read(int page)
        {
            if (RefusesEveryRead)
            {
                return new byte[] { 0x69, 0x82 };
            }

            var limit = HiddenFrom ?? PageCount;

            if (page >= limit && !WrapsInsteadOfRefusing)
            {
                return Style == PcscReaderStyle.Omnikey ? new byte[] { 0x6A, 0x82 } : new byte[] { 0x69, 0x82 };
            }

            var pages = Style == PcscReaderStyle.Omnikey ? 4 : 1;
            var data = new List<byte>();

            for (var i = 0; i < pages; i++)
            {
                data.AddRange(PageBytes((page + i) % PageCount));
            }

            data.Add(0x90);
            data.Add(0x00);

            return data.ToArray();
        }

        private byte[] Write(int page, ReadOnlySpan<byte> data)
        {
            if (page >= PageCount)
            {
                return new byte[] { 0x6A, 0x82 };
            }

            if (ProtectedPages.Contains(page))
            {
                return new byte[] { 0x69, 0x82 };
            }

            data.CopyTo(Memory.AsSpan(page * 4, 4));

            return new byte[] { 0x90, 0x00 };
        }
    }

    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is PcscCardLinkTests.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class PcscCardLinkTests
    {
        // One chip of the table on each of the two readers.
        public static IEnumerable<object[]> EveryChipOnEveryReader()
        {
            foreach (var style in new[] { PcscReaderStyle.Omnikey, PcscReaderStyle.Scl3711 })
            {
                yield return new object[] { 16, UltralightVariant.Plain, style };
                yield return new object[] { 20, UltralightVariant.Ev1Mf0ul11, style };
                yield return new object[] { 41, UltralightVariant.Ev1Mf0ul21, style };
                yield return new object[] { 45, UltralightVariant.Ntag213, style };
                yield return new object[] { 48, UltralightVariant.C, style };
                yield return new object[] { 135, UltralightVariant.Ntag215, style };
                yield return new object[] { 231, UltralightVariant.Ntag216, style };
            }
        }

        private static ScriptedSamTransport TransportOf(SimulatedPcscTag tag) => new ScriptedSamTransport(tag.Handle);

        private static byte[] StatusWordOf(int word)
        {
            byte[] answer = { (byte)(word >> 8), (byte)(word & 0xFF) };

            return answer;
        }

        [Theory]
        [MemberData(nameof(EveryChipOnEveryReader))]
        public void TheLayoutOfAChip_IsFoundByCountingItsPages_WithReadsOnly(int pages, UltralightVariant variant, PcscReaderStyle style)
        {
            var transport = TransportOf(new SimulatedPcscTag(pages, style));

            var found = PcscType2Probe.Identify(transport);

            Assert.Equal(PcscType2Finding.Identified, found.Finding);
            Assert.Equal(variant, found.Map!.Variant);
            Assert.Equal(pages, found.Map.PageCount);
            Assert.False(string.IsNullOrEmpty(found.Name));
            Assert.All(transport.Sent, frame => Assert.Equal("FFB0", Convert.ToHexString(frame, 0, 2)));   // nothing but reads
            Assert.True(transport.Sent.Count <= 12, "the pages are counted by bisection, not one by one");
        }

        [Theory]
        [InlineData(20, "NTAG210")]
        [InlineData(41, "NTAG212")]
        public void TwoChipsThatHaveOneLayout_AreNamedBothOfThem(int pages, string other)
        {
            var found = PcscType2Probe.Identify(TransportOf(new SimulatedPcscTag(pages)));

            Assert.Contains(other, found.Name, StringComparison.Ordinal);
            Assert.Contains("MIFARE Ultralight EV1", found.Name, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(30)]
        [InlineData(100)]
        [InlineData(200)]
        public void ANumberOfPagesThatNoChipOfTheTableHas_IsATagThatIsNotIdentified(int pages)
        {
            var found = PcscType2Probe.Identify(TransportOf(new SimulatedPcscTag(pages)));

            Assert.Equal(PcscType2Finding.Unidentified, found.Finding);
            Assert.Null(found.Map);
        }

        [Fact]
        public void APageZeroThatCannotBeRead_IsNoType2Tag_AndNothingElseIsAsked()
        {
            var transport = TransportOf(new SimulatedPcscTag(135) { RefusesEveryRead = true });

            Assert.Equal(PcscType2Finding.NotAType2Tag, PcscType2Probe.Identify(transport).Finding);
            Assert.Single(transport.Sent);
        }

        [Fact]
        public void AReaderThatWrapsAroundAtTheEnd_CannotCountPages_SoTheTagIsNotIdentified()
        {
            var found = PcscType2Probe.Identify(TransportOf(new SimulatedPcscTag(135) { WrapsInsteadOfRefusing = true }));

            Assert.Equal(PcscType2Finding.Unidentified, found.Finding);
        }

        [Theory]
        [InlineData(20, "E110FF00", false)]    // claims 2040 bytes, the layout holds 48
        [InlineData(20, "E1100600", true)]     // exactly 48
        [InlineData(20, "E1100700", false)]    // 56
        [InlineData(135, "E1103E00", true)]    // a formatted NTAG215: 496 bytes
        [InlineData(135, "E1106D00", false)]   // the capacity of an NTAG216 on a chip with 135 pages
        [InlineData(135, "00000000", true)]    // not formatted: nothing is claimed
        [InlineData(135, "12345678", true)]    // data that is no capability container says nothing
        public void ACapabilityContainerThatClaimsMoreThanTheLayoutHolds_MeansAnotherChip(int pages, string capability, bool identified)
        {
            var found = PcscType2Probe.Identify(TransportOf(new SimulatedPcscTag(pages, capability: capability)));

            Assert.Equal(identified ? PcscType2Finding.Identified : PcscType2Finding.Unidentified, found.Finding);
        }

        [Theory]
        [InlineData(41, "Identified")]      // shows the layout of a smaller chip: never a wider one
        [InlineData(20, "Identified")]
        [InlineData(30, "Unidentified")]
        public void ATagThatHidesPagesFromARead_ShowsFewerPages_NeverMore(int hiddenFrom, string expected)
        {
            var found = PcscType2Probe.Identify(TransportOf(new SimulatedPcscTag(135) { HiddenFrom = hiddenFrom }));

            Assert.Equal(expected, found.Finding.ToString());

            if (found.Map != null)
            {
                Assert.True(found.Map.PageCount <= 135);
                Assert.Equal(hiddenFrom, found.Map.PageCount);
            }
        }

        [Fact]
        public void AnAnswerThatIsNotAWholePage_IsNoRead()
        {
            var transport = new ScriptedSamTransport(_ => new byte[] { 0x01, 0x02, 0x90, 0x00 });

            Assert.Null(PcscType2Probe.ReadAt(transport, 0));
            Assert.Equal(PcscType2Finding.NotAType2Tag, PcscType2Probe.Identify(transport).Finding);
        }

        [Theory]
        [InlineData("0102030463 00")]
        [InlineData("0102030490 01")]
        [InlineData("010203040102030405060708090A0B0C 6282")]
        public void AnAnswerWithDataAndAStatusWordThatIsNot9000_IsNoRead(string answer)
        {
            var transport = new ScriptedSamTransport(_ => Hex.Bytes(answer));

            Assert.Null(PcscType2Probe.ReadAt(transport, 0));
            Assert.Equal(PcscType2Finding.NotAType2Tag, PcscType2Probe.Identify(transport).Finding);
        }

        [Fact]
        public void AReaderThatAnswersNothing_IsNoRead()
        {
            var transport = new ScriptedSamTransport(_ => Array.Empty<byte>());

            Assert.Equal(PcscType2Finding.NotAType2Tag, PcscType2Probe.Identify(transport).Finding);
        }

        private static async Task<(PcscLinkReader Reader, IType2TagSession Tag, ICardSession Session, int Probe)> OpenTagAsync(SimulatedPcscTag tag, string atr = NtagAtr)
        {
            var reader = new PcscLinkReader(atr, tag.Handle);
            var (host, _, _) = HostFor(reader);
            var result = await host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Opened, result.Status);

            return (reader, result.Session!.Type2!, result.Session, reader.Card.Sent.Count);
        }

        private static IEnumerable<string> After(PcscLinkReader reader, int probeFrames) =>
            reader.Card.Sent.Skip(probeFrames).Select(frame => Convert.ToHexString(frame));

        [Fact]
        public async Task ANtagOnTheOmnikey_IsASessionOfTheKindType2_WithTheChipThatTheProbeFound()
        {
            var tag = new SimulatedPcscTag(135, capability: "E1103E00");

            var (reader, type2, session, _) = await OpenTagAsync(tag);
            using (session)
            {
                Assert.Equal(CardSessionKind.Type2, session.Kind);
                Assert.Null(session.Type4);
                Assert.Equal("NTAG215", session.ChipTypeName);
                Assert.Equal(Uid, session.Uid);
                Assert.True(type2.Chip.IsIdentified);
                Assert.Equal("NTAG215", type2.Chip.Name);
                Assert.Equal(135, type2.Chip.PageCount);
                Assert.Equal(4, type2.Chip.FirstUserPage);
                Assert.Equal(129, type2.Chip.LastUserPage);
                Assert.Equal(1, reader.Connects);
                Assert.Equal(0, reader.Gate.CurrentCount);   // the session holds the reader
                Assert.Equal(0, reader.Disconnects);
            }

            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task TheNameOfAChipThatIsTwoChips_IsShownAsItIs()
        {
            var (_, type2, session, _) = await OpenTagAsync(new SimulatedPcscTag(20));
            using (session)
            {
                Assert.Equal("MIFARE Ultralight EV1 (MF0UL11) or NTAG210", type2.Chip.Name);
                Assert.Equal("MIFARE Ultralight EV1 (MF0UL11) or NTAG210", session.ChipTypeName);
                Assert.Equal(15, type2.Chip.LastUserPage);
            }
        }

        [Theory]
        [InlineData(PcscReaderStyle.Omnikey, new[] { "FFB0000410", "FFB0000810" })]
        [InlineData(PcscReaderStyle.Scl3711, new[] { "FFB0000410", "FFB0000510", "FFB0000610", "FFB0000710", "FFB0000810", "FFB0000910", "FFB0000A10", "FFB0000B10" })]
        public async Task EightPages_AreReadWithTheFramesOfTheReader_AndComeBackWholeAndInOrder(PcscReaderStyle style, string[] expected)
        {
            var tag = new SimulatedPcscTag(135, style);
            var (reader, type2, session, probe) = await OpenTagAsync(tag);
            using (session)
            {
                var read = await type2.ReadPagesAsync(4, 8);

                Assert.True(read.IsOk);
                Assert.Equal(tag.Memory.AsSpan(16, 32).ToArray(), read.Data.ToArray());
                Assert.Equal(expected, After(reader, probe));
            }
        }

        [Fact]
        public async Task AReadThatReachesTheEnd_TakesOnlyTheAskedPages_NotWhatTheReaderWrapsAroundTo()
        {
            var tag = new SimulatedPcscTag(135);   // the OMNIKEY style is the default: it wraps around at the end
            var (reader, type2, session, probe) = await OpenTagAsync(tag);
            using (session)
            {
                var read = await type2.ReadPagesAsync(130, 5);

                Assert.True(read.IsOk);
                Assert.Equal(tag.Memory.AsSpan(130 * 4, 20).ToArray(), read.Data.ToArray());
                Assert.Equal(new[] { "FFB0008210", "FFB0008610" }, After(reader, probe));   // the second read wraps; its last 12 bytes are thrown away
            }
        }

        [Fact]
        public async Task APageOutsideTheChip_IsRefusedByTheHost_AndNothingIsSent()
        {
            var (reader, type2, session, probe) = await OpenTagAsync(new SimulatedPcscTag(135));
            using (session)
            {
                Assert.Equal(CardIoStatus.OutOfRange, (await type2.ReadPagesAsync(135, 1)).Status);
                Assert.Empty(After(reader, probe));
            }
        }

        [Fact]
        public async Task AWriteOfAUserPage_IsOneFrame_AndIsReadBack()
        {
            var tag = new SimulatedPcscTag(135);
            var (reader, type2, session, probe) = await OpenTagAsync(tag);
            using (session)
            {
                var written = await type2.WritePageAsync(10, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });

                Assert.Equal(CardIoStatus.Ok, written.Status);
                Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, tag.PageBytes(10));
                Assert.Equal(new[] { "FFD6000A04DEADBEEF", "FFB0000A10" }, After(reader, probe));   // the write, then its read-back
            }
        }

        [Fact]
        public async Task AWriteThatTheTagReadsBackDifferently_IsAReadBackMismatch()
        {
            // A tag that says yes and keeps the old bytes (a lock that the reader does not report).
            var tag = new SimulatedPcscTag(135);
            var reader = new PcscLinkReader(NtagAtr, frame => frame[1] == 0xD6 ? new byte[] { 0x90, 0x00 } : tag.Handle(frame));
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(CardIoStatus.ReadBackMismatch, (await session.Type2!.WritePageAsync(10, new byte[] { 1, 2, 3, 4 })).Status);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(130)]   // dynamic lock bytes of an NTAG215
        [InlineData(133)]   // the password
        [InlineData(134)]   // the PACK
        [InlineData(135)]   // past the chip
        public async Task AWriteOutsideTheUserMemory_IsRefusedByTheHost_AndNothingIsSent(int page)
        {
            var (reader, type2, session, probe) = await OpenTagAsync(new SimulatedPcscTag(135));
            using (session)
            {
                var written = await type2.WritePageAsync(page, new byte[4]);

                Assert.True(written.Status is CardIoStatus.NotAllowed or CardIoStatus.OutOfRange);
                Assert.Empty(After(reader, probe));
            }
        }

        [Fact]
        public async Task APageThatTheTagProtects_ComesBackAsACardStatus_WithTheWordOfTheReader()
        {
            var tag = new SimulatedPcscTag(135);
            tag.ProtectedPages.Add(10);
            var (_, type2, session, _) = await OpenTagAsync(tag);
            using (session)
            {
                var refused = await type2.WritePageAsync(10, new byte[4]);

                Assert.Equal(CardIoStatus.CardStatus, refused.Status);
                Assert.Equal(0x6982, refused.StatusWord);
            }
        }

        [Theory]
        [InlineData(0x6A83)]
        [InlineData(0x6B00)]
        public async Task TheOtherWaysAReaderSaysNoSuchPage_AreTheOneTheSessionKnows(int word)
        {
            var tag = new SimulatedPcscTag(135);
            var reader = new PcscLinkReader(NtagAtr, frame => frame[1] == 0xD6 ? StatusWordOf(word) : tag.Handle(frame));
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            var refused = await session.Type2!.WritePageAsync(10, new byte[4]);

            Assert.Equal(CardIoStatus.CardStatus, refused.Status);
            Assert.Equal(0x6A82, refused.StatusWord);
        }

        [Fact]
        public async Task ATagThatIsNotIdentified_CanBeRead_ButNeverWritten()
        {
            var tag = new SimulatedPcscTag(30);
            var (reader, type2, session, probe) = await OpenTagAsync(tag);
            using (session)
            {
                Assert.False(type2.Chip.IsIdentified);

                var read = await type2.ReadPagesAsync(10, 2);
                Assert.True(read.IsOk);
                Assert.Equal(tag.Memory.AsSpan(40, 8).ToArray(), read.Data.ToArray());

                Assert.Equal(CardIoStatus.ChipNotIdentified, (await type2.WritePageAsync(10, new byte[4])).Status);
                Assert.DoesNotContain(After(reader, probe), frame => frame.StartsWith("FFD6", StringComparison.Ordinal));
            }
        }

        [Fact]
        public async Task ACardThatIsNoType2Tag_IsNotSupported_AfterOneRead_AndTheCardIsLetGo()
        {
            // A card of another kind behind an ATR that looks like a tag of part 3 (the ATR names no Classic card).
            var tag = new SimulatedPcscTag(135) { RefusesEveryRead = true };
            var reader = new PcscLinkReader(NtagAtr, tag.Handle);
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.CardNotSupported, (await host.OpenSessionAsync()).Status);

            Assert.Equal(new[] { "FFB0000010" }, reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
        }

        [Fact]
        public async Task ATagWithoutAUid_IsAFailure_AndNothingIsSentToIt()
        {
            var reader = new PcscLinkReader(NtagAtr, new SimulatedPcscTag(135).Handle) { UidOfCard = string.Empty };
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Empty(reader.Card.Sent);
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task AFaultOfTheReaderWhileTheChipIsCounted_IsAFailure_AndTheGateIsGivenBack()
        {
            var reader = new PcscLinkReader(NtagAtr, _ => throw new TimeoutException("SCARD_W_REMOVED_CARD"));
            var (host, coordinator, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.True(coordinator.IsIdle);
        }

        [Fact]
        public async Task AFaultOfTheReaderDuringARead_IsATransportError_AndTheReadIsNotRepeated()
        {
            var tag = new SimulatedPcscTag(135);
            var probing = true;
            var reader = new PcscLinkReader(NtagAtr, frame => probing ? tag.Handle(frame) : throw new TimeoutException("SCARD_W_REMOVED_CARD"));
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            probing = false;
            var before = reader.Card.Sent.Count;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type2!.ReadPagesAsync(4, 1)).Status);
            Assert.Equal(before + 1, reader.Card.Sent.Count);
        }

        [Fact]
        public async Task AReadThatTheReaderAnswersWithLessThanAPage_IsATransportError_NotAShiftedRead()
        {
            var tag = new SimulatedPcscTag(135);
            var probing = true;
            var reader = new PcscLinkReader(NtagAtr, frame => probing ? tag.Handle(frame) : new byte[] { 0x01, 0x02, 0x90, 0x00 });
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            probing = false;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type2!.ReadPagesAsync(4, 2)).Status);
        }
    }
}
