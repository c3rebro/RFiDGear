#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;
using RFiDGear.Services.ExtensionTasks;

using Serilog.Events;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// The kinds of task that extensions add (<see cref="ExtensionTaskRegistry"/>): which kinds are registered, and that a call to one
    /// runs off the caller's thread, under a time limit, and turns everything a task does wrong into an answer of the host without
    /// printing what the task threw.
    /// </summary>
    public class ExtensionTaskRegistryTests
    {
        private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

        internal sealed class FakeMetadata : IExtensionTaskMetadata
        {
            public FakeMetadata(string id, string displayName)
            {
                Id = id;
                DisplayName = displayName;
            }

            public string Id { get; }

            public string DisplayName { get; }
        }

        internal sealed class ThrowingMetadata : IExtensionTaskMetadata
        {
            public string Id => throw new InvalidOperationException("The metadata cannot be read.");

            public string DisplayName => "unreadable";
        }

        internal sealed class ScriptedTask : IExtensionTask
        {
            public Func<string> DefaultPayload { get; set; } = () => "<settings/>";

            public Func<string, string?> ValidateWith { get; set; } = _ => null;

            public Func<IExtensionTaskContext, CancellationToken, Task<ExtensionTaskResult>> Run { get; set; } =
                (_, _) => Task.FromResult(ExtensionTaskResult.Success);

            public string CreateDefaultPayload() => DefaultPayload();

            public string? Validate(string payload) => ValidateWith(payload);

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken) => Run(context, cancellationToken);
        }

        internal sealed class FakeContext : IExtensionTaskContext
        {
            public string TaskIndex { get; set; } = "3";

            public string Payload { get; set; } = "<settings/>";

            public string? CardUid { get; set; } = "04A1B2C3D4E5F6";

            public PlaceholderValues Placeholders { get; set; } = new PlaceholderValues { CardUid = "04A1B2C3D4E5F6" };

            public Task<CardSessionOpenResult> OpenCardSessionAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.NoCard, null));
        }

        internal static Lazy<IExtensionTask, IExtensionTaskMetadata> Export(string id, IExtensionTask task, string? name = null) =>
            new Lazy<IExtensionTask, IExtensionTaskMetadata>(() => task, new FakeMetadata(id, name ?? id));

        private static ExtensionTaskRegistry RegistryOf(string id, ScriptedTask task, TimeSpan? timeout = null) =>
            ExtensionTaskRegistry.Create(new[] { Export(id, task) }, timeout, timeout);

        // ---- Which kinds are registered ----

        [Fact]
        public void TheKinds_AreListedByName_WithTheIdTheProjectStores()
        {
            // The order is by name, not by id: the ids are the other way round, and the case of a name does not matter.
            var registry = ExtensionTaskRegistry.Create(new[]
            {
                Export("a.task", new ScriptedTask(), "write"),
                Export("b.task", new ScriptedTask(), "Read"),
                Export("c.task", new ScriptedTask(), "Read")
            });

            Assert.Equal(
                new[] { new ExtensionTaskKindInfo("b.task", "Read"), new ExtensionTaskKindInfo("c.task", "Read"), new ExtensionTaskKindInfo("a.task", "write") },
                registry.Kinds);
            Assert.True(registry.IsAvailable("a.task"));
            Assert.Equal("write", registry.DisplayNameOf("a.task"));
        }

        [Fact]
        public void AKindThatIsNotThere_IsNotAvailable_AndHasNoName()
        {
            var registry = ExtensionTaskRegistry.Create(new[] { Export("a.task", new ScriptedTask()) });

            Assert.False(registry.IsAvailable("other"));
            Assert.False(registry.IsAvailable(null));
            Assert.False(registry.IsAvailable(string.Empty));
            Assert.Null(registry.DisplayNameOf("other"));
            Assert.Null(registry.DisplayNameOf(null));
            Assert.Empty(ExtensionTaskRegistry.Empty.Kinds);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Upper")]
        [InlineData("with space")]
        [InlineData("line\n")]
        [InlineData("under/slash")]
        [InlineData("träger")]
        public void AnIdThatIsNotValid_IsIgnored_WithALogEntry(string id)
        {
            using var logs = CapturedLogs.Install();

            var registry = ExtensionTaskRegistry.Create(new[] { Export(id, new ScriptedTask()), Export("good.task", new ScriptedTask()) });

            Assert.Equal(new[] { "good.task" }, registry.Kinds.Select(kind => kind.Id));
            Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("ignored", StringComparison.Ordinal));
        }

        [Fact]
        public void AnIdOf64CharactersIsValid_AndOneOf65IsNot()
        {
            var registry = ExtensionTaskRegistry.Create(new[] { Export(new string('a', 64), new ScriptedTask()), Export(new string('b', 65), new ScriptedTask()) });

            Assert.Equal(new[] { new string('a', 64) }, registry.Kinds.Select(kind => kind.Id));
        }

        [Fact]
        public void AnIdThatTwoExtensionsUse_GivesNeitherKind()
        {
            using var logs = CapturedLogs.Install();

            var registry = ExtensionTaskRegistry.Create(new[]
            {
                Export("same.task", new ScriptedTask(), "First"),
                Export("same.task", new ScriptedTask(), "Second"),
                Export("other.task", new ScriptedTask())
            });

            Assert.Equal(new[] { "other.task" }, registry.Kinds.Select(kind => kind.Id));
            Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.RenderMessage().Contains("more than one extension", StringComparison.Ordinal));
        }

        [Fact]
        public void ATaskWhoseMetadataCannotBeRead_IsIgnored_AndTheOthersStay()
        {
            var unreadable = new Lazy<IExtensionTask, IExtensionTaskMetadata>(() => new ScriptedTask(), new ThrowingMetadata());

            var registry = ExtensionTaskRegistry.Create(new[] { unreadable, Export("good.task", new ScriptedTask()) });

            Assert.Equal(new[] { "good.task" }, registry.Kinds.Select(kind => kind.Id));
        }

        [Fact]
        public void ATaskThatCannotBeCreated_IsIgnored_WithTheTypeOfWhatItThrew_AndNeverItsMessage()
        {
            using var logs = CapturedLogs.Install();
            var broken = new Lazy<IExtensionTask, IExtensionTaskMetadata>(
                () => throw new InvalidOperationException("secret-0123456789ABCDEF"),
                new FakeMetadata("broken.task", "Broken"));

            var registry = ExtensionTaskRegistry.Create(new[] { broken, Export("good.task", new ScriptedTask()) });

            Assert.Equal(new[] { "good.task" }, registry.Kinds.Select(kind => kind.Id));
            Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public void ANameThatIsBlank_FallsBackToTheId()
        {
            var registry = ExtensionTaskRegistry.Create(new[] { Export("nameless.task", new ScriptedTask(), "  ") });

            Assert.Equal("nameless.task", registry.DisplayNameOf("nameless.task"));
        }

        [Fact]
        public void ACompositionThatFails_GivesAnEmptyRegistry_AndTheTypeIsLogged()
        {
            using var logs = CapturedLogs.Install();

            var registry = ExtensionTaskRegistry.FromComposition(() => throw new InvalidOperationException("secret-0123456789ABCDEF"));

            Assert.Empty(registry.Kinds);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public void NoContainer_IsNoKind()
        {
            Assert.Empty(ExtensionTaskRegistry.FromContainer(null).Kinds);
        }

        // ---- The settings of a task ----

        [Fact]
        public async Task TheDefaultSettings_ComeFromTheTask()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { DefaultPayload = () => "<settings kind=\"read\"/>" });

            Assert.Equal("<settings kind=\"read\"/>", await registry.CreateDefaultPayloadAsync("a.task"));
        }

        [Fact]
        public async Task DefaultSettings_ThatAProjectCannotKeep_AreNone()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { DefaultPayload = () => "bad\u0001text" });

            Assert.Null(await registry.CreateDefaultPayloadAsync("a.task"));
            Assert.Null(await registry.CreateDefaultPayloadAsync("missing.task"));
            Assert.Null(await registry.CreateDefaultPayloadAsync(null));
        }

        [Fact]
        public async Task DefaultSettings_OfATaskThatThrows_AreNone()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { DefaultPayload = () => throw new InvalidOperationException("boom") });

            Assert.Null(await registry.CreateDefaultPayloadAsync("a.task"));
        }

        [Fact]
        public async Task SettingsThatTheTaskAccepts_AreValid_AndWhatItRefusesComesBackAsText()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { ValidateWith = payload => payload == "good" ? null : "The text is wrong." });

            Assert.True((await registry.ValidateAsync("a.task", "good")).IsValid);

            var refused = await registry.ValidateAsync("a.task", "bad");

            Assert.False(refused.IsValid);
            Assert.Equal("The text is wrong.", refused.Problem);
        }

        [Fact]
        public async Task TheProblemOfATask_IsOneLineOfAtMost200Characters()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { ValidateWith = _ => "first\r\nsecond\t" + new string('x', 400) });

            var problem = (await registry.ValidateAsync("a.task", "x")).Problem!;

            Assert.Equal(200, problem.Length);
            Assert.DoesNotContain('\n', problem);
            Assert.DoesNotContain('\r', problem);
            Assert.DoesNotContain('\t', problem);
        }

        [Fact]
        public async Task SettingsOfAKindThatIsNotThere_AreInvalid_WithTheFixedDetail()
        {
            var registry = ExtensionTaskRegistry.Empty;

            var answer = await registry.ValidateAsync("missing.task", "x");

            Assert.False(answer.IsValid);
            Assert.Equal(ExtensionTaskRegistry.MissingDetail, answer.Problem);
            Assert.False((await registry.ValidateAsync(null, "x")).IsValid);
        }

        [Fact]
        public async Task ATaskThatThrowsWhileItChecks_IsInvalid_AndTheMessageIsNotKept()
        {
            using var logs = CapturedLogs.Install();
            var registry = RegistryOf("a.task", new ScriptedTask { ValidateWith = _ => throw new InvalidOperationException("secret-0123456789ABCDEF") });

            var answer = await registry.ValidateAsync("a.task", "x");

            Assert.False(answer.IsValid);
            Assert.DoesNotContain("secret", answer.Problem, StringComparison.Ordinal);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
            Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        }

        [Fact]
        public async Task ATaskThatNeverEndsItsCheck_IsInvalidWhenTheTimeIsOut()
        {
            var release = new ManualResetEventSlim();
            var registry = RegistryOf("a.task", new ScriptedTask { ValidateWith = _ => { release.Wait(TimeSpan.FromSeconds(30)); return null; } }, Short);

            var answer = await registry.ValidateAsync("a.task", "x");
            release.Set();

            Assert.False(answer.IsValid);
            Assert.Equal("Timeout", answer.Problem);
        }

        // ---- Running a task ----

        [Fact]
        public async Task ARun_GivesTheStatusAndTheDetailOfTheTask()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => Task.FromResult(new ExtensionTaskResult(ExtensionTaskStatus.IsNotTrue, "NotNdef")) });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.IsNotTrue, result.Status);
            Assert.Equal("NotNdef", result.Detail);
        }

        [Fact]
        public async Task ARun_GetsTheContextItWasCalledWith()
        {
            IExtensionTaskContext? seen = null;
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (context, _) => { seen = context; return Task.FromResult(ExtensionTaskResult.Success); } });
            var context = new FakeContext();

            await registry.ExecuteAsync("a.task", context, CancellationToken.None);

            Assert.Same(context, seen);
        }

        [Fact]
        public async Task ARunOfAKindThatIsNotThere_IsAProtocolConstraint_WithTheFixedDetail()
        {
            var result = await ExtensionTaskRegistry.Empty.ExecuteAsync("missing.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.ProtocolConstraint, result.Status);
            Assert.Equal("ExtensionMissing", result.Detail);
            Assert.Equal(ExtensionTaskStatus.ProtocolConstraint, (await ExtensionTaskRegistry.Empty.ExecuteAsync(null, new FakeContext(), CancellationToken.None)).Status);
        }

        [Fact]
        public async Task ATaskThatThrows_IsUnknown_AndOnlyTheTypeIsLogged()
        {
            using var logs = CapturedLogs.Install();
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => throw new InvalidOperationException("secret-0123456789ABCDEF") });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("ExtensionFailed", result.Detail);
            Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task ATaskThatFailsInsideItsTask_IsUnknown_Too()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = async (_, _) => { await Task.Yield(); throw new InvalidOperationException("later"); } });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("ExtensionFailed", result.Detail);
        }

        [Fact]
        public async Task ATaskThatAnswersNothing_IsUnknown()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => Task.FromResult<ExtensionTaskResult>(null!) });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("NoResult", result.Detail);
        }

        [Fact]
        public async Task ATaskThatCancelsItself_IsUnknown()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => Task.FromCanceled<ExtensionTaskResult>(new CancellationToken(true)) });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("Cancelled", result.Detail);
        }

        [Theory]
        [InlineData("CardFull", "CardFull")]
        [InlineData("with space and\nline", "withspaceandline")]
        [InlineData("key=00112233", "key00112233")]
        [InlineData("a.b_c-d:e", "a.b_c-d:e")]
        [InlineData("", null)]
        [InlineData("!!!", null)]
        [InlineData(null, null)]
        public async Task TheDetail_KeepsOnlyWhatADetailMayHold(string? given, string? expected)
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => Task.FromResult(new ExtensionTaskResult(ExtensionTaskStatus.ProtocolConstraint, given)) });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(expected, result.Detail);
            Assert.Equal(ExtensionTaskStatus.ProtocolConstraint, result.Status);
        }

        [Fact]
        public async Task TheDetail_IsCutAt64Characters()
        {
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => Task.FromResult(new ExtensionTaskResult(ExtensionTaskStatus.NoError, new string('x', 200))) });

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);

            Assert.Equal(new string('x', 64), result.Detail);
        }

        [Fact]
        public async Task ATaskRunsOnAWorkerThread_WithoutTheSynchronizationContextOfTheCaller()
        {
            var original = SynchronizationContext.Current;
            SynchronizationContext? seen = new SynchronizationContext();
            var onThePool = false;

            try
            {
                SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
                var registry = RegistryOf("a.task", new ScriptedTask
                {
                    Run = (_, _) =>
                    {
                        seen = SynchronizationContext.Current;
                        onThePool = Thread.CurrentThread.IsThreadPoolThread;

                        return Task.FromResult(ExtensionTaskResult.Success);
                    }
                });

                await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(original);
            }

            // (The thread need not differ from the caller's: the caller is a pool thread that is free again once it awaits.)
            Assert.Null(seen);
            Assert.True(onThePool);
        }

        [Fact]
        public async Task ATaskThatIgnoresTheToken_IsUnknownWhenTheTimeIsOut_AndItsTokenIsCancelled()
        {
            var release = new ManualResetEventSlim();
            var tokenSeen = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = (_, token) =>
                    {
                        tokenSeen.TrySetResult(token);
                        release.Wait(TimeSpan.FromSeconds(30));

                        return Task.FromResult(ExtensionTaskResult.Success);
                    }
                },
                Short);

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);
            var token = await tokenSeen.Task;

            // The token is cancelled on another thread (a callback of the task must not hold the caller): wait for it, and only then let
            // the task go (a task that has ended has nothing left to cancel).
            var cancelled = SpinWait.SpinUntil(() => token.IsCancellationRequested, TimeSpan.FromSeconds(10));
            release.Set();

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("Timeout", result.Detail);
            Assert.True(cancelled);
        }

        [Fact]
        public async Task ACancellationCallbackThatBlocks_DoesNotKeepTheCallerWaiting()
        {
            // The callbacks that a task registers on its token run on the thread that cancels. One that blocks must not hold the caller
            // up when the time is out (the cancellation is made on another thread).
            var release = new ManualResetEventSlim();
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = (_, token) =>
                    {
                        token.Register(() => release.Wait(TimeSpan.FromSeconds(30)));
                        release.Wait(TimeSpan.FromSeconds(30));

                        return Task.FromResult(ExtensionTaskResult.Success);
                    }
                },
                Short);

            var started = System.Diagnostics.Stopwatch.StartNew();
            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            started.Stop();
            release.Set();

            Assert.Equal("Timeout", result.Detail);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(8), "The caller waited for the callback.");
        }

        [Fact]
        public async Task ACancellationCallbackThatThrows_DoesNotReachTheCaller_AndOnlyItsTypeIsLogged()
        {
            using var logs = CapturedLogs.Install();
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = async (_, token) =>
                    {
                        token.Register(() => throw new InvalidOperationException("secret-0123456789ABCDEF"));
                        await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);

                        return ExtensionTaskResult.Success;
                    }
                },
                Short);

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(ExtensionTaskStatus.Unknown, result.Status);
            Assert.Equal("Timeout", result.Detail);

            var logged = SpinWait.SpinUntil(
                () => logs.From(nameof(ExtensionTaskRegistry)).Any(e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal)),
                TimeSpan.FromSeconds(10));

            Assert.True(logged);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task ACallerThatCancels_GetsTheCancellation_AndTheTaskIsTold()
        {
            var tokenSeen = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = async (_, token) =>
                    {
                        tokenSeen.TrySetResult(token);
                        await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);

                        return ExtensionTaskResult.Success;
                    }
                },
                TimeSpan.FromSeconds(30));
            using var source = new CancellationTokenSource();

            var running = registry.ExecuteAsync("a.task", new FakeContext(), source.Token);
            var token = await tokenSeen.Task;
            await source.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

            // Cancelled on another thread: wait for it.
            Assert.True(SpinWait.SpinUntil(() => token.IsCancellationRequested, TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task ACallerThatHasCancelledAlready_StartsNothing()
        {
            var started = false;
            var registry = RegistryOf("a.task", new ScriptedTask { Run = (_, _) => { started = true; return Task.FromResult(ExtensionTaskResult.Success); } });
            using var source = new CancellationTokenSource();
            await source.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.ExecuteAsync("a.task", new FakeContext(), source.Token));

            // A task that was queued before the cancellation was looked at would start a moment later: give it the time.
            await Task.Delay(300);

            Assert.False(started);
        }

        [Fact]
        public async Task ATaskThatFailsAfterTheTimeIsOut_IsLogged_NotLeftUnobserved()
        {
            using var logs = CapturedLogs.Install();
            var fail = new ManualResetEventSlim();
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = async (_, _) =>
                    {
                        await Task.Run(() => fail.Wait(TimeSpan.FromSeconds(30)));
                        finished.TrySetResult(true);

                        throw new InvalidOperationException("secret-0123456789ABCDEF");
                    }
                },
                Short);

            var result = await registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None);
            fail.Set();
            await finished.Task;

            Assert.Equal("Timeout", result.Detail);

            // The failure is logged by type when it happens; wait for the log entry, which is written by a continuation.
            var logged = SpinWait.SpinUntil(
                () => logs.From(nameof(ExtensionTaskRegistry)).Any(e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal)),
                TimeSpan.FromSeconds(10));

            Assert.True(logged);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
        }

        [Fact]
        public async Task SeveralRunsAtOnce_DoNotWaitForEachOther()
        {
            var both = new CountdownEvent(2);
            var registry = RegistryOf(
                "a.task",
                new ScriptedTask
                {
                    Run = (_, _) =>
                    {
                        both.Signal();

                        // Only returns when the other run has started too: a registry that serialises its calls would never get here.
                        return Task.FromResult(both.Wait(TimeSpan.FromSeconds(10)) ? ExtensionTaskResult.Success : new ExtensionTaskResult(ExtensionTaskStatus.Unknown, "Serialised"));
                    }
                });

            var results = await Task.WhenAll(
                registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None),
                registry.ExecuteAsync("a.task", new FakeContext(), CancellationToken.None));

            Assert.All(results, result => Assert.Equal(ExtensionTaskStatus.NoError, result.Status));
        }

        // ---- The shapes ----

        [Theory]
        [InlineData("a", true)]
        [InlineData("nfc.read-ndef", true)]
        [InlineData("a_b.c-d9", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("A", false)]
        [InlineData("a b", false)]
        [InlineData("a\n", false)]
        [InlineData("a/b", false)]
        public void AKindId_IsLowerCaseLettersDigitsDotUnderscoreAndHyphen(string? id, bool valid)
        {
            Assert.Equal(valid, ExtensionTaskKindSyntax.IsValidKindId(id));
        }

        [Theory]
        [InlineData("plain text", true)]
        [InlineData("", true)]
        [InlineData("<a b=\"c\">]]></a>", true)]
        [InlineData("tab\tline\nreturn\r", true)]
        [InlineData("emoji \U0001F600", true)]
        [InlineData("bell\u0007", false)]
        [InlineData("nul\u0000", false)]
        [InlineData("not a char ￾", false)]
        [InlineData(null, false)]
        public void APayload_MustBeSomethingXmlCanKeep(string? payload, bool storable)
        {
            Assert.Equal(storable, ExtensionTaskPayload.IsStorable(payload));
        }

        [Fact]
        public void APayload_WithALoneSurrogate_IsNotStorable_AndOneWithAPairIs()
        {
            // Built here: a theory row cannot carry a lone surrogate, the serialiser of the runner turns it into U+FFFD.
            Assert.False(ExtensionTaskPayload.IsStorable("lone " + (char)0xD800 + " high"));
            Assert.False(ExtensionTaskPayload.IsStorable("lone " + (char)0xDC00 + " low"));
            Assert.False(ExtensionTaskPayload.IsStorable("ends with a high " + (char)0xD83D));
            Assert.False(ExtensionTaskPayload.IsStorable("" + (char)0xDE00 + (char)0xD83D));
            Assert.True(ExtensionTaskPayload.IsStorable("a pair " + (char)0xD83D + (char)0xDE00));
        }

        [Fact]
        public void APayload_IsLimitedInLength()
        {
            Assert.True(ExtensionTaskPayload.IsStorable(new string('x', ExtensionTaskPayload.MaxLength)));
            Assert.False(ExtensionTaskPayload.IsStorable(new string('x', ExtensionTaskPayload.MaxLength + 1)));
        }

        [Fact]
        public void TheStatusesOfATask_AreNamesOfTheNormalizedErrorCodes_AndTheirNumbersAreFixed()
        {
            var codes = Enum.GetNames(typeof(ERROR)).ToHashSet(StringComparer.Ordinal);

            Assert.All(Enum.GetNames(typeof(ExtensionTaskStatus)), name => Assert.Contains(name, codes));
            Assert.Equal(
                new[] { ("NoError", 0), ("IsNotTrue", 1), ("ProtocolConstraint", 2), ("TransportError", 3), ("AuthFailure", 4), ("PermissionDenied", 5), ("Unknown", 6) },
                Enum.GetValues<ExtensionTaskStatus>().Select(status => (status.ToString(), (int)status)));
        }

        [Fact]
        public void TheResult_IsSuccessOnlyForNoError_AndRefusesAStatusThatDoesNotExist()
        {
            Assert.True(ExtensionTaskResult.Success.IsSuccess);
            Assert.Null(ExtensionTaskResult.Success.Detail);
            Assert.All(
                Enum.GetValues<ExtensionTaskStatus>().Where(status => status != ExtensionTaskStatus.NoError),
                status => Assert.False(new ExtensionTaskResult(status).IsSuccess));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ExtensionTaskResult((ExtensionTaskStatus)99));
        }
    }
}
