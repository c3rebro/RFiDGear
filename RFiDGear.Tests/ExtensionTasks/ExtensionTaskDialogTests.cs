#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using RFiDGear.Contracts;
using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;
using RFiDGear.Models;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using RFiDGear.ViewModel.DialogFactories;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// The dialog in which a task of an extension is added or changed (<see cref="ExtensionTaskDialogViewModel"/>) and the factory that
    /// confirms it: it edits a copy, the settings come from the editor of the extension or from text, they are checked before the task
    /// of the project is replaced, and cancelling or a refused edit changes nothing.
    /// </summary>
    public class ExtensionTaskDialogTests
    {
        private sealed class TextEditor : IExtensionTaskEditor
        {
            public TextEditor(string payload) => Box = new TextBox { Text = payload };

            public TextBox Box { get; }

            public Func<string>? Read { get; set; }

            public FrameworkElement View => Box;

            public string GetPayload() => Read != null ? Read() : Box.Text;
        }

        private sealed class EditorTask : IExtensionTask, IExtensionTaskEditorSource
        {
            public Func<string, IExtensionTaskEditor> Make { get; set; } = payload => new TextEditor(payload);

            public Func<string, string?> ValidateWith { get; set; } = _ => null;

            public List<TextEditor> Editors { get; } = new List<TextEditor>();

            public string CreateDefaultPayload() => "<default/>";

            public string? Validate(string payload) => ValidateWith(payload);

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken)
            {
                _ = context;
                _ = cancellationToken;

                return Task.FromResult(ExtensionTaskResult.Success);
            }

            public IExtensionTaskEditor CreateEditor(string payload)
            {
                var editor = Make(payload);

                if (editor is TextEditor text)
                {
                    Editors.Add(text);
                }

                return editor;
            }
        }

        private static ExtensionTaskRegistry RegistryOf(IExtensionTask task, string id = "a.task") =>
            ExtensionTaskRegistry.Create(new[] { ExtensionTaskRegistryTests.Export(id, task, "The Task") });

        private static ExtensionTaskRegistry PlainRegistry(ExtensionTaskRegistryTests.ScriptedTask? task = null) =>
            ExtensionTaskRegistry.Create(new[] { ExtensionTaskRegistryTests.Export("a.task", task ?? new ExtensionTaskRegistryTests.ScriptedTask(), "The Task") });

        private static ExtensionTaskViewModel Existing(string index, string payload = "<existing/>", string kind = "a.task") =>
            new ExtensionTaskViewModel { KindId = kind, Payload = payload, CurrentTaskIndex = index, SelectedTaskDescription = "d" + index };

        private static Task OnSta(Func<Task> action) => StaTestRunner.RunOnStaThreadAsync(action);

        // ---- The dialog ----

        [Fact]
        public async Task ANewTask_StartsWithTheSettingsOfTheKind_AndTheNextFreeIndex()
        {
            await OnSta(() =>
            {
                var tasks = new object[] { Existing("0"), Existing("4") };

                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", "<default/>", tasks);

                Assert.Null(dialog.Original);
                Assert.Equal("a.task", dialog.Draft.KindId);
                Assert.Equal("<default/>", dialog.Draft.Payload);
                Assert.Equal("<default/>", dialog.PayloadText);
                Assert.Equal("5", dialog.Draft.CurrentTaskIndex);
                Assert.Equal(ERROR.Empty, dialog.Draft.SelectedExecuteConditionErrorLevel);
                Assert.Equal("The Task", dialog.KindDisplayName);
                Assert.True(dialog.IsKindInstalled);
                Assert.False(dialog.IsKindMissing);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task ANewTaskInAnEmptyProject_GetsTheIndexZero()
        {
            await OnSta(() =>
            {
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", string.Empty, Array.Empty<object>());

                Assert.Equal("0", dialog.Draft.CurrentTaskIndex);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task ATaskThatIsChanged_IsEditedAsACopy_AndTheOriginalIsLeftAloneUntilTheDialogIsConfirmed()
        {
            await OnSta(() =>
            {
                var original = Existing("2", "<p/>");
                original.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                original.SelectedExecuteConditionTaskIndex = "1";

                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), original, null, null, new object[] { Existing("1"), original });

                Assert.Same(original, dialog.Original);
                Assert.NotSame(original, dialog.Draft);
                Assert.Equal("a.task", dialog.Draft.KindId);
                Assert.Equal("<p/>", dialog.Draft.Payload);
                Assert.Equal("d2", dialog.Draft.SelectedTaskDescription);
                Assert.Equal("2", dialog.Draft.CurrentTaskIndex);
                Assert.Equal(ERROR.NoError, dialog.Draft.SelectedExecuteConditionErrorLevel);
                Assert.Equal("1", dialog.Draft.SelectedExecuteConditionTaskIndex);

                dialog.Draft.CurrentTaskIndex = "9";
                dialog.Draft.SelectedTaskDescription = "changed";
                dialog.PayloadText = "<changed/>";

                Assert.Equal("2", original.CurrentTaskIndex);
                Assert.Equal("d2", original.SelectedTaskDescription);
                Assert.Equal("<p/>", original.Payload);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheIndexOfTheTaskThatIsChanged_IsNotADuplicateOfItself_ButOfAnotherTaskIs()
        {
            await OnSta(() =>
            {
                var original = Existing("2");
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), original, null, null, new object[] { Existing("1"), original });

                Assert.True(dialog.Draft.IsValidSelectedTaskIndex);

                dialog.Draft.CurrentTaskIndex = "1";

                Assert.False(dialog.Draft.IsValidSelectedTaskIndex);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task AKindWithAnEditor_ShowsIt_AndTheSettingsComeFromIt()
        {
            await OnSta(async () =>
            {
                var task = new EditorTask();
                var dialog = new ExtensionTaskDialogViewModel(RegistryOf(task), null, "a.task", "<default/>", Array.Empty<object>());

                Assert.True(dialog.HasEditor);
                Assert.False(dialog.HasNoEditor);
                Assert.Same(task.Editors.Single().Box, dialog.EditorView);
                Assert.Equal("<default/>", task.Editors.Single().Box.Text);

                task.Editors.Single().Box.Text = "<from-the-editor/>";
                dialog.PayloadText = "<ignored/>";

                Assert.True(await dialog.PrepareAsync());
                Assert.Equal("<from-the-editor/>", dialog.Draft.Payload);
                Assert.Equal(string.Empty, dialog.StatusText);
            });
        }

        [Fact]
        public async Task AKindWithoutAnEditor_EditsTheSettingsAsText()
        {
            await OnSta(async () =>
            {
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", "<default/>", Array.Empty<object>());

                Assert.False(dialog.HasEditor);
                Assert.True(dialog.HasNoEditor);
                Assert.Null(dialog.EditorView);

                dialog.PayloadText = "<typed/>";

                Assert.True(await dialog.PrepareAsync());
                Assert.Equal("<typed/>", dialog.Draft.Payload);
            });
        }

        [Fact]
        public async Task AnEditorThatCannotBeMade_LeavesTheTextToEdit()
        {
            await OnSta(() =>
            {
                var task = new EditorTask { Make = _ => throw new InvalidOperationException("secret-0123456789ABCDEF") };

                using var logs = CapturedLogs.Install();
                var dialog = new ExtensionTaskDialogViewModel(RegistryOf(task), null, "a.task", "<default/>", Array.Empty<object>());

                Assert.False(dialog.HasEditor);
                Assert.Equal("<default/>", dialog.PayloadText);
                Assert.Contains(logs.From(nameof(ExtensionTaskRegistry)), e => e.RenderMessage().Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
                Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task AnEditorWithoutAControl_IsNoEditor_AndTheSettingsAreTheText()
        {
            await OnSta(async () =>
            {
                var task = new EditorTask { Make = _ => new ViewlessEditor() };

                var dialog = new ExtensionTaskDialogViewModel(RegistryOf(task), null, "a.task", string.Empty, Array.Empty<object>());
                dialog.PayloadText = "<typed/>";

                Assert.False(dialog.HasEditor);
                Assert.True(await dialog.PrepareAsync());
                Assert.Equal("<typed/>", dialog.Draft.Payload);   // not what the editor without a control would say (nothing)
            });
        }

        [Fact]
        public async Task AnEditorThatFailsWhenAskedForTheSettings_KeepsTheDialogOpen_AndTheSettingsAsTheyWere()
        {
            await OnSta(async () =>
            {
                var task = new EditorTask { Make = payload => new TextEditor(payload) { Read = () => throw new InvalidOperationException("secret-0123456789ABCDEF") } };
                using var logs = CapturedLogs.Install();
                var dialog = new ExtensionTaskDialogViewModel(RegistryOf(task), null, "a.task", "<default/>", Array.Empty<object>());

                Assert.False(await dialog.PrepareAsync());

                Assert.Equal(ResourceLoader.GetResource("textBoxStatusExtensionTaskEditorFailed"), dialog.StatusText);
                Assert.Equal("<default/>", dialog.Draft.Payload);
                Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain("secret-0123456789ABCDEF", text, StringComparison.Ordinal));
            });
        }

        [Fact]
        public async Task SettingsThatAProjectCannotKeep_AreRefused_WithAMessage()
        {
            await OnSta(async () =>
            {
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", "<default/>", Array.Empty<object>());
                dialog.PayloadText = "bell\u0007";

                Assert.False(await dialog.PrepareAsync());

                Assert.Equal(ResourceLoader.GetResource("textBoxStatusExtensionTaskPayloadInvalid"), dialog.StatusText);
                Assert.Equal("<default/>", dialog.Draft.Payload);
            });
        }

        [Fact]
        public async Task SettingsThatTheKindRefuses_AreShownAsTheKindSaidIt_AndTheDialogStaysOpen()
        {
            await OnSta(async () =>
            {
                var task = new ExtensionTaskRegistryTests.ScriptedTask { ValidateWith = payload => payload == "good" ? null : "The text is wrong." };
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(task), null, "a.task", string.Empty, Array.Empty<object>());

                dialog.PayloadText = "bad";
                Assert.False(await dialog.PrepareAsync());
                Assert.Equal("The text is wrong.", dialog.StatusText);

                dialog.PayloadText = "good";
                Assert.True(await dialog.PrepareAsync());
                Assert.Equal(string.Empty, dialog.StatusText);
                Assert.Equal("good", dialog.Draft.Payload);
            });
        }

        [Fact]
        public async Task ARefusalWithoutAText_SaysThatTheSettingsCannotBeUsed()
        {
            await OnSta(async () =>
            {
                var task = new ExtensionTaskRegistryTests.ScriptedTask { ValidateWith = _ => "   " };
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(task), null, "a.task", string.Empty, Array.Empty<object>());

                Assert.False(await dialog.PrepareAsync());
                Assert.Equal(ResourceLoader.GetResource("textBoxStatusExtensionTaskSettingsInvalid"), dialog.StatusText);
            });
        }

        [Fact]
        public async Task ATaskOfAKindThatIsNotInstalled_KeepsItsSettingsAsTheyAre_AndCanBeConfirmedWithoutAKind()
        {
            await OnSta(async () =>
            {
                var original = Existing("1", "{\"from\":\"another pc\"}", "only.on.another.pc");
                var dialog = new ExtensionTaskDialogViewModel(ExtensionTaskRegistry.Empty, original, null, null, new object[] { original });

                Assert.True(dialog.IsKindMissing);
                Assert.False(dialog.HasEditor);
                Assert.Equal("only.on.another.pc", dialog.KindDisplayName);
                Assert.Equal("{\"from\":\"another pc\"}", dialog.PayloadText);

                Assert.True(await dialog.PrepareAsync());
                Assert.Equal("{\"from\":\"another pc\"}", dialog.Draft.Payload);
                Assert.Equal("only.on.another.pc", dialog.Draft.KindId);
            });
        }

        [Fact]
        public async Task SettingsOfNothingButWhiteSpace_AreTheEmptySettings()
        {
            await OnSta(async () =>
            {
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", "<default/>", Array.Empty<object>());
                dialog.PayloadText = "  \n  ";

                Assert.True(await dialog.PrepareAsync());
                Assert.Equal(string.Empty, dialog.Draft.Payload);
            });
        }

        [Fact]
        public async Task TheButtons_ConfirmAndCancel_AndAWindowThatIsClosedByTheSystemCloses()
        {
            await OnSta(async () =>
            {
                var dialog = new ExtensionTaskDialogViewModel(PlainRegistry(), null, "a.task", string.Empty, Array.Empty<object>());
                var closing = 0;
                dialog.DialogClosing += (_, _) => closing++;

                await dialog.OKCommand.ExecuteAsync(null);
                dialog.CancelCommand.Execute(null);
                dialog.RequestClose();

                Assert.Equal(3, closing);

                var confirmed = 0;
                var cancelled = 0;
                var closedBySystem = 0;
                dialog.OnOk = _ => { confirmed++; return Task.CompletedTask; };
                dialog.OnCancel = _ => cancelled++;
                dialog.OnCloseRequest = _ => closedBySystem++;

                await dialog.OKCommand.ExecuteAsync(null);
                dialog.CancelCommand.Execute(null);
                dialog.RequestClose();

                Assert.Equal((1, 1, 1), (confirmed, cancelled, closedBySystem));
                Assert.Equal(3, closing);
            });
        }

        // ---- The list of tasks and the texts ----

        [Theory]
        [InlineData("ext:nfc.read-ndef", "nfc.read-ndef")]
        [InlineData("ext:a", "a")]
        [InlineData("ext:", "")]
        public void TheListOfTasks_ShowsTheKindOfATaskOfAnExtensionByItsId(string typeName, string shown)
        {
            using var loader = new ResourceLoader();

            Assert.Equal(shown, loader.Convert(typeName, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void TheKindOfATaskOfAnExtension_IsWhatTheColumnOfTheListShows()
        {
            using var loader = new ResourceLoader();
            var task = new ExtensionTaskViewModel { KindId = "nfc.read-ndef" };

            Assert.Equal("nfc.read-ndef", loader.Convert(task.SelectedTaskType, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));
        }

        [Theory]
        [InlineData("menuItemCreateExtensionTaskHeader")]
        [InlineData("windowCaptionAddEditExtensionTask")]
        [InlineData("labelContentExtensionTaskKind")]
        [InlineData("groupBoxHeaderExtensionTaskSettings")]
        [InlineData("labelContentExtensionTaskMissing")]
        [InlineData("textBoxStatusExtensionTaskPayloadInvalid")]
        [InlineData("textBoxStatusExtensionTaskEditorFailed")]
        [InlineData("textBoxStatusExtensionTaskSettingsInvalid")]
        [InlineData("textBoxStatusExtensionTaskOriginalGone")]
        public void TheTextsOfTheDialog_ExistInBothLanguages(string key)
        {
            foreach (var manifest in new[] { "Manifest.en.resx", "Manifest.de.resx" })
            {
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "RFiDGear", "Resources", manifest);
                var text = System.Xml.Linq.XDocument.Load(path).Descendants("data").Single(data => (string?)data.Attribute("name") == key).Element("value")!.Value;

                Assert.False(string.IsNullOrWhiteSpace(text));
            }
        }

        private sealed class ViewlessEditor : IExtensionTaskEditor
        {
            public FrameworkElement View => null!;

            public string GetPayload() => string.Empty;
        }

        // ---- The factory: what confirming does to the project ----

        private static (TaskDialogFactory Factory, ChipTaskHandlerModel Project, ObservableCollection<IDialogViewModel> Dialogs, List<string> Calls) FactoryWith(
            ExtensionTaskRegistry registry, ITaskListEditGate? gate = null, params object[] tasks)
        {
            var calls = new List<string>();
            var factory = new TaskDialogFactory(() => calls.Add("changed"), () => calls.Add("activated"), _ => { }, gate ?? new OpenTaskListEditGate(), registry);
            var project = new ChipTaskHandlerModel();

            foreach (var task in tasks)
            {
                project.TaskCollection.Add(task);
            }

            return (factory, project, new ObservableCollection<IDialogViewModel>(), calls);
        }

        [Fact]
        public async Task ConfirmingANewTask_AddsItInTheOrderOfTheIndexes_AndClosesTheDialog()
        {
            await OnSta(async () =>
            {
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), null, Existing("0"), Existing("5"));
                var dialog = factory.CreateExtensionTaskDialog(null, "a.task", "<default/>", project, dialogs);
                var closed = 0;
                dialog.DialogClosing += (_, _) => closed++;
                dialog.Draft.CurrentTaskIndex = "3";
                dialog.PayloadText = "<typed/>";

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Equal(new[] { "0", "3", "5" }, project.TaskCollection.Cast<ExtensionTaskViewModel>().Select(task => task.CurrentTaskIndex));
                var added = project.TaskCollection.Cast<ExtensionTaskViewModel>().Single(task => task.CurrentTaskIndex == "3");
                Assert.Equal("<typed/>", added.Payload);

                // Once it is in the project its indexes are checked against the project, not against the dialog's copy of the list.
                Assert.Same(project.TaskCollection, added.AvailableTasks);
                Assert.Equal(1, closed);
                Assert.Equal(new[] { "changed", "activated" }, calls);
                Assert.Empty(dialogs);
            });
        }

        [Fact]
        public async Task ConfirmingATaskThatIsChanged_ReplacesTheOriginalByTheCopy_AndLeavesTheOthersAlone()
        {
            await OnSta(async () =>
            {
                var first = Existing("1");
                var original = Existing("2", "<old/>");
                var last = Existing("3");
                var (factory, project, dialogs, _) = FactoryWith(PlainRegistry(), null, first, original, last);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);
                dialog.PayloadText = "<new/>";
                dialog.Draft.SelectedTaskDescription = "now";

                await dialog.OKCommand.ExecuteAsync(null);

                var tasks = project.TaskCollection.Cast<ExtensionTaskViewModel>().ToArray();
                Assert.Equal(3, tasks.Length);
                Assert.Same(first, tasks[0]);
                Assert.Same(last, tasks[2]);
                Assert.NotSame(original, tasks[1]);
                Assert.Equal("<new/>", tasks[1].Payload);
                Assert.Equal("now", tasks[1].SelectedTaskDescription);
                Assert.Equal("<old/>", original.Payload);
            });
        }

        [Fact]
        public async Task ChangingTheIndexOfATask_MovesItToItsPlace()
        {
            await OnSta(async () =>
            {
                var original = Existing("1");
                var (factory, project, dialogs, _) = FactoryWith(PlainRegistry(), null, original, Existing("2"), Existing("3"));
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);
                dialog.Draft.CurrentTaskIndex = "7";

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Equal(new[] { "2", "3", "7" }, project.TaskCollection.Cast<ExtensionTaskViewModel>().Select(task => task.CurrentTaskIndex));
            });
        }

        [Fact]
        public async Task AnIndexThatAnotherTaskHas_IsRefused_WithAMessage_AndNothingChanges()
        {
            await OnSta(async () =>
            {
                var original = Existing("2");
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), null, Existing("1"), original);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);
                var closed = 0;
                dialog.DialogClosing += (_, _) => closed++;
                dialog.Draft.CurrentTaskIndex = "1";

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Equal(2, project.TaskCollection.Count);
                Assert.Contains(original, project.TaskCollection);
                Assert.Equal(0, closed);
                Assert.Empty(calls);
                Assert.IsType<CustomDialogViewModel>(Assert.Single(dialogs));
            });
        }

        [Fact]
        public async Task AConditionThatPointsAtNoTask_IsRefused_AndNothingChanges()
        {
            await OnSta(async () =>
            {
                var (factory, project, dialogs, _) = FactoryWith(PlainRegistry(), null, Existing("0"));
                var dialog = factory.CreateExtensionTaskDialog(null, "a.task", string.Empty, project, dialogs);
                dialog.Draft.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                dialog.Draft.SelectedExecuteConditionTaskIndex = "42";

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Single(project.TaskCollection);
                Assert.Single(dialogs);
            });
        }

        [Fact]
        public async Task WhileTheTaskListMayNotBeChanged_NothingChanges_AndTheDialogStaysOpen()
        {
            await OnSta(async () =>
            {
                var gate = new RefusingTaskListEditGate();
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), gate, Existing("0"));
                var dialog = factory.CreateExtensionTaskDialog(null, "a.task", string.Empty, project, dialogs);
                var closed = 0;
                dialog.DialogClosing += (_, _) => closed++;

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Equal(1, gate.Attempts);
                Assert.Single(project.TaskCollection);
                Assert.Equal(0, closed);
                Assert.Empty(calls);
            });
        }

        [Fact]
        public async Task SettingsThatDoNotCheckOut_NeverReachTheGate_NorTheProject()
        {
            await OnSta(async () =>
            {
                var gate = new RefusingTaskListEditGate();
                var task = new ExtensionTaskRegistryTests.ScriptedTask { ValidateWith = _ => "no" };
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(task), gate);
                var dialog = factory.CreateExtensionTaskDialog(null, "a.task", string.Empty, project, dialogs);

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Equal(0, gate.Attempts);
                Assert.Empty(project.TaskCollection);
                Assert.Empty(calls);
                Assert.Equal("no", dialog.StatusText);
            });
        }

        [Fact]
        public async Task Cancelling_ChangesNothing_AndClosesTheDialog()
        {
            await OnSta(() =>
            {
                var original = Existing("2", "<old/>");
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), null, original);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);
                var closed = 0;
                dialog.DialogClosing += (_, _) => closed++;
                dialog.PayloadText = "<ignored/>";
                dialog.Draft.CurrentTaskIndex = "9";

                dialog.CancelCommand.Execute(null);
                dialog.RequestClose();

                Assert.Equal(2, closed);
                Assert.Same(original, Assert.Single(project.TaskCollection));
                Assert.Equal("<old/>", original.Payload);
                Assert.Equal("2", original.CurrentTaskIndex);
                Assert.Equal(new[] { "activated", "activated" }, calls);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task ACancelWhileTheKindChecksTheSettings_IsNotUndoneByTheAnswer()
        {
            await OnSta(async () =>
            {
                var entered = new ManualResetEventSlim();
                var release = new ManualResetEventSlim();
                var task = new ExtensionTaskRegistryTests.ScriptedTask
                {
                    ValidateWith = _ =>
                    {
                        entered.Set();
                        release.Wait(TimeSpan.FromSeconds(30));

                        return null;
                    }
                };
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(task));
                var dialog = factory.CreateExtensionTaskDialog(null, "a.task", string.Empty, project, dialogs);

                var confirming = dialog.OKCommand.ExecuteAsync(null);
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                dialog.CancelCommand.Execute(null);   // the dialog is not modal: the user can cancel while the answer is awaited
                release.Set();
                await confirming;

                // The check said yes after the user had said no: nothing is added, and the dialog is not closed a second time.
                Assert.Empty(project.TaskCollection);
                Assert.Equal(new[] { "activated" }, calls);
                Assert.True(dialog.IsClosed);
            });
        }

        [Fact]
        public async Task AnEditThatLeavesAConditionOnTheOldIndexOfTheTask_IsRefused_AndNothingChanges()
        {
            await OnSta(async () =>
            {
                var original = Existing("1");
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), null, original);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);

                // The task gets the index 2 and is made to depend on "task 1", which is itself and is gone after the change.
                dialog.Draft.CurrentTaskIndex = "2";
                dialog.Draft.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                dialog.Draft.SelectedExecuteConditionTaskIndex = "1";

                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Same(original, Assert.Single(project.TaskCollection));
                Assert.Equal("1", original.CurrentTaskIndex);
                Assert.IsType<CustomDialogViewModel>(Assert.Single(dialogs));
                Assert.False(dialog.IsClosed);
                Assert.Empty(calls);
            });
        }

        [Fact]
        public async Task AnEditThatKeepsItsIndex_AndNamesAnotherTaskInItsCondition_IsAccepted()
        {
            await OnSta(async () =>
            {
                var gate = Existing("0");
                var original = Existing("1");
                var (factory, project, dialogs, _) = FactoryWith(PlainRegistry(), null, gate, original);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);
                dialog.Draft.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                dialog.Draft.SelectedExecuteConditionTaskIndex = "0";

                await dialog.OKCommand.ExecuteAsync(null);

                var tasks = project.TaskCollection.Cast<ExtensionTaskViewModel>().ToArray();
                Assert.Equal(2, tasks.Length);
                Assert.Equal("0", tasks[1].SelectedExecuteConditionTaskIndex);
                Assert.Empty(dialogs);
            });
        }

        [Fact]
        public async Task ATaskThatWasRemovedWhileTheDialogWasOpen_IsNotBroughtBackByConfirming()
        {
            await OnSta(async () =>
            {
                var original = Existing("1");
                var other = Existing("2");
                var (factory, project, dialogs, calls) = FactoryWith(PlainRegistry(), null, original, other);
                var dialog = factory.CreateExtensionTaskDialog(original, "a.task", string.Empty, project, dialogs);

                project.TaskCollection.Remove(original);   // the user deleted it, or opened another project, with the dialog still open
                await dialog.OKCommand.ExecuteAsync(null);

                Assert.Same(other, Assert.Single(project.TaskCollection));
                Assert.False(dialog.IsClosed);
                Assert.Equal(ResourceLoader.GetResource("textBoxStatusExtensionTaskOriginalGone"), dialog.StatusText);
                Assert.Empty(calls);
            });
        }

        [Fact]
        public async Task AFactoryWithoutKinds_StillEditsATaskOfAKindThatIsNotInstalled()
        {
            await OnSta(async () =>
            {
                var original = Existing("1", "{\"x\":1}", "only.on.another.pc");
                var factory = new TaskDialogFactory(() => { }, () => { }, _ => { }, new OpenTaskListEditGate());
                var project = new ChipTaskHandlerModel();
                project.TaskCollection.Add(original);
                var dialog = factory.CreateExtensionTaskDialog(original, "only.on.another.pc", string.Empty, project, new ObservableCollection<IDialogViewModel>());
                dialog.Draft.SelectedTaskDescription = "renamed";

                await dialog.OKCommand.ExecuteAsync(null);

                var task = Assert.IsType<ExtensionTaskViewModel>(Assert.Single(project.TaskCollection));
                Assert.Equal("renamed", task.SelectedTaskDescription);
                Assert.Equal("{\"x\":1}", task.Payload);
                Assert.Equal("only.on.another.pc", task.KindId);
            });
        }
    }
}
