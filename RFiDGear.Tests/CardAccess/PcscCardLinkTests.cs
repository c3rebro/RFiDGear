#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Tests.Sam;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>What the ATR of a PC/SC reader says about the card, with the ATRs that were seen on the bench.</summary>
    public class PcscCardAtrTests
    {
        [Theory]
        [InlineData("3B8180018080", "Iso14443Part4")]                                  // a DESFire EV3 on the OMNIKEY 5422CL, the 5x21-CL and the SCL3711
        [InlineData("3B8D80018073C021C057597562694B6579F9", "Iso14443Part4")]          // an ISO 14443-4 card with 13 historical bytes
        [InlineData("3B8F8001804F0CA0000003060300 3D00000000 56", "StorageTag")]       // an NTAG215 on the OMNIKEY (card name 003D)
        [InlineData("3B8F8001804F0CA0000003060300 0300000000 68", "StorageTag")]       // an NTAG215 or an Ultralight on the SCL3711 (card name 0003)
        [InlineData("3B8F8001804F0CA0000003060300 0100000000 6A", "StorageTag")]       // a MIFARE Classic 1K: part 3 too
        [InlineData("3B8F8001804F0CA0000003060B00 1100000000 7A", "Unknown")]          // FeliCa: another standard
        [InlineData("3B8F8001804F0CA0000003060500 0000000000 6E", "Unknown")]          // ISO 14443-B part 3
        [InlineData("3BDF18FF81F1FE43003F07834D49464152452053414D20415633 3011", "Unknown")] // the SAM AV3 in the contact slot
        [InlineData("3F8180018080", "Unknown")]                                        // the inverse convention is no contactless ATR
        [InlineData("3B8280018080", "Unknown")]                                        // says 2 historical bytes, has 1
        [InlineData("3B8180028080", "Unknown")]                                        // TD2 says T=2
        [InlineData("3B8190018080", "Unknown")]                                        // TD1 says another protocol
        [InlineData("3B81800180", "Unknown")]                                          // cut off
        [InlineData("3B8F8001804F0CA000000306", "Unknown")]                            // the identifier at the very end, no standard byte
        [InlineData("", "Unknown")]
        public void TheAtrSaysWhatKindOfCardItIs(string atrHex, string expected)
        {
            Assert.Equal(expected, PcscCardAtr.KindOf(Convert.FromHexString(atrHex.Replace(" ", string.Empty))).ToString());
        }

        [Fact]
        public void NoAtr_IsNoKnownCard()
        {
            Assert.Equal(PcscCardKind.Unknown, PcscCardAtr.KindOf(null));
        }

        [Theory]
        [InlineData("3B8F8001804F0CA0000003060300 0100000000 6A", true)]    // Classic 1K
        [InlineData("3B8F8001804F0CA0000003060300 0200000000 69", true)]    // Classic 4K
        [InlineData("3B8F8001804F0CA0000003060300 2600000000 4B", true)]    // Classic Mini
        [InlineData("3B8F8001804F0CA0000003060300 3600000000 5B", true)]    // Plus, security level 1, 2K
        [InlineData("3B8F8001804F0CA0000003060300 3700000000 5A", true)]    // Plus, security level 1, 4K
        [InlineData("3B8F8001804F0CA0000003060300 3D00000000 56", false)]   // Ultralight EV1 / NTAG on the OMNIKEY
        [InlineData("3B8F8001804F0CA0000003060300 0300000000 68", false)]   // Ultralight / NTAG on the SCL3711
        [InlineData("3B8F8001804F0CA0000003060300 3A00000000 5B", false)]   // Ultralight C
        [InlineData("3B8F8001804F0CA0000003060B00 0100000000 6A", false)]   // the name 0001 of another standard (FeliCa) is no Classic
        [InlineData("3B8180018080", false)]                                  // an ISO-DEP card has no name
        [InlineData("3B8F8001804F0CA0000003060300", false)]                  // cut off in the name
        [InlineData("", false)]
        public void AClassicFamilyCard_IsRecognizedByTheNameInItsAtr(string atrHex, bool expected)
        {
            Assert.Equal(expected, PcscCardAtr.IsMifareClassicFamily(Convert.FromHexString(atrHex.Replace(" ", string.Empty))));
        }

        [Fact]
        public void NoAtr_IsNoClassicCard()
        {
            Assert.False(PcscCardAtr.IsMifareClassicFamily(null));
        }
    }

    /// <summary>
    /// A session of an extension on a PC/SC reader, through the real host, the real provider layer and a PC/SC reader that is a
    /// script: what is sent to the card, who holds the session gate, what the reader is left in, and what the ATR decides.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is PcscType2Tests.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class PcscCardLinkTests
    {
        private const string Uid = "047D03B2D73884";
        private const string Ev3Atr = "3B8180018080";
        private const string NtagAtr = "3B8F8001804F0CA00000030603003D0000000056";

        private sealed class PcscLinkReader : LibLogicalAccessProvider
        {
            public PcscLinkReader(string atrHex = Ev3Atr, Func<byte[], byte[]?>? card = null)
            {
                Atr = Convert.FromHexString(atrHex.Replace(" ", string.Empty));
                Card = new ScriptedSamTransport(card ?? (_ => new byte[] { 0x90, 0x00 }));
            }

            public byte[] Atr { get; set; }

            public ScriptedSamTransport Card { get; }

            public CardSessionOpenStatus Status { get; set; } = CardSessionOpenStatus.Opened;

            public string UidOfCard { get; set; } = Uid;

            public string ChipType { get; set; } = "DESFireEV3";

            public Exception? ConnectThrows { get; set; }

            public int Connects { get; private set; }

            public int Disconnects { get; private set; }

            public SemaphoreSlim Gate => ClassicGate;

            internal override Task<PcscLinkSighting> ConnectForCardLinkAsync()
            {
                Connects++;

                if (ConnectThrows != null)
                {
                    throw ConnectThrows;
                }

                if (Status != CardSessionOpenStatus.Opened)
                {
                    return Task.FromResult(new PcscLinkSighting(Status, null, string.Empty, string.Empty, null));
                }

                // As the real connect: an ISO-DEP card and a tag of part 3 are connected (the tag without a type of its own and without
                // a name); anything else, and a card that works like a Classic, is not, and is judged by its ATR.
                var kind = PcscCardAtr.KindOf(Atr);

                if (kind == PcscCardKind.Unknown || PcscCardAtr.IsMifareClassicFamily(Atr))
                {
                    return Task.FromResult(new PcscLinkSighting(Status, Atr, string.Empty, string.Empty, null));
                }

                return Task.FromResult(new PcscLinkSighting(Status, Atr, UidOfCard, kind == PcscCardKind.Iso14443Part4 ? ChipType : string.Empty, Card));
            }

            internal override void DisconnectAfterCardLink() => Disconnects++;
        }

        private static (CardAccessHostImpl Host, ExtensionOperationCoordinator Coordinator, ReaderAccessGate Gate) HostFor(ReaderDevice reader)
        {
            var coordinator = new ExtensionOperationCoordinator();
            var gate = new ReaderAccessGate();

            return (new CardAccessHostImpl(coordinator, gate, new ReaderDeviceCardLinkProvider(() => reader)), coordinator, gate);
        }

        private static byte[] NdefCard(byte[] frame) => Convert.ToHexString(frame) switch
        {
            "00B000000F" => Convert.FromHexString("000F20003A00340406E10408000000" + "9000"),
            "00B0000002" => Convert.FromHexString("0012" + "9000"),
            _ => new byte[] { 0x90, 0x00 },
        };

        [Fact]
        public async Task AnIso14443Part4Card_IsCarriedThroughTheDataTransport_WithEveryStatusWordKept()
        {
            var reader = new PcscLinkReader(card: NdefCard);
            var (host, _, _) = HostFor(reader);

            using var session = (await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = Uid })).Session!;

            Assert.Equal(CardSessionKind.Iso14443Part4, session.Kind);
            Assert.Equal(Uid, session.Uid);
            Assert.Equal("DESFireEV3", session.ChipTypeName);
            Assert.Null(session.Type2);

            var tag = session.Type4!;
            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
            Assert.True((await tag.SelectFileAsync(0xE103)).IsOk);
            var cc = await tag.ReadBinaryAsync(0, 15);
            Assert.True((await tag.SelectFileAsync(0xE104)).IsOk);
            var nlen = await tag.ReadBinaryAsync(0, 2);

            Assert.Equal("000F20003A00340406E10408000000", Hex.Text(cc.Data.Span));
            Assert.Equal("0012", Hex.Text(nlen.Data.Span));
            // The spacer (00B0000001) stands between the first two SELECTs, as the OMNIKEY 5422CL needs it; the SELECT of E104 follows
            // a READ BINARY and needs none.
            Assert.Equal(
                new[] { "00A4040007D276000085010100", "00B0000001", "00A4000C02E103", "00B000000F", "00A4000C02E104", "00B0000002" },
                reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
            Assert.Equal(1, reader.Connects);
        }

        [Fact]
        public async Task TheSessionGateIsHeldForTheSession_AndTheCardIsLetGoOnceWhenItEnds()
        {
            var reader = new PcscLinkReader();
            var (host, coordinator, gate) = HostFor(reader);

            var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(0, reader.Gate.CurrentCount);
            Assert.Equal(0, reader.Disconnects);

            session.Dispose();
            session.Dispose();

            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.Equal(1, reader.Disconnects);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
        }

        [Fact]
        public async Task TheLinkOfTheReader_GivesBackTheGateOnce_AndLetsGoOfTheCardOnce()
        {
            var reader = new PcscLinkReader();

            var opened = await reader.OpenCardLinkAsync(CancellationToken.None);
            Assert.Equal(CardSessionOpenStatus.Opened, opened.Status);
            Assert.Equal(0, reader.Gate.CurrentCount);

            opened.Link!.Dispose();
            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.Equal(1, reader.Disconnects);

            // Somebody else took the gate meanwhile: a second dispose must neither give it away nor touch the card again.
            Assert.True(reader.Gate.Wait(0));
            opened.Link.Dispose();
            Assert.Equal(0, reader.Gate.CurrentCount);
            Assert.Equal(1, reader.Disconnects);
            reader.Gate.Release();
        }

        [Fact]
        public async Task AReaderThatIsInUse_AnswersBusy_AndIsNotWaitedFor()
        {
            var reader = new PcscLinkReader();
            var (host, _, _) = HostFor(reader);
            await reader.Gate.WaitAsync(); // a read of the application has the session

            Assert.Equal(CardSessionOpenStatus.Busy, (await host.OpenSessionAsync()).Status);

            Assert.Equal(0, reader.Connects);
            Assert.Equal(0, reader.Gate.CurrentCount); // still the read's
            reader.Gate.Release();
        }

        [Theory]
        [InlineData(CardSessionOpenStatus.NoReader)]
        [InlineData(CardSessionOpenStatus.NoCard)]
        [InlineData(CardSessionOpenStatus.Failed)]
        public async Task WhatTheConnectionSays_IsPassedOn_AndTheGateIsGivenBack_WithNothingToLetGoOf(CardSessionOpenStatus status)
        {
            var reader = new PcscLinkReader { Status = status };
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(status, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.Equal(0, reader.Disconnects); // no card was connected
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
        }

        [Theory]
        [InlineData("3B8F8001804F0CA0000003060300 0100000000 6A")]   // a MIFARE Classic 1K
        [InlineData("3B8F8001804F0CA0000003060300 0200000000 69")]   // a MIFARE Classic 4K
        public async Task AClassicCard_IsNotSupported_AndNothingIsSentToIt(string atr)
        {
            // A refused access halts a Classic card, so a session never probes one: the ATR is enough.
            var reader = new PcscLinkReader(atr);
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.CardNotSupported, (await host.OpenSessionAsync()).Status);

            Assert.Empty(reader.Card.Sent);
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task ACardThatIsNeitherForm_IsNotSupported_AndNothingIsSentToIt()
        {
            // The SAM AV3 of a reader pair sits in the contact slot; it is no NFC tag.
            var reader = new PcscLinkReader("3BDF18FF81F1FE43003F07834D494641524520 53414D204156333011");
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.CardNotSupported, (await host.OpenSessionAsync()).Status);

            Assert.Empty(reader.Card.Sent);
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task ACardWithoutAUid_IsAFailure_BecauseTheHostBindsASessionToAUid_AndTheCardIsLetGo()
        {
            var reader = new PcscLinkReader { UidOfCard = string.Empty };
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Empty(reader.Card.Sent);
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task AnotherUid_IsNotGivenASession_AndTheCardIsLetGo()
        {
            var reader = new PcscLinkReader();
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.UidMismatch, (await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04AABBCCDDEEFF" })).Status);

            Assert.Empty(reader.Card.Sent);
            Assert.Equal(1, reader.Disconnects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task AFaultOfTheLibrary_IsAFailure_TheGateIsGivenBack_AndTheLogHoldsOnlyTheType()
        {
            using var logs = CapturedLogs.Install();
            var reader = new PcscLinkReader { ConnectThrows = new InvalidOperationException("HID Global OMNIKEY 5422CL Smartcard Reader 0: 04 7D 03 B2") };
            var (host, coordinator, gate) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.Failed, (await host.OpenSessionAsync()).Status);

            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.True(coordinator.IsIdle);
            Assert.False(gate.IsHeld);
            var written = logs.All().Select(CapturedLogs.EverythingWrittenFor).ToList();
            Assert.Contains(written, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
            Assert.DoesNotContain(written, line => line.Contains("OMNIKEY", StringComparison.Ordinal) || line.Contains("04 7D 03 B2", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TheReaderLayerAnswersAFaultOfTheLibraryItself_WithoutLeaningOnTheHost()
        {
            // The host catches a provider that throws as well; the reader layer must not depend on that, and must give the gate back.
            var reader = new PcscLinkReader { ConnectThrows = new InvalidOperationException("native fault") };

            var result = await reader.OpenCardLinkAsync(CancellationToken.None);

            Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
            Assert.Null(result.Link);
            Assert.Equal(1, reader.Gate.CurrentCount);
            Assert.Equal(0, reader.Disconnects);
        }

        [Fact]
        public async Task ACancelledRequest_NeverConnects()
        {
            var reader = new PcscLinkReader();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.OpenCardLinkAsync(cts.Token));

            Assert.Equal(0, reader.Connects);
            Assert.Equal(1, reader.Gate.CurrentCount);
        }

        [Fact]
        public async Task TheSecondSelectOfTheHidDriverOfTheOmnikey_IsACardStatus_NotATransportError()
        {
            // The HID driver 2.3.4.121 of the OMNIKEY 5422 answers 6E00 to a SELECT that follows a SELECT; the Microsoft driver does not.
            // The session passes the status word on and the extension can say which driver to use.
            var selects = 0;
            var reader = new PcscLinkReader(card: frame => Convert.ToHexString(frame).StartsWith("00A4", StringComparison.Ordinal) && ++selects > 1
                ? new byte[] { 0x6E, 0x00 }
                : new byte[] { 0x90, 0x00 });
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);
            var refused = await session.Type4.SelectFileAsync(0xE103);

            Assert.Equal(CardIoStatus.CardStatus, refused.Status);
            Assert.Equal(0x6E00, refused.StatusWord);
        }

        [Fact]
        public async Task AFrameThatIsNoReadAndFollowsAFrameThatIsNoRead_IsPrecededByAOneByteReadThatTheExtensionNeverSees()
        {
            // The OMNIKEY 5422CL answers 6E00 to a SELECT right after a SELECT and then nothing; a command in between cures it.
            // The spacer (00B0000001) is refused by the card when no file is selected, and that is no matter.
            var reader = new PcscLinkReader(card: frame => Convert.ToHexString(frame) == "00B0000001"
                ? new byte[] { 0x69, 0x85 }
                : new byte[] { 0x90, 0x00 });
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            var application = await session.Type4!.SelectNdefApplicationAsync();
            var file = await session.Type4.SelectFileAsync(0xE103);
            var again = await session.Type4.SelectFileAsync(0xE104);

            // What the extension sees is the answer to its own frames, never the one of the spacer.
            Assert.True(application.IsOk);
            Assert.True(file.IsOk);
            Assert.True(again.IsOk);
            Assert.Equal(
                new[] { "00A4040007D276000085010100", "00B0000001", "00A4000C02E103", "00B0000001", "00A4000C02E104" },
                reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task TheFirstSelect_AndASelectAfterAReadOrAnUpdate_GetNoSpacer()
        {
            var reader = new PcscLinkReader();
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            var tag = session.Type4!;

            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);      // the first frame after the connect: no spacer
            Assert.True((await tag.SelectFileAsync(0xE104)).IsOk);            // after a SELECT: spacer
            Assert.True((await tag.ReadBinaryAsync(0, 2)).IsOk);              // a read never needs one
            Assert.True((await tag.UpdateBinaryAsync(0, new byte[] { 0, 0 })).IsOk);   // after a READ: none
            Assert.True((await tag.SelectFileAsync(0xE105)).IsOk);            // after an UPDATE: spacer
            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);       // after a SELECT: spacer

            Assert.Equal(
                new[]
                {
                    "00A4040007D276000085010100",
                    "00B0000001", "00A4000C02E104",
                    "00B0000002",
                    "00D60000020000",
                    "00B0000001", "00A4000C02E105",
                    "00B0000001", "00A4040007D276000085010100",
                },
                reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task AfterNativeFramesOfTheProvider_TheFirstFrameGetsTheSpacerToo()
        {
            // A task of the application read or changed the card with native DESFire frames just before: the OMNIKEY answers 6E00 to the
            // first SELECT of the session then (measured: 11 of 12), and answers it when a READ BINARY goes before.
            var reader = new PcscLinkReader();
            reader.NoteNativeCardTraffic();
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);
            Assert.True((await session.Type4.SelectFileAsync(0xE103)).IsOk);

            Assert.Equal(
                new[] { "00B0000001", "00A4040007D276000085010100", "00B0000001", "00A4000C02E103" },
                reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task TheNoteOfNativeFrames_IsClearedWhenASessionEnds_BecauseTheCardWasLastSpokenToInIsoFrames()
        {
            // The spacer in front of the first SELECT of a card that was last spoken to in ISO frames makes that SELECT answer 6E00 (20 of 20).
            var reader = new PcscLinkReader();
            reader.NoteNativeCardTraffic();
            var (host, _, _) = HostFor(reader);

            using (var first = (await host.OpenSessionAsync()).Session!)
            {
                Assert.True((await first.Type4!.SelectNdefApplicationAsync()).IsOk);
            }

            reader.Card.Sent.Clear();
            using var second = (await host.OpenSessionAsync()).Session!;
            Assert.True((await second.Type4!.SelectNdefApplicationAsync()).IsOk);

            Assert.Equal(new[] { "00A4040007D276000085010100" }, reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task ASessionThatIsRefusedOrUnusedBeforeItsFirstFrame_DoesNotClearTheNoteOfNativeFrames()
        {
            var reader = new PcscLinkReader();
            reader.NoteNativeCardTraffic();
            var (host, _, _) = HostFor(reader);

            // Another UID than the one expected: the host closes the link before a frame of the extension was sent.
            Assert.Equal(CardSessionOpenStatus.UidMismatch, (await host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04AABBCCDDEEFF" })).Status);

            // A session that is opened and closed without a call.
            (await host.OpenSessionAsync()).Session!.Dispose();
            Assert.Empty(reader.Card.Sent);

            using var session = (await host.OpenSessionAsync()).Session!;
            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);

            // The card was last spoken to in native frames all the time: the spacer is still the first frame.
            Assert.Equal(new[] { "00B0000001", "00A4040007D276000085010100" }, reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task ASessionThatCouldNotBeOpened_DoesNotClearTheNoteOfNativeFrames()
        {
            var reader = new PcscLinkReader { Status = CardSessionOpenStatus.NoCard };
            reader.NoteNativeCardTraffic();
            var (host, _, _) = HostFor(reader);

            Assert.Equal(CardSessionOpenStatus.NoCard, (await host.OpenSessionAsync()).Status);

            reader.Status = CardSessionOpenStatus.Opened;
            using var session = (await host.OpenSessionAsync()).Session!;
            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);

            Assert.Equal(new[] { "00B0000001", "00A4040007D276000085010100" }, reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task TheUpdatesOfTheUpdateProcedure_AreEachPrecededByARead_BecauseTheReaderAnswers6E00ToAnUpdateAfterAnUpdate()
        {
            var reader = new PcscLinkReader();
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            var tag = session.Type4!;

            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
            Assert.True((await tag.SelectFileAsync(0xE104)).IsOk);
            Assert.True((await tag.UpdateBinaryAsync(0, new byte[] { 0x00, 0x00 })).IsOk);       // the length 0
            Assert.True((await tag.UpdateBinaryAsync(2, new byte[] { 1, 2, 3 })).IsOk);          // the data
            Assert.True((await tag.UpdateBinaryAsync(0, new byte[] { 0x00, 0x03 })).IsOk);       // the new length
            Assert.True((await tag.ReadBinaryAsync(0, 5)).IsOk);

            Assert.Equal(
                new[]
                {
                    "00A4040007D276000085010100",
                    "00B0000001", "00A4000C02E104",
                    "00B0000001", "00D60000020000",
                    "00B0000001", "00D6000203010203",
                    "00B0000001", "00D60000020003",
                    "00B0000005",
                },
                reader.Card.Sent.Select(frame => Convert.ToHexString(frame)));
        }

        [Fact]
        public async Task ASpacerThatThrows_EndsTheCallAsATransportError_AndTheSelectIsNotSent()
        {
            var calls = 0;
            var reader = new PcscLinkReader(card: frame => Convert.ToHexString(frame) == "00B0000001" && ++calls > 0
                ? throw new TimeoutException("SCARD_W_REMOVED_CARD")
                : new byte[] { 0x90, 0x00 });
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;
            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);

            var refused = await session.Type4.SelectFileAsync(0xE103);

            Assert.Equal(CardIoStatus.TransportError, refused.Status);
            Assert.Equal(1, calls);                                                  // the spacer was tried once, never repeated
            Assert.DoesNotContain(reader.Card.Sent, frame => Convert.ToHexString(frame) == "00A4000C02E103"); // and the SELECT never went out
        }

        [Fact]
        public async Task AFaultOfTheTransport_IsATransportError_AndTheFrameIsNotRepeated()
        {
            var reader = new PcscLinkReader(card: _ => throw new TimeoutException("SCARD_W_REMOVED_CARD"));
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type4!.SelectNdefApplicationAsync()).Status);
            Assert.Single(reader.Card.Sent);
        }

        [Fact]
        public async Task ACallThatTheNativeLibraryBlocks_DoesNotBlockTheCaller()
        {
            // The native call blocks up to its time limit: it must not block a window that awaits the session. A transport that is held
            // would hold the caller too if the call ran on its thread.
            using var held = new ManualResetEventSlim();
            var reader = new PcscLinkReader(card: _ =>
            {
                held.Wait(TimeSpan.FromSeconds(10));

                return new byte[] { 0x90, 0x00 };
            });
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            var pending = session.Type4!.SelectNdefApplicationAsync();

            Assert.False(pending.IsCompleted); // it returned while the transport is held
            held.Set();
            Assert.True((await pending.WaitAsync(TimeSpan.FromSeconds(10))).IsOk);
        }
        [Fact]
        public async Task ThePcscLinkFrameGoesOutUnchanged_AndAnEmptyAnswerIsATransportError()
        {
            var reader = new PcscLinkReader(card: _ => Array.Empty<byte>());
            var (host, _, _) = HostFor(reader);
            using var session = (await host.OpenSessionAsync()).Session!;

            Assert.Equal(CardIoStatus.TransportError, (await session.Type4!.SelectNdefApplicationAsync()).Status);
            Assert.Equal("00A4040007D276000085010100", Convert.ToHexString(reader.Card.Sent[0]));
        }
    }
}
