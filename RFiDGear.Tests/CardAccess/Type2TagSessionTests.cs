#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.Ultralight;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>
    /// What an extension can do to a Type 2 tag: read, and write user pages of a chip whose layout is known. The protected pages
    /// (UID, lock bytes, the one-time programmable capability container, configuration, password) are taken from the layout table
    /// of the core and are refused without a frame.
    /// </summary>
    public class Type2TagSessionTests
    {
        private static (CardSessionImpl Session, SimulatedType2Link Link, IType2TagSession Tag) Open(UltralightVariant? variant)
        {
            var map = variant == null ? null : UltralightMemoryMap.For(variant.Value);
            var link = new SimulatedType2Link(map, map?.PageCount ?? 135);
            for (var i = 0; i < link.Memory.Length; i++)
            {
                link.Memory[i] = (byte)(i * 7 + 3);
            }

            var session = new CardSessionImpl(new TestCardLink("047D03B2D73884", CardSessionKind.Type2, type2: link), release: null);

            return (session, link, session.Type2!);
        }

        [Theory]
        [InlineData(UltralightVariant.Plain, "MIFARE Ultralight", 16, 15)]
        [InlineData(UltralightVariant.C, "MIFARE Ultralight C", 48, 39)]
        [InlineData(UltralightVariant.Ev1Mf0ul11, "MIFARE Ultralight EV1 (MF0UL11)", 20, 15)]
        [InlineData(UltralightVariant.Ev1Mf0ul21, "MIFARE Ultralight EV1 (MF0UL21)", 41, 35)]
        [InlineData(UltralightVariant.Ntag213, "NTAG213", 45, 39)]
        [InlineData(UltralightVariant.Ntag215, "NTAG215", 135, 129)]
        [InlineData(UltralightVariant.Ntag216, "NTAG216", 231, 225)]
        public void TheChipIsDescribedByTheLayoutOfTheCore(UltralightVariant variant, string name, int pages, int lastUserPage)
        {
            var (session, _, tag) = Open(variant);
            using (session)
            {
                Assert.True(tag.Chip.IsIdentified);
                Assert.Equal(name, tag.Chip.Name);
                Assert.Equal(pages, tag.Chip.PageCount);
                Assert.Equal(4, tag.Chip.FirstUserPage);
                Assert.Equal(lastUserPage, tag.Chip.LastUserPage);
            }
        }

        [Fact]
        public void AChipThatIsNotIdentified_SaysSo()
        {
            var (session, _, tag) = Open(null);
            using (session)
            {
                Assert.False(tag.Chip.IsIdentified);
                Assert.Null(tag.Chip.Name);
                Assert.Equal(0, tag.Chip.PageCount);
                Assert.Equal(-1, tag.Chip.LastUserPage);
            }
        }

        [Fact]
        public async Task EveryPageOfEveryChip_IsEitherWrittenOnceAndReadBack_OrRefusedWithoutAFrame()
        {
            foreach (var variant in Enum.GetValues<UltralightVariant>())
            {
                var map = UltralightMemoryMap.For(variant);
                for (var page = 0; page < map.PageCount + 3; page++)
                {
                    var (session, link, tag) = Open(variant);
                    using (session)
                    {
                        var result = await tag.WritePageAsync(page, new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 });

                        if (map.IsUserPage(page))
                        {
                            Assert.True(result.IsOk, $"{variant} page {page}: {result.Status}");
                            Assert.Equal(new[] { (page, "A1B2C3D4") }, link.Writes);
                            Assert.Equal(new[] { page }, link.Reads); // one read-back
                        }
                        else
                        {
                            var expected = map.Contains(page) ? CardIoStatus.NotAllowed : CardIoStatus.OutOfRange;
                            Assert.True(result.Status == expected, $"{variant} page {page}: {result.Status}, expected {expected}");
                            Assert.Empty(link.Writes);
                            Assert.Empty(link.Reads);
                        }
                    }
                }
            }
        }

        [Fact]
        public async Task TheCapabilityContainerAndTheUidPages_AreNeverWritten()
        {
            // Page 3 is one-time programmable: a wrong value stays for good. The core Ultralight task has the opt-in for it.
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                foreach (var page in new[] { 0, 1, 2, 3 })
                {
                    Assert.Equal(CardIoStatus.NotAllowed, (await tag.WritePageAsync(page, new byte[] { 0xE1, 0x10, 0x3E, 0x00 })).Status);
                }

                foreach (var page in new[] { 130, 131, 132, 133, 134 })
                {
                    Assert.Equal(CardIoStatus.NotAllowed, (await tag.WritePageAsync(page, new byte[4])).Status);
                }

                Assert.Empty(link.Writes);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(5)]
        public async Task AWriteThatIsNotFourBytes_IsOutOfRange_AndNothingIsSent(int length)
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                Assert.Equal(CardIoStatus.OutOfRange, (await tag.WritePageAsync(4, new byte[length])).Status);
                Assert.Empty(link.Writes);
            }
        }

        [Fact]
        public async Task AChipThatIsNotIdentified_IsReadButNeverWritten()
        {
            var (session, link, tag) = Open(null);
            using (session)
            {
                Assert.True((await tag.ReadPagesAsync(3, 2)).IsOk);
                Assert.Equal(CardIoStatus.ChipNotIdentified, (await tag.WritePageAsync(4, new byte[4])).Status);
                Assert.Equal(CardIoStatus.ChipNotIdentified, (await tag.WritePageAsync(0, new byte[4])).Status);
                Assert.Empty(link.Writes);
            }
        }

        [Fact]
        public async Task AWriteReadsTheSameBytesBack()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                var result = await tag.WritePageAsync(4, new byte[] { 0x03, 0x00, 0xFE, 0x00 });

                Assert.True(result.IsOk);
                Assert.Equal(0x9000, result.StatusWord);
                Assert.Equal("0300FE00", Hex.Text(link.Memory.AsSpan(16, 4)));
            }
        }

        [Fact]
        public async Task AWriteThatReadsBackDifferently_IsAMismatch_WithWhatTheTagHolds()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.CorruptWrites = true;
            using (session)
            {
                var result = await tag.WritePageAsync(4, new byte[] { 0x03, 0x00, 0xFE, 0x00 });

                Assert.Equal(CardIoStatus.ReadBackMismatch, result.Status);
                Assert.Equal("FC00FE00", Hex.Text(result.Data.Span));
                Assert.Single(link.Writes); // never repeated
            }
        }

        [Fact]
        public async Task AWriteWhoseReadBackCannotBeMade_IsATransportError_NotASuccess()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.DropReadBack = true;
            using (session)
            {
                Assert.Equal(CardIoStatus.TransportError, (await tag.WritePageAsync(4, new byte[4])).Status);
                Assert.Single(link.Writes);
            }
        }

        [Fact]
        public async Task AProtectedTagThatRefusesTheWrite_IsReportedWithItsStatusWord_AndNoReadBackIsAsked()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.RefuseWritesWith = 0x6982;
            using (session)
            {
                var result = await tag.WritePageAsync(4, new byte[4]);

                Assert.Equal(CardIoStatus.CardStatus, result.Status);
                Assert.Equal(0x6982, result.StatusWord);
                Assert.Single(link.Writes);
                Assert.Empty(link.Reads);
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task ASilentTag_AndAThrowingLink_AreTransportErrors(bool silent, bool throws)
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.Silent = silent;
            link.Throws = throws;
            using (session)
            {
                Assert.Equal(CardIoStatus.TransportError, (await tag.ReadPagesAsync(4, 1)).Status);
                Assert.Equal(CardIoStatus.TransportError, (await tag.WritePageAsync(4, new byte[4])).Status);
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task ALinkThatGivesUpWithACancellation_DuringAWriteOrItsReadBack_IsATransportError_NotACancelledCall(bool onWrite, bool onReadBack)
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.CancelsOnWrite = onWrite;
            link.CancelsOnReadBack = onReadBack;
            using (session)
            {
                var result = await tag.WritePageAsync(4, new byte[] { 1, 2, 3, 4 });

                // The write may or may not have happened: an unknown outcome, never "cancelled" (which would say nothing was sent).
                Assert.Equal(CardIoStatus.TransportError, result.Status);
                Assert.Single(link.Writes); // never repeated
            }
        }

        [Fact]
        public async Task ALinkThatGivesUpWithACancellation_DuringARead_IsATransportError()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.CancelsOnReadBack = true;
            using (session)
            {
                Assert.Equal(CardIoStatus.Ok, (await tag.ReadPagesAsync(4, 1)).Status); // no write yet: the knob is for reads after a write
                link.Writes.Add((4, "00000000"));

                Assert.Equal(CardIoStatus.TransportError, (await tag.ReadPagesAsync(4, 1)).Status);
            }
        }

        [Fact]
        public async Task TheLogOfAThrowingLink_HoldsTheTypeOfTheException_AndNothingThatTheCardOrTheReaderSaid()
        {
            using var logs = CapturedLogs.Install();
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.Throws = true;
            using (session)
            {
                await tag.ReadPagesAsync(4, 1);
            }

            var written = logs.All().Select(CapturedLogs.EverythingWrittenFor).ToList();
            Assert.Contains(written, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
            Assert.DoesNotContain(written, line => line.Contains("04 7D 03 B2", StringComparison.Ordinal) || line.Contains("card data", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AReadReturnsFourBytesPerPage()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                var result = await tag.ReadPagesAsync(3, 3);

                Assert.True(result.IsOk);
                Assert.Equal(12, result.Data.Length);
                Assert.Equal(link.Memory.AsSpan(12, 12).ToArray(), result.Data.ToArray());
            }
        }

        [Fact]
        public async Task ALinkThatReturnsTheWrongAmount_IsATransportError_BecauseThePagesWouldBeShifted()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            link.ShortenReadsBy = 1;
            using (session)
            {
                Assert.Equal(CardIoStatus.TransportError, (await tag.ReadPagesAsync(4, 2)).Status);
            }
        }

        [Fact]
        public async Task AReadOutsideTheLimits_IsOutOfRange_AndNothingIsSent()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                foreach (var (first, count) in new[] { (-1, 1), (0, 0), (0, -1), (0, 65), (4, int.MaxValue), (int.MaxValue, 1), (135, 1), (134, 2), (130, 6) })
                {
                    Assert.True((await tag.ReadPagesAsync(first, count)).Status == CardIoStatus.OutOfRange, $"{first},{count}");
                }

                Assert.Empty(link.Reads);
                Assert.Equal(64, tag.MaxReadPages);

                // The edges that are inside: the last page, and 64 pages from the start.
                Assert.True((await tag.ReadPagesAsync(134, 1)).IsOk);
                Assert.True((await tag.ReadPagesAsync(0, 64)).IsOk);
            }
        }

        [Fact]
        public async Task TheKeyOfAnUltralightC_IsNeverRead_BecauseAReadThatReachesItGoesOnAtPageZero()
        {
            var (session, link, tag) = Open(UltralightVariant.C);
            using (session)
            {
                Assert.True((await tag.ReadPagesAsync(40, 4)).IsOk);
                Assert.Equal(CardIoStatus.OutOfRange, (await tag.ReadPagesAsync(43, 2)).Status);
                Assert.Equal(CardIoStatus.OutOfRange, (await tag.ReadPagesAsync(44, 4)).Status);
                Assert.Equal(new[] { 40 }, link.Reads);
            }
        }

        [Fact]
        public async Task AChipThatIsNotIdentified_IsReadOnlyWithinTheLargestChipOfTheFamily()
        {
            var (session, link, tag) = Open(null);
            using (session)
            {
                Assert.True((await tag.ReadPagesAsync(0, 64)).IsOk);

                // 167 + 64 = 231 is the end of the largest chip: the read is made, and the tag (here one with 135 pages) refuses it.
                var past = await tag.ReadPagesAsync(167, 64);
                Assert.Equal(CardIoStatus.CardStatus, past.Status);
                Assert.Equal(0x6A82, past.StatusWord);
                Assert.Contains(167, link.Reads);

                // One page further is no page of any chip of the family: not asked at all.
                var readsBefore = link.Reads.Count;
                Assert.Equal(CardIoStatus.OutOfRange, (await tag.ReadPagesAsync(168, 64)).Status);
                Assert.Equal(readsBefore, link.Reads.Count);
            }
        }

        [Fact]
        public async Task AfterTheSessionIsDisposed_EveryCallAnswersClosed()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            session.Dispose();

            Assert.Equal(CardIoStatus.SessionClosed, (await tag.ReadPagesAsync(4, 1)).Status);
            Assert.Equal(CardIoStatus.SessionClosed, (await tag.WritePageAsync(4, new byte[4])).Status);
            Assert.Empty(link.Reads);
            Assert.Empty(link.Writes);
        }

        [Fact]
        public async Task ACancelledCall_SendsNothing()
        {
            var (session, link, tag) = Open(UltralightVariant.Ntag215);
            using (session)
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tag.WritePageAsync(4, new byte[4], cts.Token));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tag.ReadPagesAsync(4, 1, cts.Token));
                Assert.Empty(link.Writes);
                Assert.Empty(link.Reads);
            }
        }
    }
}
