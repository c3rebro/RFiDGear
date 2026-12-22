#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Models;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>What a run tells a text that names a task: the results of the tasks that have run, and only those (<see cref="RunContext"/>).</summary>
    public class RunContextTests
    {
        private sealed class StubTask : IGenericTask
        {
            public bool? IsTaskCompletedSuccessfully { get; set; }

            public ERROR SelectedExecuteConditionErrorLevel { get; set; }

            public string SelectedExecuteConditionTaskIndex { get; set; } = string.Empty;

            public ERROR CurrentTaskErrorLevel { get; set; }

            public string CurrentTaskIndex { get; set; } = string.Empty;

            public int SelectedTaskIndexAsInt => int.TryParse(CurrentTaskIndex, out var index) ? index : -1;

            public ObservableCollection<TaskAttemptResult> AttemptResults { get; } = new();

            public TaskExecutionState ExecutionState { get; set; } = TaskExecutionState.NotStarted;
        }

        private static StubTask Task(string index, ERROR result, TaskExecutionState state = TaskExecutionState.Completed) =>
            new StubTask { CurrentTaskIndex = index, CurrentTaskErrorLevel = result, ExecutionState = state };

        private static readonly DateTime Moment = new DateTime(2026, 11, 21, 23, 59, 59);

        [Fact]
        public void TheResultsOfTheTasksThatHaveRun_AreNamedByTheNumberTheProjectShows()
        {
            var first = Task("1", ERROR.NoError);
            var second = Task("100", ERROR.AuthFailure);
            var current = Task("7", ERROR.Empty, TaskExecutionState.Running);

            var values = RunContext.ValuesFor("04AABBCC", "Mifare Classic 1K", null, new object[] { first, second, current }, current, Moment);

            Assert.Equal("NoError", Resolve("{{Task.1.Result}}", values));
            Assert.Equal("AuthFailure", Resolve("{{Task.100.Result}}", values));
            Assert.Equal("AuthFailure", Resolve("{{Task.Result}}", values));      // the task before the one that asks
        }

        [Fact]
        public void ATaskThatHasNotRun_OrHasNoResult_HasNoResultToName()
        {
            var notStarted = Task("1", ERROR.NoError, TaskExecutionState.NotStarted);   // the result of an earlier pass
            var running = Task("2", ERROR.TransportError, TaskExecutionState.Running);
            var noResult = Task("3", ERROR.Empty);
            var current = Task("4", ERROR.Empty, TaskExecutionState.Running);
            var later = Task("5", ERROR.NoError);                                        // after the current one

            var values = RunContext.ValuesFor(null, null, null, new object[] { notStarted, running, noResult, current, later }, current, Moment);

            foreach (var number in new[] { "1", "2", "3", "4" })
            {
                Assert.False(PlaceholderResolver.Resolve("{{Task." + number + ".Result}}", values).IsComplete);
            }

            Assert.False(PlaceholderResolver.Resolve("{{Task.Result}}", values).IsComplete);   // the task before has no result
            Assert.Equal("NoError", Resolve("{{Task.5.Result}}", values));                       // a task that ran in this pass, wherever it stands
        }

        [Fact]
        public void TheTaskThatAsks_DoesNotNameItsOwnResult_AndOtherThingsThatAreNotTasksAreIgnored()
        {
            var current = Task("2", ERROR.NoError);
            var values = RunContext.ValuesFor("04", "t", null, new object?[] { "not a task", null, Task("1", ERROR.NoError), current }, current, Moment);

            Assert.Equal("NoError", Resolve("{{Task.1.Result}}", values));
            Assert.False(PlaceholderResolver.Resolve("{{Task.2.Result}}", values).IsComplete);
        }

        [Fact]
        public void TheValuesOfARunOutsideAProject_AreTheCardTheDayAndTheVariables()
        {
            var variables = new Dictionary<string, string> { ["$JOB"] = "J-1" };

            var values = RunContext.ValuesFor("04AABBCC", "Mifare Classic 1K", variables, null, null, Moment);

            Assert.Equal("04AABBCC|Mifare Classic 1K|2026-11-21|J-1", Resolve("{{Card.UID}}|{{Card.Type}}|{{Date.Today}}|{{Var.JOB}}", values));
            Assert.False(PlaceholderResolver.Resolve("{{Task.Result}}", values).IsComplete);
        }

        [Fact]
        public void TheDay_IsTheDayOfTheMoment_NotTheMomentItself()
        {
            // 23:59:59 is still the 21st; the text is the date and never a time.
            Assert.Equal("2026-11-21", Resolve("{{Date.Today}}", RunContext.ValuesFor(null, null, null, null, null, Moment)));
        }

        [Fact]
        public void ATextThatCannotBeResolved_StopsWithAnExceptionThatNamesNothing()
        {
            var values = RunContext.ValuesFor("04AABBCC", null, null, null, null, Moment);

            var thrown = Assert.Throws<PlaceholderUnresolvedException>(() => RunContext.ResolveOrThrow("{{Card.UID}} {{Var.SECRETNAME}} {{Cart.X}}", values));

            Assert.Equal("2 of 3 placeholders of a text could not be replaced.", thrown.Message);
            Assert.DoesNotContain("SECRETNAME", thrown.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("04AABBCC", thrown.Message, StringComparison.Ordinal);
        }

        private static string Resolve(string text, PlaceholderValues values) => RunContext.ResolveOrThrow(text, values);
    }

    /// <summary>
    /// The texts of the common tasks with <c>{{Group.Name}}</c> in them: the program task and the fields of a report. The text of the
    /// task is the same after every run, so the next card gets its own values, and a placeholder that cannot be replaced stops the task
    /// before it starts a program or writes a field.
    /// </summary>
    [Collection("CommonTaskStatics")]
    public class PlaceholderTaskTests
    {
        private static readonly DateTime Moment = new DateTime(2026, 11, 21, 9, 30, 15);

        private static ProgramTaskValues Values(IReadOnlyDictionary<string, string>? variables = null) => new ProgramTaskValues
        {
            Uid = "04AABBCC",
            ChipType = "Mifare Classic 1K",
            Now = Moment,
            Variables = variables,
            Placeholders = RunContext.ValuesFor("04AABBCC", "Mifare Classic 1K", variables, null, null, Moment)
        };

        [Fact]
        public void APlaceholder_IsReplacedInTheFileNameAndInTheArguments()
        {
            var start = ProgramCommandLine.Build("\"C:\\Out\\{{Card.UID}}.bat\" -day {{Date.Today}} -type \"{{Card.Type}}\"", Values());

            Assert.NotNull(start);
            Assert.Equal("C:\\Out\\04AABBCC.bat", start.FileName);
            Assert.Equal("-day 2026-11-21 -type \"Mifare Classic 1K\"", start.Arguments);
        }

        [Fact]
        public void TheOldPlaceholders_AndTheNewOnes_MayBeMixed_AndTheOldOnesWorkAsBefore()
        {
            var start = ProgramCommandLine.Build(
                "\"a.exe\" %UID {{Card.UID}} $JOB {{Var.JOB}}", Values(new Dictionary<string, string> { ["$JOB"] = "J-7" }));

            Assert.NotNull(start);
            Assert.Equal("04AABBCC 04AABBCC J-7 J-7", start.Arguments);
        }

        [Fact]
        public void WhatAValueHolds_IsNotReplacedAgainByTheOldPlaceholders()
        {
            var start = ProgramCommandLine.Build(
                "\"a.exe\" {{Var.A}} %UID {{Var.B}}",
                Values(new Dictionary<string, string> { ["$A"] = "%UID", ["$B"] = "$A" }));

            Assert.NotNull(start);
            Assert.Equal("%UID 04AABBCC $A", start.Arguments);
        }

        [Fact]
        public void AValueWithAQuotationMark_NeverMovesTheEndOfTheFileName()
        {
            var start = ProgramCommandLine.Build(
                "\"C:\\Out\\{{Var.FOLDER}}\\a.exe\" -x {{Var.FOLDER}}",
                Values(new Dictionary<string, string> { ["$FOLDER"] = "we\"ird" }));

            Assert.NotNull(start);
            Assert.Equal("C:\\Out\\we\"ird\\a.exe", start.FileName);
            Assert.Equal("-x we\"ird", start.Arguments);
        }

        [Fact]
        public void AnEscapedBrace_IsText_AndAnOldTextWithBracesIsLeftAlone()
        {
            var start = ProgramCommandLine.Build("\"a.exe\" {{{{Card.UID}} {{\"a\":1}} %UID", Values());

            Assert.NotNull(start);
            Assert.Equal("{{Card.UID}} {{\"a\":1}} 04AABBCC", start.Arguments);
        }

        [Fact]
        public void APlaceholderThatCannotBeReplaced_StopsBeforeAnythingIsBuilt()
        {
            Assert.Throws<PlaceholderUnresolvedException>(() => ProgramCommandLine.Build("\"a.exe\" {{Var.MISSING}}", Values()));
            Assert.Throws<PlaceholderUnresolvedException>(() => ProgramCommandLine.Build("\"{{Cart.UID}}.exe\"", Values()));
            Assert.Throws<PlaceholderUnresolvedException>(() => ProgramCommandLine.Build("\"a.exe\" {{Card.UID}}", new ProgramTaskValues { Uid = "04" }));
        }

        [Fact]
        public async Task ARunWithPlaceholders_LeavesTheTextOfTheTaskAlone_AndTheNextCardGetsItsOwnValues()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var starts = new RecordedStarts();
                const string text = "\"a.exe\" -uid {{Card.UID}} -type \"{{Card.Type}}\" -job {{Var.JOB}} -before {{Task.1.Result}}";
                var before = new CommonTaskViewModel { CurrentTaskIndex = "1", CurrentTaskErrorLevel = ERROR.IsNotTrue, ExecutionState = TaskExecutionState.Completed };
                var task = new CommonTaskViewModel
                {
                    SelectedTaskType = TaskType_CommonTask.ExecuteProgram,
                    ProgramToExecute = text,
                    CurrentTaskIndex = "2",
                    Args = new Dictionary<string, string> { ["$JOB"] = "J-1" },
                    GenericChip = new GenericChipModel("04000001", CARD_TYPE.Mifare1K),
                };
                task.AvailableTasks = new ObservableCollection<object> { before, task };

                await task.ExecuteProgramCommand.ExecuteAsync(null);

                Assert.Equal(text, task.ProgramToExecute);
                Assert.Equal(ERROR.NoError, task.CurrentTaskErrorLevel);

                task.GenericChip = new GenericChipModel("04000002", CARD_TYPE.Mifare1K);
                task.Args = new Dictionary<string, string> { ["$JOB"] = "J-2" };
                before.CurrentTaskErrorLevel = ERROR.NoError;

                await task.ExecuteProgramCommand.ExecuteAsync(null);

                Assert.Equal(text, task.ProgramToExecute);
                Assert.Collection(
                    starts.Started,
                    first => Assert.Equal("-uid 04000001 -type \"Mifare Classic 1K\" -job J-1 -before IsNotTrue", first.Arguments),
                    second => Assert.Equal("-uid 04000002 -type \"Mifare Classic 1K\" -job J-2 -before NoError", second.Arguments));
            });
        }

        [Fact]
        public async Task ARunThatCannotReplaceAPlaceholder_StartsNothing_AndEndsAsNotTrue()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var starts = new RecordedStarts();
                var task = new CommonTaskViewModel
                {
                    SelectedTaskType = TaskType_CommonTask.ExecuteProgram,
                    ProgramToExecute = "\"a.exe\" -uid {{Card.UID}}",
                    GenericChip = new GenericChipModel()    // a read that found no card
                };

                await task.ExecuteProgramCommand.ExecuteAsync(null);

                Assert.Empty(starts.Started);
                Assert.Equal(ERROR.IsNotTrue, task.CurrentTaskErrorLevel);
                Assert.False(task.IsTaskCompletedSuccessfully);
                Assert.Equal("\"a.exe\" -uid {{Card.UID}}", task.ProgramToExecute);
            });
        }

        // A checkpoint without a target task: a field with a text that is always written.
        private static Checkpoint Field(string templateField, string content) => new Checkpoint
        {
            TemplateField = templateField,
            Content = content,
            TaskIndex = string.Empty,
            ErrorLevel = ERROR.NoError
        };

        private static CommonTaskViewModel ReportTask(Dictionary<string, string>? args, params Checkpoint[] checkpoints) => new CommonTaskViewModel
        {
            SelectedTaskType = TaskType_CommonTask.CreateReport,
            CurrentTaskIndex = "5",
            GenericChip = new GenericChipModel("04AABBCC", CARD_TYPE.Mifare1K),
            Args = args!,
            Checkpoints = new ObservableCollection<Checkpoint>(checkpoints)
        };

        [Fact]
        public async Task AReportField_MayNameTheCardTheDayAndAVariable_AndTheCheckpointKeepsItsText()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var kit = new ReportTestKit();
                var uid = Field("Uid", "card {{Card.UID}} / {{Card.Type}}");
                var day = Field("Day", "{{Date.Today}}");
                var job = Field("Job", "%UID {{Var.JOB}}");
                var task = ReportTask(new Dictionary<string, string> { ["$JOB"] = "J-9" }, uid, day, job);

                var report = await kit.RunAsync(task, kit.Template("Uid", "Day", "Job"));

                Assert.Equal(ERROR.NoError, task.CurrentTaskErrorLevel);
                Assert.Equal("card 04AABBCC / Mifare Classic 1K", report["Uid"]);
                Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), report["Day"]);
                Assert.Equal("04AABBCC J-9", report["Job"]);

                // The text of the checkpoints is what was typed, so the next card gets its own values.
                Assert.Equal("card {{Card.UID}} / {{Card.Type}}", uid.Content);
                Assert.Equal("{{Date.Today}}", day.Content);
                Assert.Equal("%UID {{Var.JOB}}", job.Content);
            });
        }

        [Fact]
        public async Task AReportFieldWithAPlaceholderThatCannotBeReplaced_StopsTheReport_AndIsNeverWrittenAsText()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var kit = new ReportTestKit();
                var task = ReportTask(null, Field("Uid", "{{Card.UID}}"), Field("Job", "job {{Var.JOB}}"), Field("Never", "after"));

                var report = await kit.RunAsync(task, kit.Template("Uid", "Job", "Never"));

                Assert.Equal(ERROR.IsNotTrue, task.CurrentTaskErrorLevel);
                Assert.False(task.IsTaskCompletedSuccessfully);
                Assert.DoesNotContain(report.Values, value => value != null && value.Contains("{{", StringComparison.Ordinal));
                Assert.True(string.IsNullOrEmpty(report.GetValueOrDefault("Job")));
                Assert.True(string.IsNullOrEmpty(report.GetValueOrDefault("Never")));
            });
        }

        [Fact]
        public async Task AReportFieldThatNamesTheResultOfATask_GetsTheResultOfThatTask()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var kit = new ReportTestKit();
                var earlier = new CommonTaskViewModel { CurrentTaskIndex = "1", CurrentTaskErrorLevel = ERROR.AuthFailure, ExecutionState = TaskExecutionState.Completed };
                var task = ReportTask(null, Field("Result", "task 1: {{Task.1.Result}}, before: {{Task.Result}}"));
                task.AvailableTasks = new ObservableCollection<object> { earlier, task };

                var report = await kit.RunAsync(task, kit.Template("Result"));

                Assert.Equal("task 1: AuthFailure, before: AuthFailure", report["Result"]);
            });
        }

        [Fact]
        public async Task ACheckpointThatIsNotGoingToBeWritten_IsNotResolved_SoItsPlaceholderStopsNothing()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var kit = new ReportTestKit();
                var earlier = new CommonTaskViewModel { CurrentTaskIndex = "1", CurrentTaskErrorLevel = ERROR.IsNotTrue, ExecutionState = TaskExecutionState.Completed };

                // For a "yes" of task 1, which did not happen; and for a task that was skipped, whose result there is none to name.
                var notWritten = new Checkpoint { TemplateField = "Passed", Content = "{{Var.NOTGIVEN}} {{Task.9.Result}}", TaskIndex = "1", ErrorLevel = ERROR.NoError };
                var written = new Checkpoint { TemplateField = "Failed", Content = "card {{Card.UID}}", TaskIndex = "1", ErrorLevel = ERROR.IsNotTrue };
                var task = ReportTask(null, notWritten, written);
                task.AvailableTasks = new ObservableCollection<object> { earlier, task };

                var report = await kit.RunAsync(task, kit.Template("Passed", "Failed"));

                Assert.Equal(ERROR.NoError, task.CurrentTaskErrorLevel);
                Assert.Equal("card 04AABBCC", report["Failed"]);
                Assert.True(string.IsNullOrEmpty(report["Passed"]));
            });
        }

        // Replaces the call that starts a program, so that a test starts nothing.
        private sealed class RecordedStarts : IDisposable
        {
            private readonly Func<ProcessStartInfo, bool> _previous = CommonTaskViewModel.ProgramStarter;

            public RecordedStarts()
            {
                CommonTaskViewModel.ProgramStarter = info =>
                {
                    Started.Add(info);
                    return true;
                };
            }

            public List<ProcessStartInfo> Started { get; } = new List<ProcessStartInfo>();

            public void Dispose() => CommonTaskViewModel.ProgramStarter = _previous;
        }
    }
}
