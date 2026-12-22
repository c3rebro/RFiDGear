#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Elatec.NET;
using Elatec.NET.Cards.Mifare;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.Ultralight;
using RFiDGear.Tests.Reader;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>
    /// A session of an extension on a TWN4, through the real host, the real provider and the real Elatec reader layer, with the antenna
    /// and the tags in memory: what is sent to the tag, who holds the port, and what a refusal of the tag looks like to the extension.
    /// </summary>
    public class ElatecCardLinkTests
    {
        private const string Uid = "047D03B2D73884";

        private static (CardAccessHostImpl Host, ExtensionOperationCoordinator Coordinator, ReaderAccessGate Gate) HostFor(ReaderDevice? reader)
        {
            var coordinator = new ExtensionOperationCoordinator();
            var gate = new ReaderAccessGate();
            var host = new CardAccessHostImpl(coordinator, gate, new ReaderDeviceCardLinkProvider(() => reader));

            return (host, coordinator, gate);
        }

        // The answers of a DESFire card with the NDEF application, as it was seen on the TWN4 (the frames of the update procedure are
        // answered with 9000 and the capability container reads like the one of the EV3 of the spikes).
        private static byte[] NdefCard(byte[] frame) => Convert.ToHexString(frame) switch
        {
            "00B000000F" => Convert.FromHexString("000F20003A00340406E10408000000" + "9000"),
            "00B0000002" => Convert.FromHexString("0012" + "9000"),
            _ => new byte[] { 0x90, 0x00 },
        };

        [Fact]
        public async Task AType4Tag_IsCarriedThroughTheFramesOfTheReader_AndNothingElseIsSent()
        {
            var reader = new Type4TestReader(NdefCard);
            var (host, _, _) = HostFor(reader);

            using var session = (await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = Uid })).Session!;

            Assert.Equal(CardSessionKind.Iso14443Part4, session.Kind);
            Assert.Equal(Uid, session.Uid);
            Assert.Equal("ISO 14443-4", session.ChipTypeName);
            Assert.Null(session.Type2);

            var tag = session.Type4!;
            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
            Assert.True((await tag.SelectFileAsync(0xE103)).IsOk);
            var cc = await tag.ReadBinaryAsync(0, 15);
            Assert.True((await tag.SelectFileAsync(0xE104)).IsOk);
            var nlen = await tag.ReadBinaryAsync(0, 2);

            Assert.Equal("000F20003A00340406E10408000000", Hex.Text(cc.Data.Span));
            Assert.Equal("0012", Hex.Text(nlen.Data.Span));
            Assert.Equal(
                new[] { "00A4040007D276000085010100", "00A4000C02E103", "00B000000F", "00A4000C02E104", "00B0000002" },
                reader.Frames);
            Assert.Equal(1, reader.Searches); // one search opens the session; nothing searches again while it lives
        }

        [Fact]
        public async Task TheSessionHoldsThePortOfTheReader_UntilItIsDisposed()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            var (host, coordinator, gate) = HostFor(reader);

            var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(0, reader.PortLock.CurrentCount);

            // Everything else that talks to the reader waits for the port: here a page call of a task.
            var waiting = reader.ReadMifareUltralightPagesAsync(UltralightAccess.Open(UltralightExpectation.Ntag215), 4, 1);
            Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(150)));

            session.Dispose();

            Assert.True((await waiting.WaitAsync(TimeSpan.FromSeconds(10))).Succeeded); // it ran once the session had let go (a limit: a port that is never given back must fail the test, not hang it)
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task AReaderThatIsInUse_AnswersBusy_AndIsNotWaitedFor()
        {
            var reader = new Type4TestReader();
            var (host, coordinator, gate) = HostFor(reader);
            await reader.PortLock.WaitAsync(); // a task dialog has the port

            var result = await host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Busy, result.Status);
            Assert.Equal(0, reader.Searches);
            Assert.Equal(0, reader.PortLock.CurrentCount); // still the dialog's
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
            reader.PortLock.Release();
        }

        [Fact]
        public async Task NoReaderAtAll_IsNoReader()
        {
            var (host, _, _) = HostFor(null);

            Assert.Equal(CardSessionOpenStatus.NoReader, (await host.OpenSessionAsync()).Status);

            var disconnected = new Type4TestReader { Connected = false };
            var (host2, _, _) = HostFor(disconnected);

            Assert.Equal(CardSessionOpenStatus.NoReader, (await host2.OpenSessionAsync()).Status);
            Assert.Equal(0, disconnected.Searches);
            Assert.Equal(1, disconnected.PortLock.CurrentCount);
        }

        [Fact]
        public async Task NoTag_IsNoCard_AndThePortIsGivenBack()
        {
            var reader = new Type4TestReader { TagOnReader = false };
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.NoCard, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.PortLock.CurrentCount);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
        }

        [Fact]
        public async Task ATagOfAnotherTechnology_IsNotSupported_AndNothingIsSentToIt()
        {
            var reader = new Type4TestReader { IsIso14443A = false, Sak = null };
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.CardNotSupported, (await host.OpenSessionAsync()).Status);

            Assert.Empty(reader.Frames);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task ASearchWithoutAUidOrWithoutASak_IsAFailure_BecauseTheHostBindsASessionToAUid()
        {
            foreach (var reader in new[] { new Type4TestReader { Uid = Array.Empty<byte>() }, new Type4TestReader { Sak = null } })
            {
                var (host, _, _) = HostFor(reader);

                Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);
                Assert.Empty(reader.Frames);
                Assert.Equal(1, reader.PortLock.CurrentCount);
            }
        }

        [Fact]
        public async Task AnotherUid_IsNotGivenASession_AndNoFrameIsSentToThatCard()
        {
            var reader = new Type4TestReader();
            var (host, _, _) = HostFor(reader);

            var result = await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04AABBCCDDEEFF" });

            Assert.Equal(CardSessionOpenStatus.UidMismatch, result.Status);
            Assert.Empty(reader.Frames);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task AFaultOfTheReaderWhileSearching_IsAFailure_ThePortIsGivenBack_AndTheLogHoldsOnlyTheType()
        {
            using var logs = CapturedLogs.Install();
            var reader = new Type4TestReader { SearchThrows = new InvalidOperationException("COM28 said: 04 7D 03 B2") };
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.PortLock.CurrentCount);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
            var written = logs.All().Select(CapturedLogs.EverythingWrittenFor).ToList();
            Assert.Contains(written, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
            Assert.DoesNotContain(written, line => line.Contains("COM28", StringComparison.Ordinal) || line.Contains("04 7D 03 B2", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ACancelledRequest_NeverReachesTheAntenna()
        {
            var reader = new Type4TestReader();
            var (host, _, _) = HostFor(reader);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.OpenSessionAsync(null, cts.Token));

            Assert.Equal(0, reader.Searches);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task ATagThatIsTakenAwayMidSession_AnswersNothing_AndIsATransportError()
        {
            var reader = new Type4TestReader(NdefCard);
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);

            reader.TagOnReader = false;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type4.SelectFileAsync(0xE104)).Status);
        }

        [Fact]
        public async Task AFaultOfTheReaderWhileTransmitting_IsATransportError_AndTheFrameIsNotRepeated()
        {
            var reader = new Type4TestReader { ExchangeThrows = new TimeoutException("COM28 timeout") };
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type4!.SelectNdefApplicationAsync()).Status);
            Assert.Single(reader.Frames);
        }

        [Fact]
        public async Task TheLinkOfTheReader_GivesBackThePortOnce_AndACancelledOpenNeverSearches()
        {
            var reader = new Type4TestReader();

            var opened = await reader.OpenCardLinkAsync(CancellationToken.None);
            Assert.Equal(CardSessionOpenStatus.Opened, opened.Status);
            Assert.Equal(0, reader.PortLock.CurrentCount);

            opened.Link!.Dispose();
            Assert.Equal(1, reader.PortLock.CurrentCount);

            opened.Link.Dispose(); // a second dispose must not release a port that somebody else took meanwhile
            Assert.True(reader.PortLock.Wait(0));
            opened.Link.Dispose();
            Assert.Equal(0, reader.PortLock.CurrentCount);
            reader.PortLock.Release();

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var searches = reader.Searches;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.OpenCardLinkAsync(cts.Token));
            Assert.Equal(searches, reader.Searches);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task AFrameLongerThanTheReaderTakes_IsNeverSent()
        {
            // The host never builds one (240 bytes of data and a header of 5 is the most); the link does not rely on that.
            var reader = new Type4TestReader();
            var link = new ElatecType4Link(reader);

            Assert.Null(await link.TransceiveAsync(new byte[256]));
            Assert.Empty(reader.Frames);

            Assert.NotNull(await link.TransceiveAsync(new byte[255]));
            Assert.Single(reader.Frames);
            await Assert.ThrowsAsync<ArgumentNullException>(() => link.TransceiveAsync(null!));
        }

        [Fact]
        public async Task TheProviderOfTheApplication_IsNoReader_WithoutAReader_AndAsksTheReaderThatIsInUseEveryTime()
        {
            var current = (ReaderDevice?)null;
            var provider = new ReaderDeviceCardLinkProvider(() => current);

            Assert.Equal(CardSessionOpenStatus.NoReader, (await provider.OpenAsync(CancellationToken.None)).Status);

            current = new Type4TestReader { TagOnReader = false };
            Assert.Equal(CardSessionOpenStatus.NoCard, (await provider.OpenAsync(CancellationToken.None)).Status);

            current = new Type4TestReader();
            var opened = await provider.OpenAsync(CancellationToken.None);
            Assert.Equal(CardSessionOpenStatus.Opened, opened.Status);
            opened.Link!.Dispose();

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.OpenAsync(cts.Token));
        }

        // ---- Type 2 -------------------------------------------------------------------------------------------------------

        [Fact]
        public async Task AnNtag215_IsIdentified_AndItsPagesAreReadAndWritten_ThroughThePageEngineOfTheReader()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            var (host, _, _) = HostFor(reader);

            using var session = (await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04010203040506" })).Session!;

            Assert.Equal(CardSessionKind.Type2, session.Kind);
            Assert.Equal("04010203040506", session.Uid);
            Assert.Equal("Ntag215", session.ChipTypeName);
            Assert.Null(session.Type4);
            var tag = session.Type2!;
            Assert.True(tag.Chip.IsIdentified);
            Assert.Equal("NTAG215", tag.Chip.Name);
            Assert.Equal(135, tag.Chip.PageCount);
            Assert.Equal(129, tag.Chip.LastUserPage);

            var read = await tag.ReadPagesAsync(4, 2);
            Assert.True(read.IsOk);
            Assert.Equal(reader.PagesOf(4, 2), read.Data.ToArray());

            var written = await tag.WritePageAsync(4, new byte[] { 0x03, 0x00, 0xFE, 0x00 });
            Assert.True(written.IsOk);
            Assert.Equal("0300FE00", Hex.Text(reader.Memory.AsSpan(16, 4)));
        }

        [Fact]
        public async Task TheProtectedPagesOfAnNtag_AreNeverWritten_AndNothingReachesTheChip()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            var callsBefore = reader.Calls.Count;

            foreach (var page in new[] { 0, 1, 2, 3, 130, 131, 132, 133, 134 })
            {
                Assert.Equal(CardIoStatus.NotAllowed, (await session.Type2!.WritePageAsync(page, new byte[4])).Status);
            }

            Assert.Equal(callsBefore, reader.Calls.Count); // the host refused them: the reader layer was not even asked
            Assert.Equal(0, reader.CountStartingWith("write"));
        }

        [Fact]
        public async Task ATagThatRefusesAWrite_IsReportedAsASecurityRefusal()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            reader.RefusedWrites.Add(4);
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            var refused = await session.Type2!.WritePageAsync(4, new byte[] { 1, 2, 3, 4 });

            Assert.Equal(CardIoStatus.CardStatus, refused.Status);
            Assert.Equal(LinkStatusWords.SecurityStatusNotSatisfied, refused.StatusWord);
        }

        [Fact]
        public async Task APasswordProtectedTag_IsDiagnosedNotUnlocked_AndNoAuthenticationIsEverSent()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215) { ReadProtectedFromPage = 4 };
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            var refused = await session.Type2!.ReadPagesAsync(4, 1);

            Assert.Equal(CardIoStatus.CardStatus, refused.Status);
            Assert.Equal(LinkStatusWords.SecurityStatusNotSatisfied, refused.StatusWord);
            Assert.Equal(0, reader.CountOf("pwd"));
            Assert.Equal(0, reader.CountOf("authC"));
        }

        [Fact]
        public async Task ATagThatWasSwappedForAnotherKind_IsRefused_AndNoPageOfItIsTouched()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            // The next selection finds a chip that is not the one that was identified (the reader tells it again before every call).
            reader.SubTypeOfLaterSelections = MifareChipSubType.MifareUltralightC;
            var writes = reader.CountStartingWith("write");

            var refused = await session.Type2!.WritePageAsync(4, new byte[4]);

            Assert.Equal(CardIoStatus.CardStatus, refused.Status);
            Assert.Equal(LinkStatusWords.ConditionsOfUseNotSatisfied, refused.StatusWord);
            Assert.Equal(writes, reader.CountStartingWith("write"));
        }

        [Fact]
        public async Task ATagThatIsTakenAwayMidSession_IsATransportError()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            reader.TagOnReader = false;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type2!.ReadPagesAsync(4, 1)).Status);
            Assert.Equal(CardIoStatus.TransportError, (await session.Type2.WritePageAsync(4, new byte[4])).Status);
        }

        [Theory]
        [InlineData(UltralightVariant.Plain, "MIFARE Ultralight", 16)]
        [InlineData(UltralightVariant.Ev1Mf0ul21, "MIFARE Ultralight EV1 (MF0UL21)", 41)]
        [InlineData(UltralightVariant.Ntag213, "NTAG213", 45)]
        [InlineData(UltralightVariant.Ntag216, "NTAG216", 231)]
        public async Task EveryChipOfTheFamily_IsIdentifiedByTheEngine(UltralightVariant variant, string name, int pages)
        {
            var reader = new UltralightTestReader(variant);
            var (host, _, _) = HostFor(reader);

            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(name, session.Type2!.Chip.Name);
            Assert.Equal(pages, session.Type2.Chip.PageCount);
        }

        [Fact]
        public async Task AClassicChip_IsNotSupported_AndNothingIsReadOrWritten()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215) { SubType = MifareChipSubType.MifareClassic };
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.CardNotSupported, (await host.OpenSessionAsync()).Status);

            Assert.Equal(0, reader.CountStartingWith("read"));
            Assert.Equal(0, reader.CountStartingWith("write"));
            Assert.Equal(1, reader.PortLock.CurrentCount);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
        }

        [Fact]
        public async Task ATagThatIsGoneBetweenTheSearchAndTheIdentification_IsAFailure_ThePortIsGivenBack()
        {
            var reader = new UltralightTestReader(UltralightVariant.Ntag215) { SelectThrows = new InvalidOperationException("COM28") };
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.PortLock.CurrentCount);
        }

        [Fact]
        public async Task ThePageCallsOfATask_StillTakeAndGiveBackThePort_AfterTheEngineWasSplit()
        {
            // The refactoring that lets a session run a call under the lock it holds must not change the calls of a task.
            var reader = new UltralightTestReader(UltralightVariant.Ntag215);

            var read = await reader.ReadMifareUltralightPagesAsync(UltralightAccess.Open(UltralightExpectation.Ntag215), 4, 2);

            Assert.True(read.Succeeded);
            Assert.Equal(1, reader.PortLock.CurrentCount);

            reader.Connected = false;
            var failed = await reader.ReadMifareUltralightPagesAsync(UltralightAccess.Open(UltralightExpectation.Ntag215), 4, 2);

            Assert.Equal(ERROR.TransportError, failed.Error);
            Assert.Equal(1, reader.PortLock.CurrentCount);
        }
    }
}
