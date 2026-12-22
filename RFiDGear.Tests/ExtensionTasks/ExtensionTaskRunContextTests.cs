#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Services.ExtensionTasks;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// What a task of an extension is given for one run (<see cref="ExtensionTaskRunContext"/>): the values, and a way to open a session
    /// on the card of the run that never reaches another card and never leaves the reader held.
    /// </summary>
    public class ExtensionTaskRunContextTests
    {
        private sealed class CountingSession : ICardSession
        {
            private readonly bool _throwOnDispose;

            public CountingSession(bool throwOnDispose = false) => _throwOnDispose = throwOnDispose;

            public string Uid => "04AABBCCDDEEFF";

            public string ChipTypeName => "test";

            public CardSessionKind Kind => CardSessionKind.Iso14443Part4;

            public IType4TagSession? Type4 => null;

            public IType2TagSession? Type2 => null;

            public int Disposed { get; private set; }

            public void Dispose()
            {
                Disposed++;

                if (_throwOnDispose)
                {
                    throw new InvalidOperationException("secret-0123456789ABCDEF");
                }
            }
        }

        private static ExtensionTaskRunContext Context(string? uid, Func<string, CancellationToken, Task<CardSessionOpenResult>>? open) =>
            new ExtensionTaskRunContext("7", "<payload/>", uid, new PlaceholderValues { CardUid = uid }, open);

        [Fact]
        public void TheContext_HoldsWhatTheRunGaveIt()
        {
            using var context = Context("04AABBCCDDEEFF", null);

            Assert.Equal("7", context.TaskIndex);
            Assert.Equal("<payload/>", context.Payload);
            Assert.Equal("04AABBCCDDEEFF", context.CardUid);
            Assert.Equal("04AABBCCDDEEFF", context.Placeholders.CardUid);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task WithoutACardInTheRun_NoSessionIsAskedFor(string? uid)
        {
            var asked = false;
            using var context = Context(uid, (_, _) => { asked = true; return Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.NoCard, null)); });

            var result = await context.OpenCardSessionAsync();

            Assert.Equal(CardSessionOpenStatus.NoCard, result.Status);
            Assert.False(asked);
        }

        [Fact]
        public async Task WithoutAWayToOpenOne_TheReaderIsToldToBeUnableToDoIt()
        {
            using var context = Context("04AABBCCDDEEFF", null);

            Assert.Equal(CardSessionOpenStatus.ReaderNotSupported, (await context.OpenCardSessionAsync()).Status);
        }

        [Fact]
        public async Task TheSessionIsAskedForTheCardOfTheRun_AndHandedOnAsItCame()
        {
            string? askedFor = null;
            var session = new CountingSession();
            using var context = Context("04AABBCCDDEEFF", (uid, _) => { askedFor = uid; return Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, session)); });

            var result = await context.OpenCardSessionAsync();

            Assert.Equal("04AABBCCDDEEFF", askedFor);
            Assert.Same(session, result.Session);
            Assert.Equal(CardSessionOpenStatus.Opened, result.Status);
        }

        [Theory]
        [InlineData(CardSessionOpenStatus.Busy)]
        [InlineData(CardSessionOpenStatus.UidMismatch)]
        [InlineData(CardSessionOpenStatus.NoCard)]
        [InlineData(CardSessionOpenStatus.CardNotSupported)]
        public async Task WhyThereIsNoSession_IsHandedOnAsItCame(CardSessionOpenStatus status)
        {
            using var context = Context("04AABBCCDDEEFF", (_, _) => Task.FromResult(new CardSessionOpenResult(status, null)));

            var result = await context.OpenCardSessionAsync();

            Assert.Equal(status, result.Status);
            Assert.Null(result.Session);
        }

        [Fact]
        public async Task AnOpenerThatThrows_IsAFailedOpen_AndNothingOfItIsKept()
        {
            using var logs = CapturedLogs.Install();
            using var context = Context("04AABBCCDDEEFF", (_, _) => throw new InvalidOperationException("secret-0123456789ABCDEF"));

            var result = await context.OpenCardSessionAsync();

            Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
            Assert.Contains(logs.From(nameof(ExtensionTaskRunContext)), e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task ACancelledOpen_IsACancellation_NotAFailedOpen()
        {
            using var source = new CancellationTokenSource();
            await source.CancelAsync();
            using var context = Context("04AABBCCDDEEFF", (_, token) => Task.FromCanceled<CardSessionOpenResult>(token));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.OpenCardSessionAsync(source.Token));
        }

        [Fact]
        public async Task WhatTheTaskLeavesOpen_IsClosedWhenTheContextIs_OnceEach()
        {
            var first = new CountingSession();
            var second = new CountingSession();
            var sessions = new System.Collections.Generic.Queue<CountingSession>(new[] { first, second });
            var context = Context("04AABBCCDDEEFF", (_, _) => Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, sessions.Dequeue())));

            await context.OpenCardSessionAsync();
            await context.OpenCardSessionAsync();

            context.Dispose();
            context.Dispose();

            Assert.Equal(1, first.Disposed);
            Assert.Equal(1, second.Disposed);
        }

        [Fact]
        public async Task ASessionThatCannotBeClosed_DoesNotStopTheOthersFromBeingClosed_AndItsMessageIsNotLogged()
        {
            using var logs = CapturedLogs.Install();
            var broken = new CountingSession(throwOnDispose: true);
            var other = new CountingSession();
            var sessions = new System.Collections.Generic.Queue<CountingSession>(new[] { broken, other });
            var context = Context("04AABBCCDDEEFF", (_, _) => Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, sessions.Dequeue())));

            await context.OpenCardSessionAsync();
            await context.OpenCardSessionAsync();
            context.Dispose();

            Assert.Equal(1, broken.Disposed);
            Assert.Equal(1, other.Disposed);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task AContextThatWasDisposed_OpensNothing_AndNeverAsksTheReader()
        {
            var asked = 0;
            var context = Context("04AABBCCDDEEFF", (_, _) => { asked++; return Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, new CountingSession())); });

            context.Dispose();
            var result = await context.OpenCardSessionAsync();

            // A task that outlived its deadline asks again after the run has gone on: the opener takes no gate and no slot.
            Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
            Assert.Null(result.Session);
            Assert.Equal(0, asked);
        }

        [Fact]
        public async Task ASessionThatIsOpenedAfterTheTaskEnded_IsClosedAtOnce_AndTheTaskGetsNone()
        {
            var late = new CountingSession();
            var release = new TaskCompletionSource<CardSessionOpenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = Context("04AABBCCDDEEFF", (_, _) => release.Task);

            var opening = context.OpenCardSessionAsync();
            context.Dispose();
            release.SetResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, late));
            var result = await opening;

            Assert.Equal(1, late.Disposed);
            Assert.Equal(CardSessionOpenStatus.Failed, result.Status);
            Assert.Null(result.Session);
        }

        // ---- The answer of a task as an error code ----

        [Fact]
        public void EveryStatus_IsTheErrorCodeOfTheSameName()
        {
            foreach (var status in Enum.GetValues<ExtensionTaskStatus>())
            {
                Assert.Equal(status.ToString(), ExtensionTaskStatusMapper.ToError(status).ToString());
            }
        }

        [Theory]
        [InlineData(99)]
        [InlineData(-1)]
        [InlineData(7)]
        public void ANumberThatIsNoStatus_IsUnknown_AndNeverANumberedErrorCode(int number)
        {
            Assert.Equal(ERROR.Unknown, ExtensionTaskStatusMapper.ToError((ExtensionTaskStatus)number));
        }
    }
}
