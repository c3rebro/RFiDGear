using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Models;
using RFiDGear.Services.TaskExecution;
using RFiDGear.ViewModel.TaskSetupViewModels;
using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// Regression tests for the TransportError sentinel fix in TaskExecutionService.
    /// Uses TaskDescriptor-based requests (executor lambdas) to exercise RunTaskLoopAsync
    /// without requiring WPF ViewModels.
    /// </summary>
    [Collection("CommonTaskStatics")]
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is ExtensionTasks/TaskExecutionServiceExtensionTaskTests.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class TaskExecutionServiceTests
    {
        private static TaskExecutionService BuildService(ITaskExecutionLogger logger = null)
        {
            return new TaskExecutionService(
                new StubReaderDeviceProvider(),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter(),
                logger);
        }

        private static TaskExecutionRequest BuildRequest(IReadOnlyList<TaskDescriptor> descriptors)
        {
            return new TaskExecutionRequest
            {
                TaskDescriptors = descriptors,
                Timeouts = TaskExecutionTimeouts.Default
            };
        }

        [Fact]
        public async Task TransportError_TaskIsInvokedOnceAndLoopCompletes()
        {
            var invokeCount = 0;
            var task = new StubTaskModel { CurrentTaskIndex = "0" };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    invokeCount++;
                    task.CurrentTaskErrorLevel = ERROR.TransportError;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.Equal(1, invokeCount);
        }

        [Fact]
        public async Task TransportError_IsNotInvokedSecondTime()
        {
            var invokeCount = 0;
            var task = new StubTaskModel { CurrentTaskIndex = "0" };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    invokeCount++;
                    task.CurrentTaskErrorLevel = ERROR.TransportError;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.Equal(1, invokeCount);
        }

        [Fact]
        public async Task NoError_LoopAdvancesNormally()
        {
            var invokeCount = 0;
            var task = new StubTaskModel { CurrentTaskIndex = "0" };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    invokeCount++;
                    task.CurrentTaskErrorLevel = ERROR.NoError;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.Equal(1, invokeCount);
        }

        [Fact]
        public async Task TransportError_AttemptIsRecorded()
        {
            var task = new StubTaskModel { CurrentTaskIndex = "0" };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    task.CurrentTaskErrorLevel = ERROR.TransportError;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.Single(task.AttemptResults);
            Assert.Equal(ERROR.TransportError, task.AttemptResults[0].ErrorLevel);
        }

        [Fact]
        public async Task MultipleTasksWithTransportError_AllAdvance()
        {
            var invokeCounts = new int[3];
            var tasks = new[]
            {
                new StubTaskModel { CurrentTaskIndex = "0" },
                new StubTaskModel { CurrentTaskIndex = "1" },
                new StubTaskModel { CurrentTaskIndex = "2" }
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, tasks[0], ct => { invokeCounts[0]++; tasks[0].CurrentTaskErrorLevel = ERROR.TransportError; return Task.CompletedTask; }),
                new TaskDescriptor(1, tasks[1], ct => { invokeCounts[1]++; tasks[1].CurrentTaskErrorLevel = ERROR.TransportError; return Task.CompletedTask; }),
                new TaskDescriptor(2, tasks[2], ct => { invokeCounts[2]++; tasks[2].CurrentTaskErrorLevel = ERROR.NoError; return Task.CompletedTask; })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.Equal(1, invokeCounts[0]);
            Assert.Equal(1, invokeCounts[1]);
            Assert.Equal(1, invokeCounts[2]);
        }

        [Fact]
        public void ExecutionState_DefaultsToNotStarted()
        {
            var task = new StubTaskModel();
            Assert.Equal(TaskExecutionState.NotStarted, task.ExecutionState);
        }


        [Fact]
        public async Task StructuredLogs_EmitCorrelatedPerTaskOutcomesAndSummary()
        {
            var logger = new CapturingTaskExecutionLogger();
            TaskExecutionResult executionResult = null;
            var first = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "10",
                SelectedTaskType = "ReadData",
                SelectedTaskDescription = "Read verification data"
            };
            var second = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "11",
                SelectedTaskType = "WriteData",
                SelectedTaskDescription = "Write personalization data"
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, first, ct =>
                {
                    first.CurrentTaskErrorLevel = ERROR.NoError;
                    first.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, second, ct =>
                {
                    second.CurrentTaskErrorLevel = ERROR.TransportError;
                    second.IsTaskCompletedSuccessfully = false;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                executionResult = await BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors));
            });

            var outcomes = logger.Entries.Where(entry => entry.Stage == "Task.Outcome").ToList();
            Assert.Equal(2, outcomes.Count);

            var runIds = logger.Entries
                .Where(entry => entry.Stage.StartsWith("TaskLoop", StringComparison.Ordinal) || entry.Stage == "Task.Outcome")
                .Select(entry => GetStringProperty(entry.DetailsJson, "RunId"))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct()
                .ToList();

            Assert.Single(runIds);
            Assert.Equal("10", GetStringProperty(outcomes[0].DetailsJson, "TaskId"));
            Assert.Equal("ReadData", GetStringProperty(outcomes[0].DetailsJson, "TaskType"));
            Assert.Equal("Executed", GetStringProperty(outcomes[0].DetailsJson, "Decision"));
            Assert.Equal("Successful", GetStringProperty(outcomes[0].DetailsJson, "Outcome"));
            Assert.Equal("11", GetStringProperty(outcomes[1].DetailsJson, "TaskId"));
            Assert.Equal("Failed", GetStringProperty(outcomes[1].DetailsJson, "Outcome"));

            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(2, GetIntProperty(summary.DetailsJson, "Executed"));
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "Skipped"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "Failed"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "Successful"));
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "AcceptedFailures"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "UnhandledFailures"));
            Assert.Equal("Failure", GetStringProperty(summary.DetailsJson, "TerminalStatus"));

            Assert.NotNull(executionResult);
            Assert.Equal(TaskLoopTerminalStatus.Failure, executionResult.TerminalStatus);
            Assert.Equal(runIds[0], executionResult.RunId);
            Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Failure"));
            Assert.Empty(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Success"));
        }

        [Fact]
        public async Task StructuredLogs_RedactSecretsAndDoNotSerializeTaskKeyProperties()
        {
            const string secret = "00112233445566778899AABBCCDDEEFF";
            var logger = new CapturingTaskExecutionLogger();
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "20",
                SelectedTaskType = "WriteData",
                SelectedTaskDescription = "Key=" + secret + " payload=" + secret,
                DesfireAppKeyCurrent = secret
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    task.CurrentTaskErrorLevel = ERROR.NoError;
                    task.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors));
            });

            var outcome = Assert.Single(logger.Entries.Where(entry => entry.Stage == "Task.Outcome"));
            Assert.DoesNotContain(secret, outcome.DetailsJson);
            Assert.DoesNotContain(nameof(LoggingStubTaskModel.DesfireAppKeyCurrent), outcome.DetailsJson);
            Assert.Contains("REDACTED", outcome.DetailsJson);
        }

        [Fact]
        public async Task StructuredLogs_CorrelateKeyFreeFileSettingsComparisonWithRun()
        {
            var logger = new CapturingTaskExecutionLogger();
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "21",
                SelectedTaskType = "CheckFileSettings",
                FileNumberCurrentAsInt = 2,
                FileSizeCurrentAsInt = 16
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    // What the check finds while the task runs.
                    task.Details = new DesfireFileSettingsComparison
                    {
                        ApplicationId = 1,
                        FileNumber = 2,
                        ExpectedFileType = 0,
                        ActualFileType = 0,
                        ExpectedFileSize = 16,
                        ActualFileSize = 16,
                        ExpectedCommunicationMode = 3,
                        ActualCommunicationMode = 3,
                        ExpectedAccessRights0 = 0x10,
                        ActualAccessRights0 = 0x10,
                        ExpectedAccessRights1 = 0x32,
                        ActualAccessRights1 = 0x32,
                        Matches = true
                    }.ToLogValues();
                    task.CurrentTaskErrorLevel = ERROR.NoError;
                    task.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors));
            });

            var outcome = Assert.Single(logger.Entries.Where(entry => entry.Stage == "Task.Outcome"));
            using var document = JsonDocument.Parse(outcome.DetailsJson);
            var comparison = document.RootElement
                .GetProperty("IO")
                .GetProperty("FileSettingsComparison");

            Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("RunId").GetString()));
            Assert.True(comparison.GetProperty("Matches").GetBoolean());
            Assert.Equal(0x32, comparison.GetProperty("ActualAccessRights1").GetInt32());
            Assert.Equal(16, comparison.GetProperty("ActualFileSize").GetInt64());
            Assert.DoesNotContain("Key", comparison.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Payload", comparison.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void IoMetadata_AttachesTheDetailsOfATaskOnlyWhenItWasExecuted(bool taskExecuted, bool expectDetails)
        {
            // A skipped task has nothing from this run to report.
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "20",
                Details = new Dictionary<string, object> { ["Matches"] = true }
            };

            var metadata = TaskExecutionService.GetSafeIoMetadata(task, taskExecuted) as IDictionary<string, object>;

            Assert.Equal(expectDetails, metadata != null && metadata.ContainsKey("FileSettingsComparison"));
        }

        [Fact]
        public void IoMetadata_KeepsOnlyNumbersAndFlagsOfWhatATaskReports()
        {
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "20",
                Details = new Dictionary<string, object>
                {
                    ["Number"] = 7,
                    ["Large"] = 4294967295L,
                    ["Flag"] = true,
                    ["Text"] = "00112233445566778899AABBCCDDEEFF",
                    ["Object"] = new { Secret = "x" },
                    ["List"] = new[] { 1, 2 },
                    ["Nothing"] = null!
                }
            };

            var metadata = TaskExecutionService.GetSafeIoMetadata(task, taskExecuted: true) as IDictionary<string, object>;
            Assert.NotNull(metadata);
            var reported = (IDictionary<string, object>)metadata["FileSettingsComparison"];

            Assert.Equal(new[] { "Flag", "Large", "Number" }, reported.Keys.OrderBy(name => name));
        }

        [Fact]
        public async Task TheDetailsOfAnEarlierRun_AreClearedBeforeTheNextRunStarts()
        {
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "5",
                SelectedTaskType = "CheckFileSettings",
                Details = new Dictionary<string, object> { ["Matches"] = true }
            };
            var seenAtStart = new List<bool>();
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    seenAtStart.Add(task.Details != null);
                    task.Calls.Add("execute");
                    task.Details = new Dictionary<string, object> { ["Matches"] = false };
                    task.CurrentTaskErrorLevel = ERROR.NoError;
                    task.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
                await BuildService().ExecuteOnceAsync(BuildRequest(descriptors));
            });

            // What was left over from before the first run, and what the first run found, is gone when the next one starts.
            Assert.Equal(new[] { "clear", "execute", "clear", "execute" }, task.Calls);
            Assert.Equal(new[] { false, false }, seenAtStart);
        }

        [Fact]
        public async Task TheDetailsOfEveryTaskOfTheList_AreClearedWhenARunStarts()
        {
            // The second task is in the list of the project only: the run has no descriptor for it, so only the loop over
            // the list can clear it (the loop over the descriptors is the one the test above needs).
            var first = new LoggingStubTaskModel { CurrentTaskIndex = "0", Details = new Dictionary<string, object> { ["Matches"] = true } };
            var second = new LoggingStubTaskModel { CurrentTaskIndex = "1", Details = new Dictionary<string, object> { ["Matches"] = true } };
            var handler = new ChipTaskHandlerModel();
            handler.TaskCollection.Add(first);
            handler.TaskCollection.Add(second);
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, first, ct => Task.CompletedTask)
            };
            var request = BuildRequest(descriptors);
            request.TaskHandler = handler;
            request.RunSelectedOnly = true;
            request.SelectedSetupViewModel = first;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(request);
            });

            // Also the task that was not selected: its old result is not shown with the new run.
            Assert.Null(first.Details);
            Assert.Null(second.Details);
        }

        [Fact]
        public async Task StructuredLogs_RecordSanitizedTaskExceptionAndFailureSummary()
        {
            const string secret = "FFEEDDCCBBAA99887766554433221100";
            var logger = new CapturingTaskExecutionLogger();
            var task = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "30",
                SelectedTaskType = "AuthenticateApplication",
                SelectedTaskDescription = "Authentication check"
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct => throw new InvalidOperationException("Key=" + secret))
            };

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await StaTestRunner.RunOnStaThreadAsync(async () =>
                {
                    await BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors));
                });
            });

            var outcome = Assert.Single(logger.Entries.Where(entry => entry.Stage == "Task.Outcome"));
            Assert.DoesNotContain(secret, outcome.DetailsJson);
            Assert.Equal("InvalidOperationException", GetStringProperty(outcome.DetailsJson, "ExceptionType"));
            Assert.Contains("REDACTED", GetStringProperty(outcome.DetailsJson, "ExceptionMessage"));

            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "Executed"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "Failed"));
        }

        [Fact]
        public async Task StructuredLogs_EmitIntentionalFailuresWhenNegativeOutcomeIsConsumedByExecutedBranch()
        {
            var logger = new CapturingTaskExecutionLogger();
            TaskExecutionResult executionResult = null;
            var applicationCheck = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "10",
                SelectedTaskType = "AppExistCheck",
                SelectedTaskDescription = "Check whether application is absent"
            };
            var createApplication = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "20",
                SelectedTaskType = "CreateApplication",
                SelectedTaskDescription = "Create missing application",
                SelectedExecuteConditionTaskIndex = "10",
                SelectedExecuteConditionErrorLevel = ERROR.IsNotTrue
            };

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, applicationCheck, ct =>
                {
                    applicationCheck.CurrentTaskErrorLevel = ERROR.IsNotTrue;
                    applicationCheck.IsTaskCompletedSuccessfully = false;
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, createApplication, ct =>
                {
                    createApplication.CurrentTaskErrorLevel = ERROR.NoError;
                    createApplication.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                })
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                executionResult = await BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors));
            });

            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "Failed"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "AcceptedFailures"));
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "UnhandledFailures"));
            Assert.Equal("CompletedWithIntentionalFailures", GetStringProperty(summary.DetailsJson, "TerminalStatus"));

            Assert.NotNull(executionResult);
            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, executionResult.TerminalStatus);
            Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.CompletedWithIntentionalFailures"));
            Assert.Empty(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Failure"));
        }

        [Fact]
        public void TerminalEvaluator_FailsUnhandledWriteErrorWithConditionalFollowUpSkip()
        {
            var writeTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "50",
                CurrentTaskErrorLevel = ERROR.Unknown
            };
            var readTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "60",
                SelectedExecuteConditionTaskIndex = "50",
                SelectedExecuteConditionErrorLevel = ERROR.NoError
            };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "50", writeTask, "Executed", false, ERROR.Unknown),
                new TaskExecutionObservation(1, "60", readTask, "Skipped", null, ERROR.Empty, "ExecuteConditionNotMet")
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(1, result.UnhandledFailures);
            Assert.Equal(1, result.Skipped);
            Assert.Equal(0, result.InvalidSkips);
        }

        [Fact]
        public void TerminalEvaluator_FailsNonConditionalSkipWithoutTaskFailure()
        {
            var task = new LoggingStubTaskModel { CurrentTaskIndex = "10" };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "10", task, "Skipped", null, ERROR.Empty, "NotExecuted")
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(1, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(1, result.InvalidSkips);
        }

        [Fact]
        public void TerminalEvaluator_AcceptsNotTakenConditionalBranch()
        {
            var checkTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "10",
                CurrentTaskErrorLevel = ERROR.NoError
            };
            var createTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "20",
                SelectedExecuteConditionTaskIndex = "10",
                SelectedExecuteConditionErrorLevel = ERROR.IsNotTrue
            };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "10", checkTask, "Executed", true, ERROR.NoError),
                new TaskExecutionObservation(1, "20", createTask, "Skipped", null, ERROR.Empty, "ExecuteConditionNotMet")
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
            Assert.Equal(0, result.InvalidSkips);
        }

        // A task that is skipped because the task it depends on was itself skipped for its own condition: a chain of "if the
        // previous check said no" (one check for each generation of a chip), which ends at the first check that said yes.
        private static TaskExecutionObservation SkippedByCondition(int position, string id, string sourceId, ERROR expected, string reason = "ExecuteConditionNotMet") =>
            new TaskExecutionObservation(
                position,
                id,
                new LoggingStubTaskModel { CurrentTaskIndex = id, SelectedExecuteConditionTaskIndex = sourceId, SelectedExecuteConditionErrorLevel = expected },
                "Skipped",
                null,
                ERROR.Empty,
                reason);

        [Fact]
        public void TerminalEvaluator_AcceptsAChainOfConditionalSkips_BehindTheCheckThatSaidYes()
        {
            // Check 20 says no, check 21 says yes, so 22 (only if 21 says no) is skipped, and so is 23 (only if 22 says no): 22 never ran.
            var observations = new List<TaskExecutionObservation>
            {
                FailedTask(0, "20", "ChipIsOfType", ERROR.IsNotTrue),
                ExecutedOk(1, "21"),
                SkippedByCondition(2, "22", "21", ERROR.IsNotTrue),
                SkippedByCondition(3, "23", "22", ERROR.IsNotTrue)
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(4, observations);

            Assert.Equal(0, result.InvalidSkips);
            Assert.Equal(2, result.Skipped);
            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_FailsAChainOfSkips_WhoseFirstLinkShouldHaveRun()
        {
            // 21 said no, so 22 had to run; it did not, and 23 behind it is no better.
            var observations = new List<TaskExecutionObservation>
            {
                FailedTask(0, "21", "ChipIsOfType", ERROR.IsNotTrue),
                SkippedByCondition(1, "22", "21", ERROR.IsNotTrue),
                SkippedByCondition(2, "23", "22", ERROR.IsNotTrue)
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(3, observations);

            Assert.Equal(2, result.InvalidSkips);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_FailsAChainOfSkips_WhoseFirstLinkWasSkippedForNoCondition()
        {
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "22", new LoggingStubTaskModel { CurrentTaskIndex = "22" }, "Skipped", null, ERROR.Empty, "NotExecuted"),
                SkippedByCondition(1, "23", "22", ERROR.IsNotTrue)
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(2, result.InvalidSkips);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_FailsASkip_WhoseSourceTaskWasNeverSeen()
        {
            var observations = new List<TaskExecutionObservation> { SkippedByCondition(0, "23", "22", ERROR.IsNotTrue) };

            var result = TaskLoopTerminalEvaluator.Evaluate(1, observations);

            Assert.Equal(1, result.InvalidSkips);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_EndsAtALoopOfConditions_AndFailsIt()
        {
            // Two skipped tasks that each wait for the other can never have run, and the evaluation ends.
            var observations = new List<TaskExecutionObservation>
            {
                SkippedByCondition(0, "22", "23", ERROR.IsNotTrue),
                SkippedByCondition(1, "23", "22", ERROR.IsNotTrue)
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(2, result.InvalidSkips);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_FailsATaskThatWaitsForItself()
        {
            var observations = new List<TaskExecutionObservation> { SkippedByCondition(0, "23", "23", ERROR.IsNotTrue) };

            var result = TaskLoopTerminalEvaluator.Evaluate(1, observations);

            Assert.Equal(1, result.InvalidSkips);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public void TerminalEvaluator_AcceptsFailureHandledByExplicitErrorRoute()
        {
            var failedTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "10",
                CurrentTaskErrorLevel = ERROR.TransportError
            };
            var recoveryTask = new LoggingStubTaskModel
            {
                CurrentTaskIndex = "90",
                CurrentTaskErrorLevel = ERROR.NoError
            };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "10", failedTask, "Executed", false, ERROR.TransportError),
                new TaskExecutionObservation(1, "90", recoveryTask, "Executed", true, ERROR.NoError)
            };
            var errorRouting = new Dictionary<ERROR, string>
            {
                [ERROR.TransportError] = "90"
            };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations, errorRouting);

            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
            Assert.Equal(1, result.AcceptedFailures);
            Assert.Equal(0, result.UnhandledFailures);
        }

        // ── tasks the loop never got to ──

        private static TaskExecutionObservation ExecutedOk(int position, string id) =>
            new TaskExecutionObservation(
                position, id, new LoggingStubTaskModel { CurrentTaskIndex = id, CurrentTaskErrorLevel = ERROR.NoError },
                "Executed", true, ERROR.NoError);

        // ── the answer "no" of a check is not a failure ──

        private static TaskExecutionObservation FailedTask(int position, string id, string type, ERROR error) =>
            new TaskExecutionObservation(
                position, id, new LoggingStubTaskModel { CurrentTaskIndex = id, CurrentTaskErrorLevel = error, SelectedTaskType = type },
                "Executed", false, error);

        [Theory]
        [InlineData(ERROR.IsNotTrue)]
        [InlineData(ERROR.IsNotFalse)]
        public void TerminalEvaluator_AcceptsTheNoOfACheck_WithoutAHandler(ERROR answer)
        {
            // A check that says "no" is its result; nothing has to be conditioned on it.
            var observations = new List<TaskExecutionObservation> { FailedTask(0, "10", "ChipIsOfType", answer), ExecutedOk(1, "11") };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
            Assert.Equal(1, result.AcceptedFailures);
            Assert.Equal(0, result.UnhandledFailures);
        }

        [Theory]
        [InlineData(ERROR.IsNotTrue)]
        [InlineData(ERROR.IsNotFalse)]
        public void TerminalEvaluator_FailsAProgramThatDidNotStart_EvenWithTheCodeOfACheck(ERROR answer)
        {
            // A missing batch file reports IsNotTrue as well, and that is a failed run.
            var observations = new List<TaskExecutionObservation> { FailedTask(0, "10", "ExecuteProgram", answer), ExecutedOk(1, "11") };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(0, result.AcceptedFailures);
            Assert.Equal(1, result.UnhandledFailures);
        }

        [Fact]
        public void TerminalEvaluator_StillFailsACheckThatFailedForARealReason()
        {
            var observations = new List<TaskExecutionObservation> { FailedTask(0, "10", "ChipIsOfType", ERROR.TransportError), ExecutedOk(1, "11") };

            var result = TaskLoopTerminalEvaluator.Evaluate(2, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(1, result.UnhandledFailures);
        }

        [Fact]
        public void TerminalEvaluator_FailsAnAnswerOfNo_WhenTheRunDidNotGetToItsEnd()
        {
            // The answer is fine; the run that stopped after it is not.
            var observations = new List<TaskExecutionObservation> { FailedTask(0, "10", "ChipIsOfType", ERROR.IsNotTrue) };

            var result = TaskLoopTerminalEvaluator.Evaluate(3, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(2, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_FailsWhenTasksRemainAfterTheLastReachedTask()
        {
            // The task that ran was fine. The run still must not read as a success: two tasks never started.
            var observations = new List<TaskExecutionObservation> { ExecutedOk(0, "10") };

            var result = TaskLoopTerminalEvaluator.Evaluate(3, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(2, result.NotReached);
            Assert.Equal(0, result.Failed);
            Assert.Equal(0, result.UnhandledFailures);
            Assert.Equal(0, result.Unknown);
            Assert.Equal(0, result.InvalidSkips);
        }

        [Fact]
        public void TerminalEvaluator_FailsWhenOnlyTheLastTaskIsMissing()
        {
            var observations = new List<TaskExecutionObservation> { ExecutedOk(0, "10"), ExecutedOk(1, "11") };

            var result = TaskLoopTerminalEvaluator.Evaluate(3, observations);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(1, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_CountsEveryTaskAsNotReachedWhenNothingWasObserved()
        {
            var result = TaskLoopTerminalEvaluator.Evaluate(4, new List<TaskExecutionObservation>());

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(4, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_SucceedsWhenEveryTaskWasReached()
        {
            var observations = new List<TaskExecutionObservation> { ExecutedOk(0, "10"), ExecutedOk(1, "11"), ExecutedOk(2, "12") };

            var result = TaskLoopTerminalEvaluator.Evaluate(3, observations);

            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
            Assert.Equal(0, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_IgnoresTasksThatErrorRoutingJumpedOver()
        {
            // Task 0 fails with AuthFailure and the route sends the run to "90" (position 3), skipping 1 and 2 on
            // purpose. Positions 1 and 2 lie before a task the run did reach, so they are not "left behind".
            var failedTask = new LoggingStubTaskModel { CurrentTaskIndex = "10", CurrentTaskErrorLevel = ERROR.AuthFailure };
            var recovery = new LoggingStubTaskModel { CurrentTaskIndex = "90", CurrentTaskErrorLevel = ERROR.NoError };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "10", failedTask, "Executed", false, ERROR.AuthFailure),
                new TaskExecutionObservation(3, "90", recovery, "Executed", true, ERROR.NoError)
            };
            var errorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "90" };

            var result = TaskLoopTerminalEvaluator.Evaluate(4, observations, errorRouting);

            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
            Assert.Equal(0, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_FailsWhenTasksRemainAfterARoutingTarget()
        {
            // Same jump, but the run then stopped before the last task: the tail is still left behind.
            var failedTask = new LoggingStubTaskModel { CurrentTaskIndex = "10", CurrentTaskErrorLevel = ERROR.AuthFailure };
            var recovery = new LoggingStubTaskModel { CurrentTaskIndex = "90", CurrentTaskErrorLevel = ERROR.NoError };
            var observations = new List<TaskExecutionObservation>
            {
                new TaskExecutionObservation(0, "10", failedTask, "Executed", false, ERROR.AuthFailure),
                new TaskExecutionObservation(2, "90", recovery, "Executed", true, ERROR.NoError)
            };
            var errorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "90" };

            var result = TaskLoopTerminalEvaluator.Evaluate(5, observations, errorRouting);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(2, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_SelectedTaskOnly_DoesNotExpectTheOtherTasks()
        {
            var observations = new List<TaskExecutionObservation> { ExecutedOk(2, "12") };

            var result = TaskLoopTerminalEvaluator.Evaluate(5, observations, selectedTaskOnly: true);

            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
            Assert.Equal(0, result.NotReached);
        }

        [Fact]
        public void TerminalEvaluator_SelectedTaskOnly_StillFailsWhenNothingRan()
        {
            var result = TaskLoopTerminalEvaluator.Evaluate(5, new List<TaskExecutionObservation>(), selectedTaskOnly: true);

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public async Task ErrorRoutingJumpingOverATask_InARealRun_DoesNotMakeItAFailure()
        {
            var failing = new StubTaskModel { CurrentTaskIndex = "10" };
            var jumpedOver = new StubTaskModel { CurrentTaskIndex = "20" };
            var recovery = new StubTaskModel { CurrentTaskIndex = "90" };
            var jumpedOverRan = 0;
            var observations = new List<TaskExecutionObservation>();
            var logger = new CapturingTaskExecutionLogger();

            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, failing, ct =>
                {
                    failing.CurrentTaskErrorLevel = ERROR.AuthFailure;
                    failing.IsTaskCompletedSuccessfully = false;
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, jumpedOver, ct => { jumpedOverRan++; return Task.CompletedTask; }),
                new TaskDescriptor(2, recovery, ct =>
                {
                    recovery.CurrentTaskErrorLevel = ERROR.NoError;
                    recovery.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                })
            };
            var request = BuildRequest(descriptors);
            request.ErrorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "90" };
            request.Observations = observations;

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await BuildService(logger).ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(0, jumpedOverRan);
            Assert.Equal(new[] { 0, 2 }, observations.Select(o => o.TaskPosition));
            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "NotReached"));
        }

        [Fact]
        public async Task ARunThatEndsBeforeItsLastTask_InARealRun_ReturnsFailureAndLogsTheUnreachedTail()
        {
            // The Release watchdog that ends a run early is compiled out of this build, so an error-routing target
            // outside the task list stands in for it: the loop leaves the list after the first task and never
            // returns to the other two. Every task that ran succeeded, so only the unreached tail can fail the run.
            var first = new StubTaskModel { CurrentTaskIndex = "10" };
            var second = new StubTaskModel { CurrentTaskIndex = "11" };
            var outsideTheList = new StubTaskModel { CurrentTaskIndex = "90" };
            var logger = new CapturingTaskExecutionLogger();
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, first, ct =>
                {
                    first.CurrentTaskErrorLevel = ERROR.ProtocolConstraint;   // routed
                    first.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, second, ct => Task.CompletedTask),
                new TaskDescriptor(7, outsideTheList, ct => Task.CompletedTask), // Index 7 is past the end of the list
            };
            var request = BuildRequest(descriptors);
            request.ErrorRouting = new Dictionary<ERROR, string> { [ERROR.ProtocolConstraint] = "90" };

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await BuildService(logger).ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(2, GetIntProperty(summary.DetailsJson, "NotReached"));
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "UnhandledFailures"));
        }

        [Fact]
        public async Task ARunTheWatchdogGaveUp_EndsAsFailureInsteadOfFaulting()
        {
            // The watchdog fires while the second task is still busy; the task then returns. The loop must stop
            // cleanly: no fault, the stalled task recorded as failed, the third task never started.
            var logger = new CapturingTaskExecutionLogger();
            var observations = new List<TaskExecutionObservation>();
            var service = BuildService(logger);
            var tasks = new[]
            {
                new StubTaskModel { CurrentTaskIndex = "10" },
                new StubTaskModel { CurrentTaskIndex = "11" },
                new StubTaskModel { CurrentTaskIndex = "12" }
            };
            var thirdRan = 0;
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, tasks[0], ct => { tasks[0].IsTaskCompletedSuccessfully = true; return Task.CompletedTask; }),
                new TaskDescriptor(1, tasks[1], ct =>
                {
                    service.AbandonRun();
                    tasks[1].IsTaskCompletedSuccessfully = true;   // reports success when it finally returns
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(2, tasks[2], ct => { thirdRan++; return Task.CompletedTask; })
            };
            var request = BuildRequest(descriptors);
            request.Observations = observations;

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await service.ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(0, thirdRan);
            Assert.Equal(2, service.CurrentTaskIndex);   // the stalled task's own increment, no sentinel
            Assert.Equal(new[] { 0, 1 }, observations.Select(o => o.TaskPosition));
            Assert.False(observations[1].WasSuccessful);
            Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Abandoned"));
        }

        [Fact]
        public async Task ErrorRoutingAfterTheWatchdogGaveUp_DoesNotReviveTheLoop()
        {
            var failing = new StubTaskModel { CurrentTaskIndex = "10" };
            var recovery = new StubTaskModel { CurrentTaskIndex = "90" };
            var recoveryRan = 0;
            var service = BuildService();
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, failing, ct =>
                {
                    service.AbandonRun();
                    failing.CurrentTaskErrorLevel = ERROR.AuthFailure;   // would be routed to the recovery task
                    failing.IsTaskCompletedSuccessfully = false;
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, new StubTaskModel { CurrentTaskIndex = "11" }, ct => Task.CompletedTask),
                new TaskDescriptor(2, recovery, ct => { recoveryRan++; return Task.CompletedTask; })
            };
            var request = BuildRequest(descriptors);
            request.ErrorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "90" };

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await service.ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(0, recoveryRan);
            Assert.Equal(1, service.CurrentTaskIndex);   // only the task's own increment, not moved by routing
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public async Task AWatchdogThatFiresDuringThePauseBetweenTasks_StartsNoFurtherTask()
        {
            // The pause between two tasks is where the loop waits with no task running. The watchdog of the task before
            // can fire there, and the next task is a new card operation: it must not start once the run is given up.
            var logger = new CapturingTaskExecutionLogger();
            var service = BuildService(logger);
            var first = new StubTaskModel { CurrentTaskIndex = "10" };
            var secondRan = 0;
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, first, ct =>
                {
                    first.IsTaskCompletedSuccessfully = true;

                    // Queued on the dispatcher, so it runs as soon as the loop waits for the pause.
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(service.AbandonRun));
                    return Task.CompletedTask;
                }),
                new TaskDescriptor(1, new StubTaskModel { CurrentTaskIndex = "11" }, ct => { secondRan++; return Task.CompletedTask; })
            };
            var request = BuildRequest(descriptors);
            var observations = new List<TaskExecutionObservation>();
            request.Observations = observations;

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await service.ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(0, secondRan);

            // AbandonRun marked the task the watchdog was timing as failed, though it had finished; what the loop recorded
            // for it and what the summary counts say the same. The task ran once, so the caller's list still has one
            // entry for it (a second one would give a two-task run three outcomes) and that entry is the corrected one.
            var recorded = Assert.Single(observations);
            Assert.Equal(0, recorded.TaskPosition);
            Assert.False(recorded.WasSuccessful);
            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "UnhandledFailures"));
            Assert.True(result.Abandoned);
            Assert.Equal(1, service.CurrentTaskIndex);   // the task that never started was not reached
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);

            // The event names the task the watchdog was timing, not the one that never started.
            var abandoned = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Abandoned"));
            Assert.Equal(0, GetIntProperty(abandoned.DetailsJson, "TaskPosition"));
        }

        [Fact]
        public async Task ATaskTheLoopOnlyStepsOverAfterABackwardJump_KeepsItsOutcome()
        {
            // A task of the list that is done is not done again when a jump back passes it: the loop steps over it. That
            // is bookkeeping and no skip, so it must not replace what the task really did with a "Skipped" entry.
            var (observations, attempts) = await RunWithAJumpBackToTheFirstTaskAsync(
                new FakeAppSettingsProvider(),
                () => new CommonTaskViewModel
                {
                    SelectedTaskType = TaskType_CommonTask.ExecuteProgram,
                    CurrentTaskIndex = "0",
                    ProgramToExecute = "no program here"
                });

            Assert.Equal(2, attempts);
            Assert.DoesNotContain(observations, observation => observation.Decision == "Skipped");
            Assert.Equal(new[] { 0, 1, 1 }, observations.Select(observation => observation.TaskPosition));
        }

        [Fact]
        public async Task AChipCheckTheLoopOnlyStepsOverAfterABackwardJump_KeepsItsOutcome()
        {
            // The chip checks do not mark a task as done by its state but by its error level, so the state cannot tell the
            // loop that a visit after a jump back only steps over such a task. The outcome must stand all the same.
            var chip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102);
            var (observations, attempts) = await RunWithAJumpBackToTheFirstTaskAsync(
                new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip },
                () => new GenericChipTaskViewModel
                {
                    SelectedTaskType = TaskType_GenericChipTask.ChipIsOfType,
                    SelectedChipType = CARD_TYPE.EM4102,
                    CurrentTaskIndex = "0"
                });

            Assert.Equal(2, attempts);
            Assert.DoesNotContain(observations, observation => observation.Decision == "Skipped");
            Assert.Equal(new[] { 0, 1, 1 }, observations.Select(observation => observation.TaskPosition));
        }

        // A task of a kind that no handler of the loop runs used to leave the loop on its position for ever (#216): nothing
        // ran, the index did not move, and the watchdog is restarted on every pass. The run ends with an error instead.
        [Fact]
        public async Task ATaskOfAKindNoHandlerRuns_EndsTheRunWithAnErrorInsteadOfHanging()
        {
            var failure = await RunProjectOfOneTaskAsync(() => new StubTaskModel { CurrentTaskIndex = "0" });

            var unsupported = Assert.IsType<NotSupportedException>(failure);
            Assert.Contains(nameof(StubTaskModel), unsupported.Message);
        }

        // The Ultralight task kind is run by the loop like the others. The reader of this test has no page operations: the task
        // ends as a failed one with ProtocolConstraint ("not possible here"), and the run ends with a result, not with an error.
        [Fact]
        public async Task AnUltralightTask_IsRunByTheLoop_AndEndsAsAFailedTaskWithProtocolConstraint()
        {
            MifareUltralightSetupViewModel task = null;

            var (result, observations) = await RunProjectAsync(() => task = new MifareUltralightSetupViewModel
            {
                CurrentTaskIndex = "0",
                SelectedTaskType = TaskType_MifareUltralightTask.ReadData
            });

            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            Assert.Equal(ERROR.ProtocolConstraint, task.CurrentTaskErrorLevel);
            Assert.False(task.IsTaskCompletedSuccessfully);
            Assert.Single(task.AttemptResults);

            var observation = Assert.Single(observations);
            Assert.Equal("Executed", observation.Decision);
            Assert.Equal(0, observation.TaskPosition);
        }

        [Fact]
        public async Task AnUltralightTask_FollowsItsExecuteCondition_LikeTheOtherKinds()
        {
            var tasks = new List<MifareUltralightSetupViewModel>();

            var (_, observations) = await RunProjectAsync(
                () => Added(tasks, new MifareUltralightSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareUltralightTask.ReadData }),

                // Runs: the task before ended with ProtocolConstraint.
                () => Added(tasks, new MifareUltralightSetupViewModel
                {
                    CurrentTaskIndex = "1",
                    SelectedTaskType = TaskType_MifareUltralightTask.WriteData,
                    SelectedExecuteConditionErrorLevel = ERROR.ProtocolConstraint,
                    SelectedExecuteConditionTaskIndex = "0"
                }),

                // Does not run: the first task did not end with AuthFailure.
                () => Added(tasks, new MifareUltralightSetupViewModel
                {
                    CurrentTaskIndex = "2",
                    SelectedTaskType = TaskType_MifareUltralightTask.WriteData,
                    SelectedExecuteConditionErrorLevel = ERROR.AuthFailure,
                    SelectedExecuteConditionTaskIndex = "0"
                }));

            Assert.Equal(new[] { "Executed", "Executed", "Skipped" }, observations.OrderBy(observation => observation.TaskPosition).Select(observation => observation.Decision));
            Assert.Single(tasks[0].AttemptResults);
            Assert.Single(tasks[1].AttemptResults);
            Assert.Empty(tasks[2].AttemptResults);
        }

        // ── the top node of the chip tree shows how the run ended ──
        // The node was yellow while a run was on it and then lost its colour: the green and the red that the window is built
        // for never came, because nothing ever set the result. The card of these runs has the UID 0123456789.

        // Runs a project on the card with one node of the tree for the UID that is given (the window selects the node of the card
        // when it syncs the selection). The flag that the node had before the run, and a token that may already be cancelled, are
        // the other things a case needs to set. Returns the node, and the error that ended the run when there was one.
        private static Task<(RFiDGear.ViewModel.RFiDChipParentLayerViewModel Node, Exception Failure)> RunWithATopNodeAsync(
            string nodeUid, bool? flagBeforeTheRun, bool tokenIsCancelled, params Func<object>[] createTasks) =>
            RunWithATopNodeAsync(nodeUid, flagBeforeTheRun, tokenIsCancelled, null, createTasks);

        // The same with a hook that is called as each task starts, with the node of the run and a node of another card that the tree holds as
        // well: it stands for the person who clicks on another card while the run is on.
        private static async Task<(RFiDGear.ViewModel.RFiDChipParentLayerViewModel Node, Exception Failure)> RunWithATopNodeAsync(
            string nodeUid, bool? flagBeforeTheRun, bool tokenIsCancelled,
            Action<RFiDGear.ViewModel.RFiDChipParentLayerViewModel, RFiDGear.ViewModel.RFiDChipParentLayerViewModel, CancellationTokenSource> whileTheRunIsOn,
            params Func<object>[] createTasks)
        {
            RFiDGear.ViewModel.RFiDChipParentLayerViewModel node = null;
            Exception failure = null;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var chip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102);
                var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip };

                node = new RFiDGear.ViewModel.RFiDChipParentLayerViewModel(
                    new RFiDGear.Models.GenericChipModel(nodeUid, CARD_TYPE.EM4102),
                    new ObservableCollection<RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces.IDialogViewModel>(),
                    false)
                {
                    IsProgrammingCompletedSuccessfully = flagBeforeTheRun,
                    IsSelected = tokenIsCancelled
                };

                var otherNode = new RFiDGear.ViewModel.RFiDChipParentLayerViewModel(
                    new RFiDGear.Models.GenericChipModel("FFFFFFFFFF", CARD_TYPE.EM4102),
                    new ObservableCollection<RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces.IDialogViewModel>(),
                    false);

                using (ReaderDeviceScope.Use(reader))
                {
                    var handler = new ChipTaskHandlerModel();

                    foreach (var create in createTasks)
                    {
                        handler.TaskCollection.Add(create());
                    }

                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));

                    var request = new TaskExecutionRequest
                    {
                        TaskHandler = handler,
                        TreeViewParentNodes = new ObservableCollection<RFiDGear.ViewModel.RFiDChipParentLayerViewModel> { node, otherNode },
                        VariablesFromArgs = new Dictionary<string, string>(),
                        Timeouts = TaskExecutionTimeouts.Default,
                        UpdateSelectedSetupViewModel = _ => whileTheRunIsOn?.Invoke(node, otherNode, limit)
                    };

                    if (tokenIsCancelled)
                    {
                        limit.Cancel();
                    }

                    try
                    {
                        await new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), new StubDispatcherTimerAdapter())
                            .ExecuteOnceAsync(request, limit.Token);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }
            });

            return (node, failure);
        }

        [Fact]
        public async Task TheTopNode_IsGreenAfterARunThatSucceeded()
        {
            var (node, failure) = await RunWithATopNodeAsync("0123456789", null, false, () => CheckUid("0", "0123456789"));

            Assert.Null(failure);
            Assert.True(node.IsProgrammingCompletedSuccessfully);
            Assert.Null(node.IsBeingProgrammed);
        }

        [Fact]
        public async Task TheTopNode_IsGreenAfterARunWhoseFailuresWereMeant()
        {
            // The check answers no, as a question; the run ends as "completed with intentional failures".
            var (node, failure) = await RunWithATopNodeAsync("0123456789", null, false, () => CheckUid("0", "ABCDEF0123"));

            Assert.Null(failure);
            Assert.True(node.IsProgrammingCompletedSuccessfully);
        }

        [Fact]
        public async Task TheTopNode_IsRedAfterARunThatFailed()
        {
            // No reader of this test has page operations: the task ends as a failed one that no task of the project handles.
            var (node, failure) = await RunWithATopNodeAsync(
                "0123456789", null, false, () => new MifareUltralightSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareUltralightTask.ReadData });

            Assert.Null(failure);
            Assert.False(node.IsProgrammingCompletedSuccessfully);
            Assert.Null(node.IsBeingProgrammed);
        }

        [Fact]
        public async Task TheTopNode_IsRedAfterARunThatEndedOnAnError()
        {
            var (node, failure) = await RunWithATopNodeAsync("0123456789", null, false, () => new StubTaskModel { CurrentTaskIndex = "0" });

            Assert.IsType<NotSupportedException>(failure);
            Assert.False(node.IsProgrammingCompletedSuccessfully);
            Assert.Null(node.IsBeingProgrammed);
        }

        [Fact]
        public async Task TheVerdict_GoesToTheNodeOfTheCardOfTheRun_WhateverTheSelectionOfTheTreeIsWhenItEnds()
        {
            RFiDGear.ViewModel.RFiDChipParentLayerViewModel other = null;

            var (node, failure) = await RunWithATopNodeAsync(
                "0123456789", null, false,
                (programmed, another, _) =>
                {
                    // The person clicks on another card while the run is on.
                    other = another;
                    programmed.IsSelected = false;
                    another.IsSelected = true;
                },
                () => CheckUid("0", "0123456789"));

            Assert.Null(failure);
            Assert.True(node.IsProgrammingCompletedSuccessfully);
            Assert.Null(node.IsBeingProgrammed);
            Assert.Null(other.IsProgrammingCompletedSuccessfully);
            Assert.Null(other.IsBeingProgrammed);
        }

        [Fact]
        public async Task ARunThatIsCancelledWhileItIsOn_ClearsBothFlags_AndGivesNoVerdict()
        {
            // The token is cancelled when the first task starts, after the node was marked as being programmed.
            var (node, failure) = await RunWithATopNodeAsync(
                "0123456789", null, false,
                (programmed, _, limit) =>
                {
                    Assert.True(programmed.IsBeingProgrammed);
                    limit.Cancel();
                },
                () => CheckUid("0", "0123456789"),
                () => CheckUid("1", "0123456789"));

            // The run may end on the cancellation or after the task it was on; either way the node is no longer yellow and has no verdict.
            Assert.True(failure == null || failure is OperationCanceledException);
            Assert.Null(node.IsBeingProgrammed);
            Assert.Null(node.IsProgrammingCompletedSuccessfully);
        }

        [Fact]
        public async Task ARunThatWasCancelled_LeavesTheTopNodeWithoutAVerdict()
        {
            var (node, failure) = await RunWithATopNodeAsync("0123456789", true, true, () => CheckUid("0", "0123456789"));

            Assert.IsAssignableFrom<OperationCanceledException>(failure);
            Assert.Null(node.IsProgrammingCompletedSuccessfully);
            Assert.Null(node.IsBeingProgrammed);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ANewRun_ClearsTheColourOfTheRunBefore_OnEveryNode(bool before)
        {
            // The node is of another card: this run never selects it, so only the start of the run can clear what the run before left.
            var (node, failure) = await RunWithATopNodeAsync("ABCDEF0123", before, false, () => CheckUid("0", "0123456789"));

            Assert.Null(failure);
            Assert.Null(node.IsProgrammingCompletedSuccessfully);
        }

        // ── Check UID ──
        // A task of the type Check UID was saved by the dialog and never run by the loop: nothing ran, the index did not move.
        // The card of these runs has the UID 0123456789.

        private static GenericChipTaskViewModel CheckUid(string index, string expected) => new GenericChipTaskViewModel
        {
            CurrentTaskIndex = index,
            SelectedTaskType = TaskType_GenericChipTask.CheckUID,
            SelectedUIDOfChip = expected
        };

        // Stands for a task that writes: it runs only when the check before it ended with the given error level, and it has
        // an error level of its own once it has run.
        private static GenericChipTaskViewModel TaskAfterTheCheck(string index, ERROR condition) => new GenericChipTaskViewModel
        {
            CurrentTaskIndex = index,
            SelectedTaskType = TaskType_GenericChipTask.ChipIsOfType,
            SelectedChipType = CARD_TYPE.EM4102,
            SelectedExecuteConditionTaskIndex = "0",
            SelectedExecuteConditionErrorLevel = condition
        };

        [Fact]
        public async Task ACheckUidTaskWithATypedUid_IsRunByTheLoop_AndPassesForTheCardOnTheReader()
        {
            var (result, observations) = await RunProjectAsync(() => CheckUid("0", "0123456789"));

            var observation = Assert.Single(observations);
            Assert.Equal("Executed", observation.Decision);
            Assert.Equal(ERROR.NoError, observation.ErrorLevel);
            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
        }

        [Fact]
        public async Task ACheckUidTaskWithATypedUidOfAnotherCard_AnswersNo_LikeTheOtherChecks()
        {
            var (result, observations) = await RunProjectAsync(() => CheckUid("0", "ABCDEF0123"));

            // The answer of a question, as before: a logic answer that a project may branch on.
            Assert.Equal(ERROR.IsNotTrue, Assert.Single(observations).ErrorLevel);
            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, result.TerminalStatus);
        }

        [Theory]
        [InlineData("0123456789")]
        [InlineData("  0123456789\r\n")]
        public async Task ACheckUidTaskThatNamesAVariable_PassesForTheUidTheCallerExpects(string expected)
        {
            var tasks = new List<GenericChipTaskViewModel>();

            var (result, observations) = await RunProjectAsync(
                new Dictionary<string, string> { ["$EXPECTEDUID"] = expected },
                () => Added(tasks, CheckUid("0", "$EXPECTEDUID")),
                () => Added(tasks, TaskAfterTheCheck("1", ERROR.NoError)));

            Assert.Equal(new[] { "Executed", "Executed" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(ERROR.NoError, tasks[0].CurrentTaskErrorLevel);
            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
        }

        [Theory]
        [InlineData(null)]                 // nothing was named
        [InlineData("")]                   // an empty value
        [InlineData("   ")]
        [InlineData("ABCDEF0123")]         // another card
        [InlineData("$EXPECTEDUID")]       // the placeholder itself is no UID
        public async Task ACardThatWasNotExpected_ErrorsOut_NothingThatDependsOnTheCheckRuns_AndTheRunFails(string expected)
        {
            var tasks = new List<GenericChipTaskViewModel>();
            var variables = expected == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["$EXPECTEDUID"] = expected };

            var (result, observations) = await RunProjectAsync(
                variables,
                () => Added(tasks, CheckUid("0", "$EXPECTEDUID")),
                () => Added(tasks, TaskAfterTheCheck("1", ERROR.NoError)));

            // The check is a refusal, which no run counts as an answer the project asked for: the run has failed.
            Assert.Equal(ERROR.CardNotExpected, tasks[0].CurrentTaskErrorLevel);
            Assert.Equal(new[] { "Executed", "Skipped" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(ERROR.Empty, tasks[1].CurrentTaskErrorLevel);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        [Fact]
        public async Task ABranchWrittenForAnotherCard_IsNotTakenForACardThatWasNotExpected()
        {
            var tasks = new List<GenericChipTaskViewModel>();

            var (_, observations) = await RunProjectAsync(
                () => Added(tasks, CheckUid("0", "$EXPECTEDUID")),
                () => Added(tasks, TaskAfterTheCheck("1", ERROR.IsNotTrue)));

            // The same branch is taken for a typed UID that is another card's: the answer "no". A refusal is not that answer.
            Assert.Equal(new[] { "Executed", "Skipped" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(ERROR.Empty, tasks[1].CurrentTaskErrorLevel);
        }

        [Fact]
        public async Task TheVariablesOfARun_AreNotLeftOnTheTask_WhenTheRunIsOver()
        {
            var tasks = new List<GenericChipTaskViewModel>();

            await RunProjectAsync(
                new Dictionary<string, string> { ["$EXPECTEDUID"] = "0123456789" },
                () => Added(tasks, CheckUid("0", "$EXPECTEDUID")));

            Assert.Null(tasks[0].Args);
        }

        [Fact]
        public async Task ARejectionBranchThatRuns_DoesNotMakeARefusalAnAcceptedFailure_ButItDoesForTheAnswerNo()
        {
            // The handler of a task that answered "no" is what makes that answer one the project asked for. A card that was not
            // expected is a refusal: whatever the project does afterwards, the run has failed.
            var refused = await RunProjectAsync(
                () => CheckUid("0", "$EXPECTEDUID"),
                () => TaskAfterTheCheck("1", ERROR.CardNotExpected));
            var answered = await RunProjectAsync(
                () => CheckUid("0", "ABCDEF0123"),
                () => TaskAfterTheCheck("1", ERROR.IsNotTrue));

            Assert.Equal(new[] { "Executed", "Executed" }, refused.Observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(TaskLoopTerminalStatus.Failure, refused.Result.TerminalStatus);
            Assert.Equal(new[] { "Executed", "Executed" }, answered.Observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(TaskLoopTerminalStatus.CompletedWithIntentionalFailures, answered.Result.TerminalStatus);
        }

        [Fact]
        public async Task AReadThatFailedAndLeftTheChipOfAnEarlierCard_IsNotTheCardOfTheRun()
        {
            // A PC/SC reader keeps the chip of the earlier card when a read fails. The UID the caller named is that old card's: the
            // run's own read found no card, so nothing matches, and nothing that depends on the check runs.
            var tasks = new List<GenericChipTaskViewModel>();

            var (result, observations) = await RunProjectAsync(
                new Dictionary<string, string> { ["$EXPECTEDUID"] = "0123456789" },
                reader =>
                {
                    reader.Pcsc = true;
                    reader.Card = null;
                    reader.Script(ERROR.TransportError);
                },
                () => Added(tasks, CheckUid("0", "$EXPECTEDUID")),
                () => Added(tasks, TaskAfterTheCheck("1", ERROR.NoError)));

            Assert.Equal(ERROR.CardNotExpected, tasks[0].CurrentTaskErrorLevel);
            Assert.Equal(new[] { "Executed", "Skipped" }, observations.OrderBy(o => o.TaskPosition).Select(o => o.Decision));
            Assert.Equal(ERROR.Empty, tasks[1].CurrentTaskErrorLevel);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
        }

        // ── a common task names the card of this run ──
        // A program task or a report names the UID, the type and the DESFire data of the card (%UID, %CHIPTYPE, %FREEMEM, %LISTAPPS,
        // %COUNTAPPS). A reader keeps the chip of an earlier card when a read finds none, and keeps its DESFire data for ever.

        // A task of the common kind that the loop hands the chip to and that does nothing to the card or the machine.
        private static CommonTaskViewModel CommonTaskThatLooks(string index) => new CommonTaskViewModel
        {
            CurrentTaskIndex = index,
            SelectedTaskType = TaskType_CommonTask.CheckLogicCondition,
            SelectedLogicCondition = LOGIC_STATE.AND
        };

        [Fact]
        public async Task ACommonTask_GetsTheChipOfTheCardThatTheRunRead()
        {
            var tasks = new List<CommonTaskViewModel>();

            await RunProjectAsync(() => Added(tasks, CommonTaskThatLooks("0")));

            Assert.Equal("0123456789", tasks[0].GenericChip.UID);
        }

        [Fact]
        public async Task ACommonTask_GetsNoChip_WhenTheReadOfTheRunFoundNoCard_AndTheReaderStillHoldsTheOneOfAnEarlierCard()
        {
            var tasks = new List<CommonTaskViewModel>();

            await RunProjectAsync(
                new Dictionary<string, string>(),
                reader =>
                {
                    reader.Pcsc = true;
                    reader.Card = null;
                    reader.Script(ERROR.TransportError);
                },
                () => Added(tasks, CommonTaskThatLooks("0")));

            Assert.True(string.IsNullOrEmpty(tasks[0].GenericChip.UID), "The task was given the UID of an earlier card: " + tasks[0].GenericChip.UID);
        }

        [Fact]
        public async Task TheDesfireDataOfAnEarlierCard_IsNotHandedToACommonTaskOfTheNextRun()
        {
            var tasks = new List<CommonTaskViewModel>();

            await RunProjectAsync(
                new Dictionary<string, string>(),
                reader =>
                {
                    // A DESFire card was listed in an earlier run; this run's card is no DESFire card.
                    reader.DesfireChip = new MifareDesfireChipModel("04AABBCC", CARD_TYPE.DESFire) { FreeMemory = 4096 };
                    reader.DesfireChip.AppList.Add(new MifareDesfireAppModel(1));
                    reader.DesfireChip.AppList.Add(new MifareDesfireAppModel(2));
                },
                () => Added(tasks, CommonTaskThatLooks("0")));

            // None at all: the free memory of a card that was not read is no measured zero.
            Assert.Null(tasks[0].DesfireChip);
        }

        [Fact]
        public async Task AStaleDesfireChip_OfAReadThatFoundNoCard_IsNotListed()
        {
            var tasks = new List<CommonTaskViewModel>();
            RFiDGear.Tests.Reader.ScriptedReadProvider scripted = null;

            await RunProjectAsync(
                new Dictionary<string, string>(),
                reader =>
                {
                    // A PC/SC reader that found no card leaves the chip of the DESFire card before it.
                    scripted = reader;
                    reader.Pcsc = true;
                    reader.Card = null;
                    reader.GenericChip = new RFiDGear.Models.GenericChipModel("04AABBCC", CARD_TYPE.DESFire);
                    reader.Script(ERROR.TransportError);
                },
                () => Added(tasks, CommonTaskThatLooks("0")));

            Assert.Equal(0, scripted.DesfireListings);
            Assert.Null(tasks[0].DesfireChip);
        }

        [Fact]
        public async Task ADesfireCard_GivesACommonTaskTheDesfireDataOfTheReader()
        {
            var tasks = new List<CommonTaskViewModel>();
            MifareDesfireChipModel held = null;

            await RunProjectAsync(
                new Dictionary<string, string>(),
                reader =>
                {
                    var chip = new RFiDGear.Models.GenericChipModel("04AABBCC", CARD_TYPE.DESFire);
                    reader.GenericChip = chip;
                    reader.Card = chip;
                    held = reader.DesfireChip = new MifareDesfireChipModel("04AABBCC", CARD_TYPE.DESFire) { FreeMemory = 4096 };
                },
                () => Added(tasks, CommonTaskThatLooks("0")));

            // The reader of this test cannot list the card (no hardware); what it holds is what the task is given.
            Assert.Same(held, tasks[0].DesfireChip);
        }

        // â”€â”€ Placeholders {{Group.Name}} in a run â”€â”€
        // The card of these runs has the UID 0123456789 and the type EM4102.

        private static CommonTaskViewModel ProgramTask(string index, string text) => new CommonTaskViewModel
        {
            CurrentTaskIndex = index,
            SelectedTaskType = TaskType_CommonTask.ExecuteProgram,
            ProgramToExecute = text
        };

        // Replaces the call that starts a program, so that a test starts nothing.
        private sealed class ProgramStarts : IDisposable
        {
            private readonly Func<System.Diagnostics.ProcessStartInfo, bool> _previous = CommonTaskViewModel.ProgramStarter;

            public ProgramStarts()
            {
                CommonTaskViewModel.ProgramStarter = info =>
                {
                    Started.Add(info);
                    return true;
                };
            }

            public List<System.Diagnostics.ProcessStartInfo> Started { get; } = new List<System.Diagnostics.ProcessStartInfo>();

            public void Dispose() => CommonTaskViewModel.ProgramStarter = _previous;
        }

        [Fact]
        public async Task ThePlaceholdersOfAProgramTask_NameTheCardTheVariablesAndTheResultsOfTheChecksThatHaveRun()
        {
            using var starts = new ProgramStarts();

            var (result, _) = await RunProjectAsync(
                new Dictionary<string, string> { ["$JOB"] = "J-7" },
                () => CheckUid("0", "0123456789"),
                () => ProgramTask("1", "\"a.exe\" -uid {{Card.UID}} -job {{Var.JOB}} -check {{Task.0.Result}} -before {{Task.Result}}"));

            // A check of the generic chip task is a task that has run, like the others: its answer is the result that a later task names.
            Assert.Equal("-uid 0123456789 -job J-7 -check NoError -before NoError", Assert.Single(starts.Started).Arguments);
            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
        }

        [Fact]
        public async Task TheResultOfACheckThatAnswersNo_IsNamedLikeAnyOther()
        {
            using var starts = new ProgramStarts();

            await RunProjectAsync(
                () => CheckUid("0", "ABCDEF0123"),
                () => ProgramTask("1", "\"a.exe\" {{Task.0.Result}}"));

            Assert.Equal("IsNotTrue", Assert.Single(starts.Started).Arguments);
        }

        [Fact]
        public async Task TheResultOfACheckThatRanBecauseOfItsCondition_IsNamedToo()
        {
            using var starts = new ProgramStarts();

            await RunProjectAsync(
                () => CheckUid("0", "ABCDEF0123"),                    // answers no
                () => TaskAfterTheCheck("1", ERROR.IsNotTrue),        // runs after a "no": the card is of the type it asks for
                () => ProgramTask("2", "\"a.exe\" {{Task.1.Result}}"));

            Assert.Equal("NoError", Assert.Single(starts.Started).Arguments);
        }

        [Fact]
        public async Task TheResultOfATaskThatWasSkipped_IsNoResult_AndStopsTheProgramTask()
        {
            using var starts = new ProgramStarts();
            var program = ProgramTask("2", "\"a.exe\" {{Task.1.Result}}");

            await RunProjectAsync(
                () => CheckUid("0", "0123456789"),                    // answers yes
                () => TaskAfterTheCheck("1", ERROR.IsNotTrue),        // runs only after a "no": skipped
                () => program);

            Assert.Empty(starts.Started);
            Assert.Equal(ERROR.IsNotTrue, program.CurrentTaskErrorLevel);
            Assert.Equal(ERROR.Empty, Assert.IsType<GenericChipTaskViewModel>(program.AvailableTasks[1]).CurrentTaskErrorLevel);
        }

        private static object Added<T>(List<T> list, T task)
        {
            list.Add(task);

            return task;
        }

        // Runs a project of the given tasks through the handlers of the service, with the reader of a test, and returns the
        // result and what the loop recorded. The token ends a run that hangs after ten seconds, which fails the test.
        private static Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunProjectAsync(params Func<object>[] createTasks) =>
            RunProjectAsync(new Dictionary<string, string>(), createTasks);

        // The same with the variables of the run: what a start-up argument, startRun of the bridge or an extension hands over.
        private static Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunProjectAsync(Dictionary<string, string> variables, params Func<object>[] createTasks) =>
            RunProjectAsync(variables, null, createTasks);

        // The same with a hook for the reader of the test: what it does when it is read, for a read that fails and leaves the chip of an earlier card.
        private static async Task<(TaskExecutionResult Result, List<TaskExecutionObservation> Observations)> RunProjectAsync(Dictionary<string, string> variables, Action<RFiDGear.Tests.Reader.ScriptedReadProvider> configureReader, params Func<object>[] createTasks)
        {
            TaskExecutionResult result = null;
            var observations = new List<TaskExecutionObservation>();

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var chip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102);
                var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip };
                configureReader?.Invoke(reader);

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
                        VariablesFromArgs = variables,
                        Timeouts = TaskExecutionTimeouts.Default,
                        Observations = observations
                    };

                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));

                    result = await new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), new StubDispatcherTimerAdapter())
                        .ExecuteOnceAsync(request, limit.Token);
                }
            });

            return (result, observations);
        }

        // Runs a project of one task through the handlers of the service and returns what ended the run. A run that hangs
        // is ended by the token after five seconds and comes back as that cancellation, so a test that expects the error
        // fails with the type it got instead of waiting for ever.
        private static async Task<Exception> RunProjectOfOneTaskAsync(Func<object> createTask)
        {
            Exception failure = null;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var chip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102);
                var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { GenericChip = chip, Card = chip };

                using (ReaderDeviceScope.Use(reader))
                {
                    var handler = new ChipTaskHandlerModel();
                    handler.TaskCollection.Add(createTask());

                    var request = new TaskExecutionRequest
                    {
                        TaskHandler = handler,
                        VariablesFromArgs = new Dictionary<string, string>(),
                        Timeouts = TaskExecutionTimeouts.Default
                    };

                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));

                    try
                    {
                        await new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), new StubDispatcherTimerAdapter())
                            .ExecuteOnceAsync(request, limit.Token);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }
            });

            Assert.NotNull(failure);

            return failure;
        }

        // Runs a list of two tasks: a first one that a handler of the service runs, and a second one that is routed back
        // to the first once and goes well on its second attempt. Returns what the loop recorded for every attempt and how
        // often the second task ran.
        private static async Task<(List<TaskExecutionObservation> Observations, int Attempts)> RunWithAJumpBackToTheFirstTaskAsync(
            RFiDGear.Infrastructure.ReaderProviders.ReaderDevice reader,
            Func<IGenericTask> createFirstTask)
        {
            var observations = new List<TaskExecutionObservation>();
            var attempts = 0;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using (ReaderDeviceScope.Use(reader))
                {
                    var first = createFirstTask();
                    var routed = new StubTaskModel { CurrentTaskIndex = "1" };
                    var handler = new ChipTaskHandlerModel();
                    handler.TaskCollection.Add(first);

                    var request = new TaskExecutionRequest
                    {
                        TaskHandler = handler,
                        TaskDescriptors = new List<TaskDescriptor>
                        {
                            new TaskDescriptor(0, first),
                            new TaskDescriptor(1, routed, ct =>
                            {
                                attempts++;
                                routed.CurrentTaskErrorLevel = attempts == 1 ? ERROR.AuthFailure : ERROR.NoError;
                                routed.IsTaskCompletedSuccessfully = attempts > 1;
                                return Task.CompletedTask;
                            })
                        },
                        VariablesFromArgs = new Dictionary<string, string>(),
                        Timeouts = TaskExecutionTimeouts.Default,
                        ErrorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "0" },
                        Observations = observations
                    };

                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await new TaskExecutionService(new FixedReaderDeviceProvider(reader), new StubDispatcherTimerAdapter(), new StubDispatcherTimerAdapter())
                        .ExecuteOnceAsync(request, limit.Token);
                }
            });

            return (observations, attempts);
        }

        [Theory]
        [InlineData(ERROR.IsNotTrue)]
        [InlineData(ERROR.IsNotFalse)]
        public async Task AnAbandonedLastTask_ThatAnswersNo_EndsAsFailureAndNotAsAnIntentionalOne(ERROR answer)
        {
            // A check that answers no is a result and no fault, so the evaluator accepts it. A task the watchdog gave up
            // on has no answer: whatever it reports when it finally returns, the run did not complete.
            var logger = new CapturingTaskExecutionLogger();
            var service = BuildService(logger);
            var task = new StubTaskModel { CurrentTaskIndex = "10" };
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    service.AbandonRun();
                    task.CurrentTaskErrorLevel = answer;
                    task.IsTaskCompletedSuccessfully = false;
                    return Task.CompletedTask;
                })
            };

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await service.ExecuteOnceAsync(BuildRequest(descriptors));
            });

            Assert.NotNull(result);
            Assert.True(result.Abandoned);
            Assert.Equal(TaskLoopTerminalStatus.Failure, result.TerminalStatus);
            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(nameof(TaskLoopTerminalStatus.Failure), GetStringProperty(summary.DetailsJson, "TerminalStatus"));

            // The counts of the summary say the same as the status: the task gave no answer, it failed.
            Assert.Equal(0, GetIntProperty(summary.DetailsJson, "AcceptedFailures"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "UnhandledFailures"));
        }

        [Fact]
        public async Task ATaskThatRunsAgainAfterABackwardJump_IsEvaluatedOnItsLatestAttempt()
        {
            // The first task fails once, is routed back to itself and succeeds on the second attempt. The evaluator
            // must see the second attempt only; the caller's sink receives both.
            var task = new StubTaskModel { CurrentTaskIndex = "10" };
            var attempts = 0;
            var observations = new List<TaskExecutionObservation>();
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, task, ct =>
                {
                    attempts++;
                    task.CurrentTaskErrorLevel = attempts == 1 ? ERROR.AuthFailure : ERROR.NoError;
                    task.IsTaskCompletedSuccessfully = attempts > 1;
                    return Task.CompletedTask;
                })
            };
            var request = BuildRequest(descriptors);
            request.ErrorRouting = new Dictionary<ERROR, string> { [ERROR.AuthFailure] = "10" };
            request.Observations = observations;

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await BuildService().ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(2, attempts);
            Assert.Equal(new bool?[] { false, true }, observations.Select(o => o.WasSuccessful));
            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
        }

        [Fact]
        public async Task ARunCutShortByAFault_LogsHowManyTasksWereNeverReached()
        {
            var logger = new CapturingTaskExecutionLogger();
            var tasks = new[]
            {
                new StubTaskModel { CurrentTaskIndex = "10" },
                new StubTaskModel { CurrentTaskIndex = "11" },
                new StubTaskModel { CurrentTaskIndex = "12" }
            };
            var descriptors = new List<TaskDescriptor>
            {
                new TaskDescriptor(0, tasks[0], ct => { tasks[0].IsTaskCompletedSuccessfully = true; return Task.CompletedTask; }),
                new TaskDescriptor(1, tasks[1], ct => throw new InvalidOperationException("reader gone")),
                new TaskDescriptor(2, tasks[2], ct => Task.CompletedTask)
            };

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => BuildService(logger).ExecuteOnceAsync(BuildRequest(descriptors)));
            });

            // The summary is written even when the loop throws; the third task was never started.
            var summary = Assert.Single(logger.Entries.Where(entry => entry.Stage == "TaskLoop.Summary"));
            Assert.Equal(1, GetIntProperty(summary.DetailsJson, "NotReached"));
            Assert.Equal("Failure", GetStringProperty(summary.DetailsJson, "TerminalStatus"));
        }

        [Fact]
        public async Task RunSelectedOnly_InARealRun_IsNotAFailureBecauseTheOtherTasksDidNotRun()
        {
            var tasks = new[]
            {
                new StubTaskModel { CurrentTaskIndex = "0" },
                new StubTaskModel { CurrentTaskIndex = "1" },
                new StubTaskModel { CurrentTaskIndex = "2" }
            };
            var invokeCounts = new int[3];
            var descriptors = tasks
                .Select((task, i) => new TaskDescriptor(i, task, ct =>
                {
                    invokeCounts[i]++;
                    task.CurrentTaskErrorLevel = ERROR.NoError;
                    task.IsTaskCompletedSuccessfully = true;
                    return Task.CompletedTask;
                }))
                .ToList();
            var handler = new ChipTaskHandlerModel();
            foreach (var task in tasks)
            {
                handler.TaskCollection.Add(task);
            }

            var request = BuildRequest(descriptors);
            request.TaskHandler = handler;
            request.RunSelectedOnly = true;
            request.SelectedSetupViewModel = tasks[1];

            TaskExecutionResult? result = null;
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                result = await BuildService().ExecuteOnceAsync(request);
            });

            Assert.NotNull(result);
            Assert.Equal(new[] { 0, 1, 0 }, invokeCounts);
            Assert.Equal(TaskLoopTerminalStatus.Success, result.TerminalStatus);
        }

        private static string GetStringProperty(string json, string propertyName)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty(propertyName).ValueKind == JsonValueKind.Null
                ? null
                : document.RootElement.GetProperty(propertyName).GetString();
        }

        private static int GetIntProperty(string json, string propertyName)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty(propertyName).GetInt32();
        }

        private sealed class CapturingTaskExecutionLogger : ITaskExecutionLogger
        {
            public List<LogEntry> Entries { get; } = new List<LogEntry>();

            public void LogInformation(string stage, object details = null)
            {
                Entries.Add(new LogEntry(stage, JsonSerializer.Serialize(details)));
            }

            public void LogError(string stage, Exception exception, object details = null)
            {
                _ = exception;
                Entries.Add(new LogEntry(stage, JsonSerializer.Serialize(details)));
            }
        }

        private sealed class LogEntry
        {
            public LogEntry(string stage, string detailsJson)
            {
                Stage = stage;
                DetailsJson = detailsJson;
            }

            public string Stage { get; }
            public string DetailsJson { get; }
        }

        private sealed class LoggingStubTaskModel : IGenericTask, ITaskOutcomeDetails
        {
            public bool? IsTaskCompletedSuccessfully { get; set; }
            public ERROR SelectedExecuteConditionErrorLevel { get; set; }
            public string SelectedExecuteConditionTaskIndex { get; set; } = string.Empty;
            public ERROR CurrentTaskErrorLevel { get; set; }
            public string CurrentTaskIndex { get; set; } = string.Empty;
            public int SelectedTaskIndexAsInt => int.TryParse(CurrentTaskIndex, out var index) ? index : -1;
            public ObservableCollection<TaskAttemptResult> AttemptResults { get; } = new ObservableCollection<TaskAttemptResult>();
            public TaskExecutionState ExecutionState { get; set; } = TaskExecutionState.NotStarted;
            public string SelectedTaskType { get; set; }
            public string SelectedTaskDescription { get; set; }
            public string DesfireAppKeyCurrent { get; set; }
            public int FileNumberCurrentAsInt { get; set; }
            public int FileSizeCurrentAsInt { get; set; }
            public IReadOnlyDictionary<string, object>? Details { get; set; }
            public List<string> Calls { get; } = new List<string>();

            string ITaskOutcomeDetails.OutcomeDetailsSection => "FileSettingsComparison";

            IReadOnlyDictionary<string, object> ITaskOutcomeDetails.GetOutcomeDetails() => Details!;

            void ITaskOutcomeDetails.ClearOutcomeDetails()
            {
                Calls.Add("clear");
                Details = null;
            }
        }

        [Fact]
        public async Task ChipHydrated_IsCalledWithTheChipTheRunsOwnReadFound_NotWithWhatWasReadBefore()
        {
            // The caller read card A before the run; by the time the run reads, the card on the reader is B.
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider
            {
                Card = new RFiDGear.Models.GenericChipModel("9876543210", CARD_TYPE.EM4102)
            };
            string seen = null;
            var request = new TaskExecutionRequest { ChipHydrated = chip => seen = chip.UID };
            var service = new TaskExecutionService(
                new FixedReaderDeviceProvider(reader),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter());

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await service.ExecuteOnceAsync(request);
            });

            Assert.Equal("9876543210", seen);
            Assert.Equal(1, reader.ReadCount);
        }

        [Fact]
        public async Task ExpectedCardUid_AnotherCardOnTheReader_EndsTheRunRightAfterItsRead_BeforeTheDirectoryOfADesfireCardIsListed()
        {
            // The run was approved for card A, and card B (a DESFire) is on the reader when the run reads: nothing but the read may be sent.
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider
            {
                Card = new RFiDGear.Models.GenericChipModel("9876543210", CARD_TYPE.DESFire)
            };
            var hydrated = false;
            var request = new TaskExecutionRequest { ExpectedCardUid = "0123456789", ChipHydrated = _ => hydrated = true };
            var service = new TaskExecutionService(
                new FixedReaderDeviceProvider(reader),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter());

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await Assert.ThrowsAsync<RFiDGear.Services.AutoMode.ApprovedCardChangedException>(() => service.ExecuteOnceAsync(request));
            });

            Assert.False(hydrated);
            Assert.Equal(0, reader.DesfireListings);
            Assert.Equal(1, reader.ReadCount);
        }

        [Fact]
        public async Task ExpectedCardUid_NoCardOnTheReader_EndsTheRun()
        {
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider { Card = new RFiDGear.Models.GenericChipModel() };
            var hydrated = false;
            var request = new TaskExecutionRequest { ExpectedCardUid = "0123456789", ChipHydrated = _ => hydrated = true };
            var service = new TaskExecutionService(
                new FixedReaderDeviceProvider(reader),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter());

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await Assert.ThrowsAsync<RFiDGear.Services.AutoMode.ApprovedCardChangedException>(() => service.ExecuteOnceAsync(request));
            });

            Assert.False(hydrated);
        }

        [Fact]
        public async Task ExpectedCardUid_TheExpectedCard_RunsAsBefore_AndAnUnsetUidChecksNothing()
        {
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider
            {
                Card = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102)
            };
            string seen = null;
            var service = new TaskExecutionService(
                new FixedReaderDeviceProvider(reader),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter());

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await service.ExecuteOnceAsync(new TaskExecutionRequest { ExpectedCardUid = "0123456789", ChipHydrated = chip => seen = chip.UID });
                await service.ExecuteOnceAsync(new TaskExecutionRequest { ExpectedCardUid = null, ChipHydrated = chip => seen += "+" + chip.UID });
            });

            Assert.Equal("0123456789+0123456789", seen);
        }

        [Fact]
        public async Task ChipHydrated_IsNotCalled_ByARunThatHasNoReadOfItsOwn()
        {
            var called = false;
            var task = new StubTaskModel { CurrentTaskIndex = "0" };
            var request = BuildRequest(new List<TaskDescriptor> { new TaskDescriptor(0, task, _ => Task.CompletedTask) });
            request.ChipHydrated = _ => called = true;

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await BuildService().ExecuteOnceAsync(request);
            });

            Assert.False(called);
        }

        private static async Task<(bool Called, string Uid)> HydratedUidAsync(RFiDGear.Tests.Reader.ScriptedReadProvider reader)
        {
            var called = false;
            string uid = null;
            var request = new TaskExecutionRequest { ChipHydrated = chip => { called = true; uid = chip.UID; } };
            var service = new TaskExecutionService(
                new FixedReaderDeviceProvider(reader),
                new StubDispatcherTimerAdapter(),
                new StubDispatcherTimerAdapter());

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await service.ExecuteOnceAsync(request);
            });

            return (called, uid);
        }

        [Theory]
        [InlineData(true, true, ERROR.TransportError)]   // PC/SC: no card answers with an error and leaves the chip
        [InlineData(false, true, ERROR.TransportError)]  // a read that failed leaves the chip as well
        [InlineData(false, false, ERROR.NoError)]        // a reader that is not connected after the read is no reader
        public async Task ChipHydrated_NamesNoCard_WhenTheRunsReadFoundNone_NotTheCardOfTheReadBefore(
            bool pcsc, bool connected, ERROR result)
        {
            // Card A was read before and is still the chip on the device; the run's own read finds nothing.
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider
            {
                Pcsc = pcsc,
                Connected = connected,
                GenericChip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102)
            };
            reader.Script(result);

            var (called, uid) = await HydratedUidAsync(reader);

            Assert.True(called);
            Assert.Null(uid);
            Assert.Equal(1, reader.ReadCount);
        }

        [Fact]
        public async Task ChipHydrated_NamesTheCard_WhenAPcscReaderFindsOne()
        {
            var reader = new RFiDGear.Tests.Reader.ScriptedReadProvider
            {
                Pcsc = true,
                GenericChip = new RFiDGear.Models.GenericChipModel("0123456789", CARD_TYPE.EM4102),
                Card = new RFiDGear.Models.GenericChipModel("9876543210", CARD_TYPE.EM4102)
            };

            var (called, uid) = await HydratedUidAsync(reader);

            Assert.True(called);
            Assert.Equal("9876543210", uid);
        }

        private sealed class FixedReaderDeviceProvider : IReaderDeviceProvider
        {
            private readonly RFiDGear.Infrastructure.ReaderProviders.ReaderDevice _device;

            public FixedReaderDeviceProvider(RFiDGear.Infrastructure.ReaderProviders.ReaderDevice device) => _device = device;

            public RFiDGear.Infrastructure.ReaderProviders.ReaderDevice GetInstance() => _device;
        }

        private sealed class StubReaderDeviceProvider : IReaderDeviceProvider
        {
            public RFiDGear.Infrastructure.ReaderProviders.ReaderDevice GetInstance() => null;
        }

        private sealed class StubDispatcherTimerAdapter : IDispatcherTimerAdapter
        {
            public bool IsEnabled { get; set; }
            public object Tag { get; set; }
            public void Start() { }
            public void Stop() { }
            public void Dispose() { }
        }
    }
}
