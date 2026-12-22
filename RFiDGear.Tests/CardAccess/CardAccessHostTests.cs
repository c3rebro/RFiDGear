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
    /// Opening a session: the reader gate, the card-operation slot, the end of the trial, the UID the caller expects, and giving
    /// everything back exactly once.
    /// </summary>
    public class CardAccessHostTests
    {
        private const string Uid = "047D03B2D73884";

        private sealed class Rig
        {
            public Rig(Func<TestCardLink>? makeLink = null, Func<bool?>? isReaderBusy = null, Action<bool?>? setReaderBusy = null)
            {
                Coordinator = new ExtensionOperationCoordinator();
                Gate = new ReaderAccessGate();
                MakeLink = makeLink ?? (() => new TestCardLink(Uid, CardSessionKind.Iso14443Part4, type4: ScriptedType4Link.Always9000()));
                Provider = new ScriptedCardLinkProvider(_ =>
                {
                    var link = MakeLink();
                    Links.Add(link);

                    return Task.FromResult(new CardLinkOpenResult(CardSessionOpenStatus.Opened, link));
                });
                Host = new CardAccessHostImpl(Coordinator, Gate, Provider, isReaderBusy, setReaderBusy);
            }

            public ExtensionOperationCoordinator Coordinator { get; }

            public ReaderAccessGate Gate { get; }

            public ScriptedCardLinkProvider Provider { get; private set; }

            public CardAccessHostImpl Host { get; }

            public Func<TestCardLink> MakeLink { get; set; }

            public System.Collections.Generic.List<TestCardLink> Links { get; } = new System.Collections.Generic.List<TestCardLink>();

            public void AssertEverythingIsFree()
            {
                Assert.True(Coordinator.IsIdle);
                Assert.False(Gate.IsHeld);
            }
        }

        [Fact]
        public async Task ASessionIsOpenedOnTheCardOfTheReader_AndHoldsTheReaderUntilItIsDisposed()
        {
            var rig = new Rig();

            var result = await rig.Host.OpenSessionAsync();

            Assert.True(result.IsOpened);
            Assert.Equal(CardSessionOpenStatus.Opened, result.Status);
            var session = result.Session!;
            Assert.Equal(Uid, session.Uid);
            Assert.Equal("TestChip", session.ChipTypeName);
            Assert.Equal(CardSessionKind.Iso14443Part4, session.Kind);
            Assert.NotNull(session.Type4);
            Assert.Null(session.Type2);
            Assert.True(rig.Gate.IsHeld);
            Assert.True(rig.Coordinator.IsCardOperationInProgress);

            session.Dispose();

            rig.AssertEverythingIsFree();
            Assert.Equal(1, rig.Links[0].Disposed);
        }

        [Fact]
        public async Task ASessionOnAType2Tag_HasTheType2Operations()
        {
            var rig = new Rig(() => new TestCardLink(Uid, CardSessionKind.Type2, type2: new SimulatedType2Link(null, 135)));

            using var session = (await rig.Host.OpenSessionAsync()).Session!;

            Assert.Equal(CardSessionKind.Type2, session.Kind);
            Assert.NotNull(session.Type2);
            Assert.Null(session.Type4);
            Assert.False(session.Type2!.Chip.IsIdentified);
        }

        [Fact]
        public async Task WhileASessionIsOpen_NothingElseCanUseTheCard_AndAnotherSessionIsBusy()
        {
            var rig = new Rig();
            using var session = (await rig.Host.OpenSessionAsync()).Session!;

            Assert.False(rig.Coordinator.TryBeginExecution());
            Assert.False(rig.Coordinator.TryBeginScan());
            Assert.False(rig.Coordinator.TryBeginLoad());
            Assert.False(rig.Coordinator.TryBeginProjectOperation());
            Assert.False(rig.Gate.TryEnter());

            var second = await rig.Host.OpenSessionAsync();
            Assert.Equal(CardSessionOpenStatus.Busy, second.Status);
            Assert.Null(second.Session);
            Assert.Equal(1, rig.Provider.Calls); // the second request never reached the reader
        }

        [Theory]
        [InlineData("execution")]
        [InlineData("scan")]
        [InlineData("load")]
        [InlineData("edit")]
        public async Task WhileTheHostDoesSomethingElse_ASessionIsBusy_AndTheReaderIsNotAsked(string activity)
        {
            var rig = new Rig();
            Assert.True(activity switch
            {
                "execution" => rig.Coordinator.TryBeginExecution(),
                "scan" => rig.Coordinator.TryBeginScan(),
                "load" => rig.Coordinator.TryBeginLoad(),
                _ => rig.Coordinator.TryBeginProjectOperation(),
            });

            var result = await rig.Host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Busy, result.Status);
            Assert.Equal(0, rig.Provider.Calls);
            Assert.False(rig.Gate.IsHeld); // the gate that was taken first was given back
        }

        [Fact]
        public async Task WhileTheReaderGateIsHeld_ASessionIsBusy_AndTheCoordinatorIsUntouched()
        {
            var rig = new Rig();
            Assert.True(rig.Gate.TryEnter()); // the main window reads

            var result = await rig.Host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Busy, result.Status);
            Assert.True(rig.Coordinator.IsIdle);
            Assert.Equal(0, rig.Provider.Calls);
        }

        [Fact]
        public async Task WhileTheWindowSaysTheReaderIsInUse_ASessionIsBusy_AndTheFlagOfTheWindowIsLeftAlone()
        {
            // The quick check works on the reader with neither the gate nor the coordinator and says so only with this flag.
            var calls = new System.Collections.Generic.List<bool?>();
            var rig = new Rig(isReaderBusy: () => true, setReaderBusy: calls.Add);

            var result = await rig.Host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Busy, result.Status);
            Assert.Equal(0, rig.Provider.Calls);
            Assert.Empty(calls); // the flag is the window's: a refused session must not tell it that the reader is free
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task ASessionSaysThatTheReaderIsInUse_AndThatItIsFreeAgainWhenItEnds()
        {
            var calls = new System.Collections.Generic.List<bool?>();
            var rig = new Rig(isReaderBusy: () => false, setReaderBusy: calls.Add);

            var session = (await rig.Host.OpenSessionAsync()).Session!;
            Assert.Equal(new bool?[] { true }, calls);

            session.Dispose();
            session.Dispose();

            Assert.Equal(new bool?[] { true, false }, calls);
            rig.AssertEverythingIsFree();
        }

        [Theory]
        [InlineData(CardSessionOpenStatus.NoCard)]
        [InlineData(CardSessionOpenStatus.Failed)]
        public async Task ASessionThatIsNotOpened_ClearsTheFlagItSet(CardSessionOpenStatus status)
        {
            var calls = new System.Collections.Generic.List<bool?>();
            var rig = new Rig();
            var host = new CardAccessHostImpl(rig.Coordinator, rig.Gate, new ScriptedCardLinkProvider(_ => Task.FromResult(new CardLinkOpenResult(status))), () => false, calls.Add);

            Assert.Equal(status, (await host.OpenSessionAsync()).Status);

            Assert.Equal(new bool?[] { true, false }, calls);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task AFlagCallbackThatThrowsOnTheWayOut_NeitherStrandsTheReader_NorMakesDisposeThrow()
        {
            var rig = new Rig(setReaderBusy: busy => { if (busy == false) { throw new InvalidOperationException("window is closing"); } });
            var session = (await rig.Host.OpenSessionAsync()).Session!;

            var thrown = Record.Exception(session.Dispose);

            Assert.Null(thrown);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task AFlagCallbackThatThrowsOnTheWayIn_GivesBackTheReader_AndTheExceptionIsTheCallers()
        {
            var rig = new Rig(setReaderBusy: busy => throw new InvalidOperationException("window is closing"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Host.OpenSessionAsync());

            Assert.Equal(0, rig.Provider.Calls);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public void TheCoordinator_CountsARunAndACardOperationAsWorkThatMustNotBeInterrupted_AndNothingElse()
        {
            var coordinator = new ExtensionOperationCoordinator();
            Assert.False(coordinator.IsCardWorkInProgress);

            Assert.True(coordinator.TryBeginExecution());
            Assert.True(coordinator.IsCardWorkInProgress);
            coordinator.EndExecution();

            Assert.True(coordinator.TryBeginCardOperation());
            Assert.True(coordinator.IsCardWorkInProgress);
            coordinator.EndCardOperation();

            (Func<bool> Begin, Action End)[] others =
            {
                (coordinator.TryBeginLoad, coordinator.EndLoad),
                (coordinator.TryBeginProjectOperation, coordinator.EndProjectOperation),
                (coordinator.TryBeginScan, coordinator.EndScan),
            };

            foreach (var (begin, end) in others)
            {
                Assert.True(begin());
                Assert.False(coordinator.IsCardWorkInProgress);
                end();
            }

            Assert.False(coordinator.IsCardWorkInProgress);
        }

        [Fact]
        public async Task WhenTheTrialHasEnded_NoSessionIsGiven_AndEverythingIsGivenBack()
        {
            var rig = new Rig();
            rig.Coordinator.ExecutionBlocked = true;

            var result = await rig.Host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Blocked, result.Status);
            Assert.Equal(0, rig.Provider.Calls);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task ASessionThatIsOpenWhenTheTrialEnds_IsNotCutOff_ButTheNextOneIsRefused()
        {
            var rig = new Rig();
            var session = (await rig.Host.OpenSessionAsync()).Session!;

            rig.Coordinator.ExecutionBlocked = true;

            Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);
            session.Dispose();
            Assert.Equal(CardSessionOpenStatus.Blocked, (await rig.Host.OpenSessionAsync()).Status);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public void TheCardOperationSlot_RefusesWhenBlocked_AndLeaksNothing()
        {
            var coordinator = new ExtensionOperationCoordinator { ExecutionBlocked = true };
            Assert.False(coordinator.TryBeginCardOperation());
            Assert.True(coordinator.IsIdle); // the slot was given back

            coordinator.ExecutionBlocked = false;
            Assert.True(coordinator.TryBeginCardOperation());
            Assert.True(coordinator.IsCardOperationInProgress);
            Assert.False(coordinator.IsIdle);
            coordinator.EndCardOperation();
            Assert.True(coordinator.IsIdle);
            Assert.False(coordinator.IsCardOperationInProgress);
        }

        [Fact]
        public void TheCardOperationSlot_ExcludesEveryOtherOperation_InBothDirections()
        {
            var begins = new (Func<ExtensionOperationCoordinator, bool> Begin, Action<ExtensionOperationCoordinator> End)[]
            {
                (c => c.TryBeginLoad(), c => c.EndLoad()),
                (c => c.TryBeginExecution(), c => c.EndExecution()),
                (c => c.TryBeginProjectOperation(), c => c.EndProjectOperation()),
                (c => c.TryBeginScan(), c => c.EndScan()),
                (c => c.TryBeginCardOperation(), c => c.EndCardOperation()),
            };

            foreach (var first in begins)
            {
                foreach (var second in begins)
                {
                    var coordinator = new ExtensionOperationCoordinator();
                    Assert.True(first.Begin(coordinator));
                    Assert.False(second.Begin(coordinator));
                    first.End(coordinator);
                    Assert.True(second.Begin(coordinator)); // and it works again once the first is over
                    second.End(coordinator);
                }
            }
        }

        [Fact]
        public void TheCardOperationSlot_IsNoExecution_AndRaisesNoEvent()
        {
            var coordinator = new ExtensionOperationCoordinator();
            var raised = 0;
            coordinator.IsExecutingChanged += (_, _) => raised++;

            Assert.True(coordinator.TryBeginCardOperation());
            Assert.False(coordinator.IsExecuting);
            coordinator.EndCardOperation();
            coordinator.ExecutionBlocked = true;
            Assert.False(coordinator.TryBeginCardOperation());

            Assert.Equal(0, raised);
        }

        [Theory]
        [InlineData(CardSessionOpenStatus.NoReader)]
        [InlineData(CardSessionOpenStatus.NoCard)]
        [InlineData(CardSessionOpenStatus.ReaderNotSupported)]
        [InlineData(CardSessionOpenStatus.CardNotSupported)]
        [InlineData(CardSessionOpenStatus.Failed)]
        public async Task WhatTheReaderSays_IsPassedOn_AndEverythingIsGivenBack(CardSessionOpenStatus status)
        {
            var rig = new Rig();
            var host = new CardAccessHostImpl(rig.Coordinator, rig.Gate, new ScriptedCardLinkProvider(_ => Task.FromResult(new CardLinkOpenResult(status))));

            var result = await host.OpenSessionAsync();

            Assert.Equal(status, result.Status);
            Assert.Null(result.Session);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task AHostWithoutAReader_AnswersThatTheReaderCannot()
        {
            var host = new CardAccessHostImpl(new ExtensionOperationCoordinator(), new ReaderAccessGate());

            Assert.Equal(CardSessionOpenStatus.ReaderNotSupported, (await host.OpenSessionAsync()).Status);
        }

        [Fact]
        public async Task AThrowingProvider_IsAnAnswerNotAnException_AndTheLogHoldsOnlyTheType()
        {
            using var logs = CapturedLogs.Install();
            var rig = new Rig();
            var host = new CardAccessHostImpl(rig.Coordinator, rig.Gate, new ScriptedCardLinkProvider(_ => throw new InvalidOperationException("reader 'HID Global OMNIKEY 5422CL' said: 04 7D 03 B2")));

            var result = await host.OpenSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
            rig.AssertEverythingIsFree();
            var written = logs.All().Select(CapturedLogs.EverythingWrittenFor).ToList();
            Assert.Contains(written, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
            Assert.DoesNotContain(written, line => line.Contains("OMNIKEY", StringComparison.Ordinal) || line.Contains("04 7D 03 B2", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ACancelledRequest_TakesNothing()
        {
            var rig = new Rig();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Host.OpenSessionAsync(null, cts.Token));
            Assert.Equal(0, rig.Provider.Calls);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task ARequestCancelledWhileTheReaderIsAsked_GivesEverythingBack()
        {
            var rig = new Rig();
            using var cts = new CancellationTokenSource();
            var host = new CardAccessHostImpl(rig.Coordinator, rig.Gate, new ScriptedCardLinkProvider(async ct =>
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, ct);

                return new CardLinkOpenResult(CardSessionOpenStatus.NoCard);
            }));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.OpenSessionAsync(null, cts.Token));
            rig.AssertEverythingIsFree();
        }

        [Theory]
        [InlineData("047D03B2D73884")]
        [InlineData("047d03b2d73884")]
        [InlineData("04 7D 03 B2 D7 38 84")]
        [InlineData("04:7D:03:B2:D7:38:84")]
        [InlineData("04-7d-03-b2-d7-38-84")]
        public async Task TheExpectedUid_IsComparedWithoutRegardToCaseAndSeparators(string expected)
        {
            var rig = new Rig();

            var result = await rig.Host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = expected });

            Assert.True(result.IsOpened);
            result.Session!.Dispose();
        }

        [Fact]
        public async Task AnotherCard_IsNotGivenASession_AndTheLinkIsLetGo()
        {
            var rig = new Rig();

            var result = await rig.Host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04AABBCCDDEEFF" });

            Assert.Equal(CardSessionOpenStatus.UidMismatch, result.Status);
            Assert.Null(result.Session);
            Assert.Equal(1, rig.Links[0].Disposed);
            rig.AssertEverythingIsFree();
        }

        [Theory]
        [InlineData("")]
        [InlineData("04 7D 0")]
        [InlineData("ZZ")]
        [InlineData("04 7D 03 B2 D7 38 8G")]
        public async Task AnExpectedUidThatIsNoHexString_IsAMistakeOfTheCaller_AndTheReaderIsNotAsked(string expected)
        {
            var rig = new Rig();

            await Assert.ThrowsAsync<ArgumentException>(() => rig.Host.OpenSessionAsync(new CardSessionRequest { ExpectedUid = expected }));
            Assert.Equal(0, rig.Provider.Calls);
            rig.AssertEverythingIsFree();
        }

        [Fact]
        public async Task ALinkThatDoesNotMatchItsKind_IsRefused_AndLetGo()
        {
            Func<TestCardLink>[] wrongLinks =
            {
                () => new TestCardLink(Uid, CardSessionKind.Iso14443Part4),                                                     // no Type 4 link
                () => new TestCardLink(Uid, CardSessionKind.Type2),                                                              // no Type 2 link
                () => new TestCardLink(Uid, CardSessionKind.Type2, type4: ScriptedType4Link.Always9000()),                        // the wrong one
                () => new TestCardLink(Uid, CardSessionKind.Iso14443Part4, ScriptedType4Link.Always9000(), new SimulatedType2Link(null, 16)), // both
                () => new TestCardLink(Uid, (CardSessionKind)9, ScriptedType4Link.Always9000()),                                  // no kind
            };

            foreach (var make in wrongLinks)
            {
                var rig = new Rig(make);

                var result = await rig.Host.OpenSessionAsync();

                Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
                Assert.Equal(1, rig.Links[0].Disposed);
                rig.AssertEverythingIsFree();
            }
        }

        [Fact]
        public async Task DisposingASessionTwice_GivesBackOnce()
        {
            var rig = new Rig();
            var session = (await rig.Host.OpenSessionAsync()).Session!;

            session.Dispose();
            Assert.True(rig.Gate.TryEnter()); // somebody else took the reader after the first dispose
            session.Dispose();                // the second dispose must not give that reader away

            Assert.True(rig.Gate.IsHeld);
            Assert.Equal(1, rig.Links[0].Disposed);
            rig.Gate.Exit();
        }

        [Fact]
        public async Task TheSessionOfARun_TakesNeitherTheGateNorTheSlot_AndIsBoundToTheCardOfTheRun()
        {
            var rig = new Rig();
            Assert.True(rig.Coordinator.TryBeginExecution()); // the run holds the execution slot
            Assert.True(rig.Gate.TryEnter());                 // and the reader

            var result = await rig.Host.OpenForRunAsync("04 7d 03 b2 d7 38 84");

            Assert.True(result.IsOpened);
            Assert.True(rig.Coordinator.IsExecuting);
            result.Session!.Dispose();
            Assert.True(rig.Coordinator.IsExecuting); // the session gave nothing back that it never took
            Assert.True(rig.Gate.IsHeld);
            Assert.Equal(1, rig.Links[0].Disposed);
        }

        [Fact]
        public async Task TheSessionOfARun_RefusesAnotherCard()
        {
            var rig = new Rig();

            var result = await rig.Host.OpenForRunAsync("04AABBCCDDEEFF");

            Assert.Equal(CardSessionOpenStatus.UidMismatch, result.Status);
            Assert.Equal(1, rig.Links[0].Disposed);
        }

        [Fact]
        public async Task TheSessionOfARun_NeedsTheUidOfTheRun()
        {
            var rig = new Rig();

            await Assert.ThrowsAsync<ArgumentNullException>(() => rig.Host.OpenForRunAsync(null!));
            await Assert.ThrowsAsync<ArgumentException>(() => rig.Host.OpenForRunAsync("not a uid"));
            Assert.Equal(0, rig.Provider.Calls);
        }

        [Fact]
        public async Task TheHeadlessHost_UsesTheReaderThatIsInUse_UntilAProviderIsSet()
        {
            var readerBefore = RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader;
            RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader = RFiDGear.Infrastructure.ReaderTypes.None;
            try
            {
                var host = new HeadlessExtensionHost("reader");
                IRFiDGearExtensionHost contract = host;

                Assert.Same(host.CardAccess, contract.CardAccess);

                // Like its reader scan: the reader that the program uses now, and with none the answer is "no reader".
                Assert.Equal(CardSessionOpenStatus.NoReader, (await contract.CardAccess.OpenSessionAsync()).Status);

                host.UseCardLinkProvider(new ScriptedCardLinkProvider(new TestCardLink(Uid, CardSessionKind.Iso14443Part4, type4: ScriptedType4Link.Always9000())));
                var opened = await contract.CardAccess.OpenSessionAsync(new CardSessionRequest { ExpectedUid = Uid });

                Assert.True(opened.IsOpened);
                opened.Session!.Dispose();
            }
            finally
            {
                RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader = readerBefore;
            }
        }

        [Fact]
        public async Task AHostThatPredatesCardAccess_GetsTheDefault_ThatAnswersThatTheReaderCannot()
        {
            IRFiDGearExtensionHost old = new HostWithoutCardAccess();

            Assert.Equal(CardSessionOpenStatus.ReaderNotSupported, (await old.CardAccess.OpenSessionAsync()).Status);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                await old.CardAccess.OpenSessionAsync(null, cts.Token);
            });
        }

        [Fact]
        public void ASessionResult_GoesWithItsStatus()
        {
            Assert.Throws<ArgumentException>(() => new CardSessionOpenResult(CardSessionOpenStatus.Opened));
            Assert.Throws<ArgumentException>(() => new CardSessionOpenResult(CardSessionOpenStatus.NoCard, new CardSessionImpl(new TestCardLink(Uid, CardSessionKind.Iso14443Part4, ScriptedType4Link.Always9000()), null)));
        }

        // Implements only what existed before the card access: the default member of the interface must take care of the rest.
        private sealed class HostWithoutCardAccess : IRFiDGearExtensionHost
        {
            public IProjectHost Project => throw new NotSupportedException();

            public ITaskExecHost Execution => throw new NotSupportedException();

            public IReaderHost Reader => throw new NotSupportedException();

            public IAutoModeHost AutoMode => throw new NotSupportedException();

            public IAppContext AppContext => throw new NotSupportedException();
        }
    }
}
