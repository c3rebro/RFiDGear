#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionHost;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>
    /// The frames an extension can cause on a Type 4 tag, and the limits that keep it from causing any other. Every refusal row
    /// asserts that <em>no frame was sent</em>: the allowlist is in the host, not in the reader.
    /// </summary>
    public class Type4TagSessionTests
    {
        private static (CardSessionImpl Session, ScriptedType4Link Link, IType4TagSession Tag) Open(ScriptedType4Link? link = null)
        {
            link ??= ScriptedType4Link.Always9000();
            var session = new CardSessionImpl(new TestCardLink("04AABBCCDDEE80", CardSessionKind.Iso14443Part4, type4: link), release: null);

            return (session, link, session.Type4!);
        }

        // Selects the application and a file, the usual start of a read.
        private static async Task Prepared(IType4TagSession tag, int fileId = 0xE104)
        {
            Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
            Assert.True((await tag.SelectFileAsync(fileId)).IsOk);
        }

        [Fact]
        public void TheFramesAreTheOnesTheNfcForumDescribes_Byte_For_Byte()
        {
            // The numbers are those that were used on a DESFire EV3 (the TWN4 and the OMNIKEY 5x21-CL accepted them).
            Assert.Equal("00A4040007D276000085010100", Hex.Text(Type4Frames.SelectNdefApplication(Type4MappingVersion.Version2)!));
            Assert.Equal("00A4040007D276000085010000", Hex.Text(Type4Frames.SelectNdefApplication(Type4MappingVersion.Version1)!));
            Assert.Equal("00A4000C02E103", Hex.Text(Type4Frames.SelectFile(0xE103)));
            Assert.Equal("00B000000F", Hex.Text(Type4Frames.ReadBinary(0, 15)));
            Assert.Equal("00B07FFFF0", Hex.Text(Type4Frames.ReadBinary(0x7FFF, 240)));
            Assert.Equal("00D6000C080102030405060708", Hex.Text(Type4Frames.UpdateBinary(12, Hex.Bytes("0102030405060708"))));
            Assert.Null(Type4Frames.SelectNdefApplication((Type4MappingVersion)99));
        }

        [Fact]
        public async Task TheSequenceOfAnNdefRead_SendsExactlyTheFramesOfTheSpecification_AndOnlyThose()
        {
            var (session, link, tag) = Open(new ScriptedType4Link(frame => Hex.Text(frame) switch
            {
                "00B000000F" => Hex.Bytes("000F20003A00340406E104080000009000"),
                "00B0000002" => Hex.Bytes("00129000"),
                _ => new byte[] { 0x90, 0x00 },
            }));
            using (session)
            {
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                Assert.True((await tag.SelectFileAsync(0xE103)).IsOk);
                var cc = await tag.ReadBinaryAsync(0, 15);
                Assert.True((await tag.SelectFileAsync(0xE104)).IsOk);
                var nlen = await tag.ReadBinaryAsync(0, 2);

                Assert.Equal("000F20003A00340406E10408000000", Hex.Text(cc.Data.Span));
                Assert.Equal("0012", Hex.Text(nlen.Data.Span));
                Assert.Equal(0x9000, cc.StatusWord);
            }

            Assert.Equal(new[] { "00A4040007D276000085010100", "00A4000C02E103", "00B000000F", "00A4000C02E104", "00B0000002" }, link.Sent);
        }

        [Fact]
        public async Task TheUpdateOfTheNdefFile_FollowsTheUpdateProcedure_AndTheCapabilityContainerIsNeverWritten()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                Assert.True((await tag.UpdateBinaryAsync(0, Hex.Bytes("0000"))).IsOk);
                Assert.True((await tag.UpdateBinaryAsync(2, Hex.Bytes("D1010E5402656E48656C6C6F"))).IsOk);
                Assert.True((await tag.UpdateBinaryAsync(0, Hex.Bytes("0010"))).IsOk);

                var sentBefore = link.Sent.Count;
                Assert.True((await tag.SelectFileAsync(0xE103)).IsOk);
                var refused = await tag.UpdateBinaryAsync(0, Hex.Bytes("000F"));

                Assert.Equal(CardIoStatus.NotAllowed, refused.Status);
                Assert.Equal(sentBefore + 1, link.Sent.Count); // the select of E103 only: the update never left the host
            }

            Assert.Contains("00D6000002" + "0000", link.Sent);
            Assert.Contains("00D600020CD1010E5402656E48656C6C6F", link.Sent);
            Assert.DoesNotContain(link.Sent, frame => frame.StartsWith("00D6", StringComparison.Ordinal) && frame.EndsWith("000F", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(0x0000)]
        [InlineData(0x3F00)]
        [InlineData(0x3FFF)]
        [InlineData(0xFFFF)]
        [InlineData(0xE102)]
        public async Task AReservedFileIdentifier_IsNotSelected_AndNothingIsSent(int fileId)
        {
            var (session, link, tag) = Open();
            using (session)
            {
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                link.Sent.Clear();

                Assert.Equal(CardIoStatus.NotAllowed, (await tag.SelectFileAsync(fileId)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(0x10000)]
        [InlineData(int.MaxValue)]
        public async Task AFileIdentifierThatIsNoTwoByteNumber_IsOutOfRange_AndNothingIsSent(int fileId)
        {
            var (session, link, tag) = Open();
            using (session)
            {
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                link.Sent.Clear();

                Assert.Equal(CardIoStatus.OutOfRange, (await tag.SelectFileAsync(fileId)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Fact]
        public async Task NothingIsSentOutOfOrder()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                // Before the application: no file, no read, no update.
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.SelectFileAsync(0xE104)).Status);
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.ReadBinaryAsync(0, 2)).Status);
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.UpdateBinaryAsync(0, new byte[] { 1 })).Status);

                // After the application, before a file.
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.ReadBinaryAsync(0, 2)).Status);
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.UpdateBinaryAsync(0, new byte[] { 1 })).Status);

                Assert.Equal(new[] { "00A4040007D276000085010100" }, link.Sent);
            }
        }

        [Fact]
        public async Task SelectingTheApplicationAgain_ForgetsTheFile()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                link.Sent.Clear();

                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.ReadBinaryAsync(0, 2)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Theory]
        [InlineData(-1, 2)]
        [InlineData(0x8000, 2)]
        [InlineData(0, 0)]
        [InlineData(0, 241)]
        [InlineData(0, -5)]
        [InlineData(int.MinValue, int.MaxValue)]
        public async Task AReadOutsideTheLimits_IsOutOfRange_AndNothingIsSent(int offset, int length)
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                link.Sent.Clear();

                Assert.Equal(CardIoStatus.OutOfRange, (await tag.ReadBinaryAsync(offset, length)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Theory]
        [InlineData(-1, 1)]
        [InlineData(0x8000, 1)]
        [InlineData(0, 0)]
        [InlineData(0, 241)]
        public async Task AnUpdateOutsideTheLimits_IsOutOfRange_AndNothingIsSent(int offset, int length)
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                link.Sent.Clear();

                Assert.Equal(CardIoStatus.OutOfRange, (await tag.UpdateBinaryAsync(offset, new byte[length])).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Fact]
        public async Task TheLargestChunkAndTheLargestOffset_AreSent()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                Assert.True((await tag.ReadBinaryAsync(0x7FFF, 240)).IsOk);
                Assert.True((await tag.UpdateBinaryAsync(0x7FFF, new byte[240])).IsOk);
                Assert.Equal(240, tag.MaxChunkLength);
            }

            Assert.Equal("00B07FFFF0", link.Sent[^2]);
            Assert.StartsWith("00D67FFFF0", link.Sent[^1], StringComparison.Ordinal);
        }

        [Fact]
        public async Task AnUnknownMappingVersion_IsNotAllowed_AndNothingIsSent()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                Assert.Equal(CardIoStatus.NotAllowed, (await tag.SelectNdefApplicationAsync((Type4MappingVersion)7)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Fact]
        public async Task ARefusalOfTheCard_IsReportedWithItsStatusWord_AndForgetsTheSelection()
        {
            var link = new ScriptedType4Link(frame => Hex.Text(frame).StartsWith("00A4000C", StringComparison.Ordinal) ? new byte[] { 0x6A, 0x82 } : new byte[] { 0x90, 0x00 });
            var (session, _, tag) = Open(link);
            using (session)
            {
                Assert.True((await tag.SelectNdefApplicationAsync()).IsOk);
                var refused = await tag.SelectFileAsync(0xE104);

                Assert.Equal(CardIoStatus.CardStatus, refused.Status);
                Assert.Equal(0x6A82, refused.StatusWord);
                Assert.False(refused.IsOk);

                link.Sent.Clear();
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.ReadBinaryAsync(0, 2)).Status);
                Assert.Empty(link.Sent);
            }
        }

        [Fact]
        public async Task AFailedApplicationSelect_LeavesNoFileToSelect()
        {
            var link = new ScriptedType4Link(_ => new byte[] { 0x6E, 0x00 });
            var (session, _, tag) = Open(link);
            using (session)
            {
                var refused = await tag.SelectNdefApplicationAsync();

                Assert.Equal(CardIoStatus.CardStatus, refused.Status);
                Assert.Equal(0x6E00, refused.StatusWord); // what the HID driver of the OMNIKEY 5422 answers to a second SELECT
                Assert.Equal(CardIoStatus.OutOfOrder, (await tag.SelectFileAsync(0xE103)).Status);
            }
        }

        [Fact]
        public async Task NoAnswer_AShortAnswer_AndAThrowingLink_AreTransportErrors_AndNothingIsRepeated()
        {
            foreach (var behaviour in new Func<byte[], byte[]?>[]
            {
                _ => null,
                _ => new byte[] { 0x90 },
                _ => throw new InvalidOperationException("reader said: 04 7D 03 B2 D7 38 84"),
            })
            {
                var link = new ScriptedType4Link(behaviour);
                var (session, _, tag) = Open(link);
                using (session)
                {
                    var result = await tag.SelectNdefApplicationAsync();

                    Assert.Equal(CardIoStatus.TransportError, result.Status);
                    Assert.Single(link.Sent); // one attempt: the frame is never repeated
                }
            }
        }

        [Fact]
        public async Task ALinkThatGivesUpWithACancellation_IsATransportError_NotACancelledCall()
        {
            // The link has no token of the caller: a cancellation that comes out of it (a time limit of its own) says that the
            // frame may have gone out and nothing is known, which is what a transport error says. A cancelled call would say that
            // nothing happened.
            var link = new ScriptedType4Link(frame => Hex.Text(frame).StartsWith("00D6", StringComparison.Ordinal)
                ? throw new TaskCanceledException("the link gave up")
                : new byte[] { 0x90, 0x00 });
            var (session, _, tag) = Open(link);
            using (session)
            {
                await Prepared(tag);

                var written = await tag.UpdateBinaryAsync(0, new byte[] { 1, 2 });

                Assert.Equal(CardIoStatus.TransportError, written.Status);
                Assert.Single(link.Sent, frame => frame.StartsWith("00D6", StringComparison.Ordinal)); // sent once, never repeated
            }
        }

        [Fact]
        public async Task TheLogOfAThrowingLink_HoldsTheTypeOfTheException_AndNothingThatTheCardOrTheReaderSaid()
        {
            using var logs = CapturedLogs.Install();
            var link = new ScriptedType4Link(_ => throw new InvalidOperationException("reader said: 04 7D 03 B2 D7 38 84"));
            var (session, _, tag) = Open(link);
            using (session)
            {
                await tag.SelectNdefApplicationAsync();
            }

            var written = logs.All().Select(CapturedLogs.EverythingWrittenFor).ToList();
            Assert.Contains(written, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
            Assert.DoesNotContain(written, line => line.Contains("04 7D 03 B2", StringComparison.Ordinal) || line.Contains("reader said", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TheDataOfAnUpdate_IsCopiedWhenTheCallIsMade_NotWhenItRuns()
        {
            var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var link = ScriptedType4Link.Always9000();
            var (session, _, tag) = Open(link);
            using (session)
            {
                await Prepared(tag);
                link.Hold = hold.Task;
                var data = new byte[] { 1, 2, 3 };

                var first = tag.ReadBinaryAsync(0, 2);          // on the wire, held
                await link.FrameOnTheWire.Task;
                var update = tag.UpdateBinaryAsync(0, data);    // waits for its turn
                data[0] = 99;                                   // the caller reuses its buffer
                hold.SetResult(true);
                await first;
                await update;
            }

            Assert.Equal("00D600000301" + "0203", link.Sent[^1]);
        }

        [Fact]
        public async Task TwoCallsAtOnce_NeverOverlapOnTheCard()
        {
            var link = ScriptedType4Link.Always9000();
            var (session, _, tag) = Open(link);
            using (session)
            {
                await Prepared(tag);
                link.Hold = Task.Delay(30);

                await Task.WhenAll(Enumerable.Range(0, 6).Select(i => tag.ReadBinaryAsync(i, 2)));
            }

            Assert.Equal(1, link.MaxConcurrent);
        }

        [Fact]
        public async Task ACancelledCall_SendsNothing()
        {
            var (session, link, tag) = Open();
            using (session)
            {
                await Prepared(tag);
                link.Sent.Clear();
                using var cts = new CancellationTokenSource();
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tag.ReadBinaryAsync(0, 2, cts.Token));
                Assert.Empty(link.Sent);
            }
        }

        [Fact]
        public async Task AfterTheSessionIsDisposed_EveryCallAnswersClosed_AndNothingIsSent()
        {
            var (session, link, tag) = Open();
            await Prepared(tag);
            session.Dispose();
            link.Sent.Clear();

            Assert.Equal(CardIoStatus.SessionClosed, (await tag.SelectNdefApplicationAsync()).Status);
            Assert.Equal(CardIoStatus.SessionClosed, (await tag.SelectFileAsync(0xE104)).Status);
            Assert.Equal(CardIoStatus.SessionClosed, (await tag.ReadBinaryAsync(0, 2)).Status);
            Assert.Equal(CardIoStatus.SessionClosed, (await tag.UpdateBinaryAsync(0, new byte[] { 1 })).Status);
            Assert.Empty(link.Sent);
        }

        [Fact]
        public async Task DisposingTheSession_WaitsForAFrameThatIsOnTheWire()
        {
            var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var link = ScriptedType4Link.Always9000();
            link.Hold = hold.Task;
            var (session, _, tag) = Open(link);

            var call = tag.SelectNdefApplicationAsync();
            await link.FrameOnTheWire.Task;
            var disposing = Task.Run(session.Dispose);

            await Task.Delay(100);
            Assert.False(disposing.IsCompleted); // the reader is not given back while a command is being exchanged

            hold.SetResult(true);
            await disposing;
            Assert.True((await call).IsOk);
        }
    }
}
