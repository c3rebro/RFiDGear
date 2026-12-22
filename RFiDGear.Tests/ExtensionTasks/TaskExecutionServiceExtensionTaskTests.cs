#nullable enable
using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Models;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.Services.TaskExecution;
using RFiDGear.Tests.ExtensionTasks;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// A task of an extension in the loop of a run: it runs in its order and under its condition like any other task, it gets the
    /// payload, the card and the values of the run, and its answer is the result that the tasks after it can depend on. The card of
    /// these runs has the UID 0123456789.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is TaskExecutionServiceTests.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class TaskExecutionServiceTests
    {
        private const string RunCardUid = "0123456789";

        private sealed class ScriptedSession : ICardSession
        {
            public string Uid => RunCardUid;

            public string ChipTypeName => "test";

            public CardSessionKind Kind => CardSessionKind.Iso14443Part4;

            public IType4TagSession? Type4 => null;

            public IType2TagSession? Type2 => null;

            public int Disposed { get; private set; }

            public void Dispose() => Disposed++;
        }

        private static ExtensionTaskViewModel Ext(string index, string kind = "a.task", string payload = "p", ERROR? whenLevel = null, string? whenTask = null)
        {
            var task = new ExtensionTaskViewModel { CurrentTaskIndex = index, KindId = kind, Payload = payload };

            if (whenLevel != null)
            {
                task.SelectedExecuteConditionErrorLevel = whenLevel.Value;
                task.SelectedExecuteConditionTaskIndex = whenTask;
            }

            return task;
        }

        private static ExtensionTaskRegistry Registry(params (string Id, ExtensionTaskRegistryTests.ScriptedTask Task)[] kinds) =>
            ExtensionTaskRegistry.Create(kinds.Select(kind => ExtensionTaskRegistryTests.Export(kind.Id, kind.Task)).ToList());

        private static ExtensionTaskRegistryTests.ScriptedTask Answers(ExtensionTaskStatus status, string? detail = null, Action<IExtensionTaskContext>? seen = null) =>
            new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = (context, _) =>
                {
                    seen?.Invoke(context);

                    return Task.FromResult(new ExtensionTaskResult(status, detail));
                }
            };

        // Runs a project through the real service with the kinds that extensions add, a way to open a session on the card of the run, and
        // the variables of the run.
        private static Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunWithExtensionsAsync(
            ExtensionTaskRegistry registry,
            Func<string, CancellationToken, Task<CardSessionOpenResult>>? openSession,
            Dictionary<string, string>? variables,
            params Func<object>[] createTasks) =>
            RunWithTimerAsync(registry, openSession, variables, null, createTasks);

        // The same with the watchdog of the tasks, which a test can look at.
        private static async Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunWithTimerAsync(
            ExtensionTaskRegistry registry,
            Func<string, CancellationToken, Task<CardSessionOpenResult>>? openSession,
            Dictionary<string, string>? variables,
            IDispatcherTimerAdapter? taskTimeout,
            params Func<object>[] createTasks)
        {
            TaskExecutionResult? result = null;
            var observations = new List<TaskExecutionObservation>();

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var chip = new GenericChipModel(RunCardUid, CARD_TYPE.EM4102);
                var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip };

                using (ReaderDeviceScope.Use(reader))
                {
                    var handler = new ChipTaskHandlerModel();

                    foreach (var create in createTasks)
                    {
                        handler.TaskCollection.Add(create());
                    }

                    var request = new TaskExecutionRequest
                    {
                        TaskHandler = handler,
                        VariablesFromArgs = variables ?? new Dictionary<string, string>(),
                        Timeouts = TaskExecutionTimeouts.Default,
                        Observations = observations
                    };

                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    var service = new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), taskTimeout ?? new StubDispatcherTimerAdapter(), null, null!, registry)
                    {
                        RunCardSessions = openSession
                    };

                    result = await service.ExecuteOnceAsync(request, limit.Token);
                }
            });

            return (result!, observations);
        }

        private static Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunWithExtensionsAsync(
            ExtensionTaskRegistry registry, params Func<object>[] createTasks) =>
            RunWithExtensionsAsync(registry, null, null, createTasks);

        [Fact]
        public async Task ATaskOfAnExtension_RunsInItsOrder_AndGetsItsPayloadItsIndexAndTheCardOfTheRun()
        {
            IExtensionTaskContext? seen = null;
            string? payload = null;
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = (context, _) =>
                {
                    seen = context;
                    payload = context.Payload;

                    return Task.FromResult(ExtensionTaskResult.Success);
                }
            }));
            ExtensionTaskViewModel? task = null;

            var (_, observations) = await RunWithExtensionsAsync(registry, () => task = Ext("0", payload: "<read/>"));

            var observation = Assert.Single(observations);
            Assert.Equal("Executed", observation.Decision);
            Assert.True(observation.WasSuccessful);
            Assert.Equal("<read/>", payload);
            Assert.Equal("0", seen!.TaskIndex);
            Assert.Equal(RunCardUid, seen.CardUid);
            Assert.Equal(RunCardUid, seen.Placeholders.CardUid);
            Assert.Equal(ERROR.NoError, task!.CurrentTaskErrorLevel);
            Assert.True(task.IsTaskCompletedSuccessfully);
            Assert.Equal(TaskExecutionState.Completed, task.ExecutionState);
            Assert.Single(task.AttemptResults);
        }

        [Theory]
        [InlineData(ExtensionTaskStatus.IsNotTrue, ERROR.IsNotTrue)]
        [InlineData(ExtensionTaskStatus.ProtocolConstraint, ERROR.ProtocolConstraint)]
        [InlineData(ExtensionTaskStatus.TransportError, ERROR.TransportError)]
        [InlineData(ExtensionTaskStatus.AuthFailure, ERROR.AuthFailure)]
        [InlineData(ExtensionTaskStatus.PermissionDenied, ERROR.PermissionDenied)]
        [InlineData(ExtensionTaskStatus.Unknown, ERROR.Unknown)]
        public async Task TheAnswerOfATask_IsTheErrorLevelOfTheSameName_AndAnythingButNoErrorFailsIt(ExtensionTaskStatus status, ERROR expected)
        {
            ExtensionTaskViewModel? task = null;

            var (_, observations) = await RunWithExtensionsAsync(Registry(("a.task", Answers(status))), () => task = Ext("0"));

            Assert.Equal(expected, task!.CurrentTaskErrorLevel);
            Assert.False(task.IsTaskCompletedSuccessfully);
            Assert.False(Assert.Single(observations).WasSuccessful);
        }

        [Fact]
        public async Task ATaskOfAKindThatIsNotInstalled_RunsAsAProtocolConstraint_AndTheProjectIsLeftAsItWas()
        {
            ExtensionTaskViewModel? task = null;

            var (_, observations) = await RunWithExtensionsAsync(ExtensionTaskRegistry.Empty, () => task = Ext("0", kind: "only.on.another.pc", payload: "<kept/>"));

            Assert.Equal("Executed", Assert.Single(observations).Decision);
            Assert.Equal(ERROR.ProtocolConstraint, task!.CurrentTaskErrorLevel);
            Assert.False(task.IsTaskCompletedSuccessfully);
            Assert.Equal("only.on.another.pc", task.KindId);
            Assert.Equal("<kept/>", task.Payload);
        }

        [Fact]
        public async Task ATaskThatThrows_EndsUnknown_AndTheRunGoesOn()
        {
            ExtensionTaskViewModel? first = null;
            ExtensionTaskViewModel? second = null;
            var registry = Registry(
                ("a.task", new ExtensionTaskRegistryTests.ScriptedTask { Run = (_, _) => throw new InvalidOperationException("secret-0123456789ABCDEF") }),
                ("b.task", Answers(ExtensionTaskStatus.NoError)));

            var (_, observations) = await RunWithExtensionsAsync(registry, () => first = Ext("0"), () => second = Ext("1", kind: "b.task"));

            Assert.Equal(ERROR.Unknown, first!.CurrentTaskErrorLevel);
            Assert.Equal(ERROR.NoError, second!.CurrentTaskErrorLevel);
            Assert.Equal(new[] { "Executed", "Executed" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
        }

        // ---- The condition: the same rules as for the other kinds, in both directions ----

        [Fact]
        public async Task ATaskOfAnExtension_FollowsItsExecuteCondition_LikeTheOtherKinds()
        {
            var tasks = new List<ExtensionTaskViewModel>();
            var registry = Registry(("a.task", Answers(ExtensionTaskStatus.ProtocolConstraint)));

            var (_, observations) = await RunWithExtensionsAsync(
                registry,
                () => Added(tasks, Ext("0")),

                // Runs: the task before ended with ProtocolConstraint.
                () => Added(tasks, Ext("1", whenLevel: ERROR.ProtocolConstraint, whenTask: "0")),

                // Does not run: the first task did not end with AuthFailure.
                () => Added(tasks, Ext("2", whenLevel: ERROR.AuthFailure, whenTask: "0")));

            Assert.Equal(new[] { "Executed", "Executed", "Skipped" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Single(tasks[0].AttemptResults);
            Assert.Single(tasks[1].AttemptResults);
            Assert.Empty(tasks[2].AttemptResults);
            Assert.Equal(ERROR.Empty, tasks[2].CurrentTaskErrorLevel);
        }

        [Fact]
        public async Task TheTasksOfEveryKindWithACommand_RunOrSkipByTheResultOfATaskOfAnExtension()
        {
            // The one helper runs the condition of the DESFire, Classic and Ultralight tasks and of the tasks of extensions alike. The gate
            // ends AuthFailure; a task that asks for AuthFailure runs (its command ends with whatever the test reader makes of it), one that
            // asks for NoError is stepped over without a command. The view models are made inside the factories: they need the STA thread.
            var registry = Registry(("a.task", Answers(ExtensionTaskStatus.AuthFailure)));
            var tasks = new List<IGenericTask>();

            T When<T>(T task, string index, ERROR level)
                where T : IGenericTask
            {
                task.CurrentTaskIndex = index;
                task.SelectedExecuteConditionErrorLevel = level;
                task.SelectedExecuteConditionTaskIndex = "0";
                tasks.Add(task);

                return task;
            }

            var (_, observations) = await RunWithExtensionsAsync(
                registry,
                () => Added<IGenericTask>(tasks, Ext("0")),
                () => When(new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.ReadAppSettings }, "1", ERROR.AuthFailure),
                () => When(new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.ReadAppSettings }, "2", ERROR.NoError),
                () => When(new MifareClassicSetupViewModel { SelectedTaskType = TaskType_MifareClassicTask.ReadData }, "3", ERROR.AuthFailure),
                () => When(new MifareClassicSetupViewModel { SelectedTaskType = TaskType_MifareClassicTask.ReadData }, "4", ERROR.NoError),
                () => When(new MifareUltralightSetupViewModel { SelectedTaskType = TaskType_MifareUltralightTask.ReadData }, "5", ERROR.AuthFailure),
                () => When(new MifareUltralightSetupViewModel { SelectedTaskType = TaskType_MifareUltralightTask.ReadData }, "6", ERROR.NoError));

            Assert.Equal(
                new[] { "Executed", "Executed", "Skipped", "Executed", "Skipped", "Executed", "Skipped" },
                observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(new[] { 1, 1, 0, 1, 0, 1, 0 }, tasks.Select(task => task.AttemptResults.Count));
        }
        [Fact]
        public async Task ATaskOfAnExtension_IsGatedByABuiltInTask_AndGatesALaterOne()
        {
            // The built-in task before it ends with whatever the test reader makes of it; the task of the extension runs when that is
            // its level, and the one after it runs when the extension task answered NoError, the other one when it did not.
            var registry = Registry(("a.task", Answers(ExtensionTaskStatus.NoError)));
            MifareUltralightSetupViewModel? probe = null;

            // First a run of the probe alone, to learn what the test reader makes of it.
            await RunWithExtensionsAsync(registry, () => probe = new MifareUltralightSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareUltralightTask.ReadData });
            var probeLevel = probe!.CurrentTaskErrorLevel;
            Assert.NotEqual(ERROR.Empty, probeLevel);

            // Then the project: the task of the extension on that level, the next task on its answer, a last one on another answer.
            ExtensionTaskViewModel? extension = null;
            MifareUltralightSetupViewModel? last = null;
            MifareUltralightSetupViewModel? skipped = null;

            var (_, observations) = await RunWithExtensionsAsync(
                registry,
                () => new MifareUltralightSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareUltralightTask.ReadData },
                () => extension = Ext("1", whenLevel: probeLevel, whenTask: "0"),
                () => last = new MifareUltralightSetupViewModel { CurrentTaskIndex = "2", SelectedTaskType = TaskType_MifareUltralightTask.ReadData, SelectedExecuteConditionErrorLevel = ERROR.NoError, SelectedExecuteConditionTaskIndex = "1" },
                () => skipped = new MifareUltralightSetupViewModel { CurrentTaskIndex = "3", SelectedTaskType = TaskType_MifareUltralightTask.ReadData, SelectedExecuteConditionErrorLevel = ERROR.AuthFailure, SelectedExecuteConditionTaskIndex = "1" });

            Assert.Equal(new[] { "Executed", "Executed", "Executed", "Skipped" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(ERROR.NoError, extension!.CurrentTaskErrorLevel);
            Assert.Single(last!.AttemptResults);
            Assert.Empty(skipped!.AttemptResults);
        }
        // ---- The watchdog ----

        private sealed class RecordingTimer : IDispatcherTimerAdapter
        {
            private bool _enabled;

            public List<string> Events { get; } = new List<string>();

            public bool IsEnabled
            {
                get => _enabled;
                set
                {
                    _enabled = value;
                    Events.Add("enabled=" + value);
                }
            }

            public object? Tag { get; set; }

            public bool Running { get; private set; }

            public void Start()
            {
                Running = true;
                Events.Add("start");
            }

            public void Stop()
            {
                Running = false;
                Events.Add("stop");
            }

            public void Dispose()
            {
                // The recording timer holds nothing that needs to be released.
            }
        }

        [Fact]
        public async Task TheWatchdogOfTheTask_StandsStillWhileATaskOfAnExtensionRuns_AndRunsAgainAfterwards()
        {
            var timer = new RecordingTimer();
            var runningDuringTheTask = true;
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = (_, _) =>
                {
                    runningDuringTheTask = timer.Running;
                    timer.Events.Add("task");

                    return Task.FromResult(ExtensionTaskResult.Success);
                }
            }));
            var after = new List<MifareUltralightSetupViewModel>();

            // The moment the answer of the task is written to the task is right after the watchdog was given back to the loop.
            bool? runningWhenTheAnswerIsIn = null;

            await RunWithTimerAsync(
                registry,
                null,
                null,
                timer,
                () =>
                {
                    var extension = Ext("0");
                    extension.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(ExtensionTaskViewModel.IsTaskCompletedSuccessfully))
                        {
                            runningWhenTheAnswerIsIn = timer.Running;
                        }
                    };

                    return extension;
                },
                () => Added(after, new MifareUltralightSetupViewModel { CurrentTaskIndex = "1", SelectedTaskType = TaskType_MifareUltralightTask.ReadData }));

            // The registry owns the deadline of the task: a watchdog of seconds would give up a task that is only slow.
            Assert.False(runningDuringTheTask);

            // Stopped before the task, started and enabled again right after it.
            var at = timer.Events.IndexOf("task");
            Assert.True(at > 0);
            Assert.Equal("stop", timer.Events[at - 1]);
            Assert.Equal(new[] { "stop", "start", "enabled=True" }, timer.Events.Skip(at + 1).Take(3));
            Assert.True(runningWhenTheAnswerIsIn);
            Assert.Single(after[0].AttemptResults);   // the run went on to the next task
        }

        // ---- The values of the run ----

        [Fact]
        public async Task ThePlaceholdersOfATask_TakeTheValuesOfTheRun()
        {
            PlaceholderValues? values = null;
            string? resolved = null;
            var issues = string.Empty;
            var gate = Ext("0", kind: "b.task");
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = (context, _) =>
                {
                    values = context.Placeholders;
                    var resolution = PlaceholderResolver.Resolve(context.Payload, context.Placeholders);
                    issues = string.Join(',', resolution.Issues.Select(issue => issue.Kind.ToString()));
                    resolved = resolution.Text;

                    return Task.FromResult(ExtensionTaskResult.Success);
                }
            }), ("b.task", Answers(ExtensionTaskStatus.IsNotTrue)));

            await RunWithExtensionsAsync(
                registry,
                null,
                new Dictionary<string, string> { ["$BADGE"] = "B-17" },
                () => gate,
                () => Ext("1", payload: "uid={{Card.UID}};badge={{Var.BADGE}};before={{Task.Result}};zero={{Task.0.Result}}"));

            Assert.Equal(RunCardUid, values!.CardUid);
            Assert.Equal(DateTime.Today, values.Today);
            Assert.Equal("B-17", values.Variables!["$BADGE"]);   // the variables of a run are named with the $ they have in a start-up argument
            Assert.True(resolved != null, "issues: " + issues);
            Assert.Equal("uid=0123456789;badge=B-17;before=IsNotTrue;zero=IsNotTrue", resolved);
        }

        // ---- The session on the card of the run ----

        [Fact]
        public async Task ATaskThatAsksForASession_GetsItForTheCardOfTheRun_AndWhatItLeavesOpenIsClosedWhenItEnds()
        {
            var session = new ScriptedSession();
            string? askedFor = null;
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = async (context, token) =>
                {
                    var opened = await context.OpenCardSessionAsync(token);

                    Assert.Equal(CardSessionOpenStatus.Opened, opened.Status);

                    return ExtensionTaskResult.Success;
                }
            }));

            await RunWithExtensionsAsync(
                registry,
                (uid, _) =>
                {
                    askedFor = uid;

                    return Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, session));
                },
                null,
                () => Ext("0"));

            Assert.Equal(RunCardUid, askedFor);
            Assert.Equal(1, session.Disposed);
        }

        [Fact]
        public async Task ASessionThatTheTaskClosedItself_IsNotClosedTwiceByTheHostOnlyBecauseItWasOpened()
        {
            var session = new ScriptedSession();
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = async (context, token) =>
                {
                    var opened = await context.OpenCardSessionAsync(token);
                    opened.Session!.Dispose();

                    return ExtensionTaskResult.Success;
                }
            }));

            await RunWithExtensionsAsync(registry, (_, _) => Task.FromResult(new CardSessionOpenResult(CardSessionOpenStatus.Opened, session)), null, () => Ext("0"));

            // The task closed it, and the host closes what is left: both calls reach the session, which is idempotent in the host.
            Assert.Equal(2, session.Disposed);
        }

        [Fact]
        public async Task WithoutAWayToOpenASession_TheTaskIsToldThatTheReaderCannot()
        {
            CardSessionOpenStatus? status = null;
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = async (context, token) =>
                {
                    status = (await context.OpenCardSessionAsync(token)).Status;

                    return ExtensionTaskResult.Success;
                }
            }));

            await RunWithExtensionsAsync(registry, () => Ext("0"));

            Assert.Equal(CardSessionOpenStatus.ReaderNotSupported, status);
        }

        [Fact]
        public async Task AnOpenerThatThrows_IsAFailedOpen_AndTheTaskGoesOn()
        {
            CardSessionOpenStatus? status = null;
            var registry = Registry(("a.task", new ExtensionTaskRegistryTests.ScriptedTask
            {
                Run = async (context, token) =>
                {
                    status = (await context.OpenCardSessionAsync(token)).Status;

                    return ExtensionTaskResult.Success;
                }
            }));

            var (_, observations) = await RunWithExtensionsAsync(
                registry,
                (_, _) => throw new InvalidOperationException("secret-0123456789ABCDEF"),
                null,
                () => Ext("0"));

            Assert.Equal(CardSessionOpenStatus.Failed, status);
            Assert.True(Assert.Single(observations).WasSuccessful);
        }

        [Fact]
        public async Task TheNameOfTheKindOfATask_IsExtAndTheKindId_InTheResultOfTheRun_ForATaskThatRanAndOneThatDidNot()
        {
            var registry = Registry(("a.task", Answers(ExtensionTaskStatus.NoError)));
            ExtensionTaskViewModel? ran = null;
            var neverReached = Ext("1", kind: "b.task");

            var (_, observations) = await RunWithExtensionsAsync(registry, () => ran = Ext("0"));
            var outcomes = RFiDGear.Infrastructure.ExtensionHost.TaskOutcomeMapper.Build(new object?[] { ran, neverReached }, observations);

            Assert.Equal(new[] { "ext:a.task", "ext:b.task" }, outcomes.Select(outcome => outcome.TaskTypeName));
            Assert.Equal(new bool?[] { true, null }, outcomes.Select(outcome => outcome.IsSuccess));
        }

        [Fact]
        public async Task TheOtherKindsOfTask_KeepTheNameOfTheirViewModel_InTheResultOfTheRun()
        {
            MifareUltralightSetupViewModel? ultralight = null;

            var (_, observations) = await RunWithExtensionsAsync(ExtensionTaskRegistry.Empty, () => ultralight = new MifareUltralightSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareUltralightTask.ReadData });
            var outcomes = RFiDGear.Infrastructure.ExtensionHost.TaskOutcomeMapper.Build(new object?[] { ultralight, null }, observations);

            Assert.Equal(new[] { nameof(MifareUltralightSetupViewModel), "Unknown" }, outcomes.Select(outcome => outcome.TaskTypeName));
        }

        [Fact]
        public async Task AServiceWithoutKinds_RunsATaskOfAnExtensionAsMissing_LikeAnExtensionThatIsNotInstalled()
        {
            ExtensionTaskViewModel? task = null;
            TaskExecutionResult? result = null;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var chip = new GenericChipModel(RunCardUid, CARD_TYPE.EM4102);
                var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip };

                using (ReaderDeviceScope.Use(reader))
                {
                    var handler = new ChipTaskHandlerModel();
                    task = Ext("0");
                    handler.TaskCollection.Add(task);
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

                    // The public constructor knows no kinds at all.
                    result = await new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), new StubDispatcherTimerAdapter())
                        .ExecuteOnceAsync(new TaskExecutionRequest { TaskHandler = handler, VariablesFromArgs = new Dictionary<string, string>(), Timeouts = TaskExecutionTimeouts.Default }, limit.Token);
                }
            });

            Assert.NotNull(result);
            Assert.Equal(ERROR.ProtocolConstraint, task!.CurrentTaskErrorLevel);
        }
    }
}
