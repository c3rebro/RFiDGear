using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.Input;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Models;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.ViewModel;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

using static RFiDGear.Tests.CardCheckAssistant.ViewModelTestSupport;

namespace RFiDGear.Tests.Reader
{
    /// <summary>
    /// The main window and the reader scan of an extension, with the real view model and a scripted reader: its reads go
    /// through the same gate as a scan, they feed the picture the extensions see, and a run that meets a scan waits.
    /// These tests need the same things as the other tests that build a main window (a reachable update server).
    /// </summary>
    [Collection("SettingsFileAccess")]
    public class MainWindowReaderTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static GenericChipModel LfCard(string uid) => new GenericChipModel(uid, CARD_TYPE.EM4102);

        private static async Task Within(Task task)
        {
            var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(20)));
            Assert.Same(task, finished);
            await task;
        }

        private static async Task WithViewModel(Func<MainWindowViewModel, ScriptedReadProvider, ExtensionOperationCoordinator, Task> test, RFiDGear.Services.ExtensionTasks.ExtensionTaskRegistry? extensionTasks = null, bool realMenus = false)
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var tempRoot = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);
                try
                {
                    var viewModel = await MainWindowViewModelTests.CreateInitializedViewModelAsync(tempRoot, extensionTasks: extensionTasks, realMenus: realMenus);
                    var provider = new ScriptedReadProvider();
                    var coordinator = (ExtensionOperationCoordinator)typeof(MainWindowViewModel).GetField("_coordinator", Private)!.GetValue(viewModel)!;
                    using (ReaderDeviceScope.Use(provider))
                    {
                        await test(viewModel, provider, coordinator);
                    }
                }
                finally
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            });
        }

        [Fact]
        public async Task TheReadButton_PutsTheCardInTheTree_PublishesItToExtensions_AndRaisesTheEventOnlyForAChange()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                var events = 0;
                viewModel.ExtensionHost.Reader.ReaderStateChanged += (_, _) => events++;
                provider.Script(ERROR.NoError, LfCard("0123456789"));
                provider.Script(ERROR.NoError, LfCard("0123456789"));

                await viewModel.ReadChipCommand.ExecuteAsync(null);

                Assert.Equal(1, events);
                Assert.Contains(viewModel.TreeViewParentNodes, node => node.UID == "0123456789");
                Assert.False(viewModel.ReaderGate.IsHeld);

                // What the host holds is the picture of that read, not a live look at the shared chip.
                provider.GenericChip = new GenericChipModel();
                Assert.Equal("0123456789", Assert.Single(viewModel.ExtensionHost.Reader.CurrentSnapshot.Credentials).Uid);

                await viewModel.ReadChipCommand.ExecuteAsync(null);

                Assert.Equal(1, events);
            });
        }

        [Fact]
        public async Task TheReadButton_WaitsForAScanThatHoldsTheReader_AndThenReads()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                provider.Script(ERROR.NoError, LfCard("0123456789"));
                Assert.True(viewModel.ReaderGate.TryEnter());

                var read = viewModel.ReadChipCommand.ExecuteAsync(null);
                Assert.False(read.IsCompleted);
                Assert.Equal(0, provider.ReadCount);

                viewModel.ReaderGate.Exit();
                await read;

                Assert.Equal(1, provider.ReadCount);
                Assert.False(viewModel.ReaderGate.IsHeld);
            });
        }

        [Fact]
        public async Task AReadThatThrows_GivesTheReaderBack()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                provider.Script(ERROR.NoError, failure: new InvalidOperationException("The reader failed."));

                await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.ReadChipCommand.ExecuteAsync(null));

                Assert.Equal(1, provider.ReadCount);
                Assert.False(viewModel.ReaderGate.IsHeld);
            });
        }

        [Fact]
        public async Task AReadThatMeetsAChangeOfTheReader_IsNotPublished_SoNoSecondEventFollows()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                provider.Script(ERROR.NoError, LfCard("0123456789"), hold.Task);
                var events = 0;
                viewModel.ExtensionHost.Reader.ReaderStateChanged += (_, _) => events++;

                var read = viewModel.ReadChipCommand.ExecuteAsync(null);
                await Within(provider.ReadStarted(1));
                ((HeadlessExtensionHost)viewModel.ExtensionHost).NotifyReaderStateChanged();
                hold.SetResult(true);
                await read;

                Assert.Equal(1, events);

                // And nothing was stored either: with the chip gone, the host shows what the reader shows now.
                provider.GenericChip = new GenericChipModel();
                Assert.False(viewModel.ExtensionHost.Reader.CurrentSnapshot.HasCard);
            });
        }

        [Fact]
        public async Task AChangeOfTheReader_BetweenTheStoreAndTheAnnouncement_LeavesTheEventToTheChangeOfTheReader()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                provider.Script(ERROR.NoError, LfCard("0123456789"));
                var events = 0;
                viewModel.ExtensionHost.Reader.ReaderStateChanged += (_, _) => events++;

                // The command sets IsReaderBusy to false just before it announces the picture it stored.
                var changed = false;
                viewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(viewModel.IsReaderBusy) && viewModel.IsReaderBusy == false && !changed)
                    {
                        changed = true;
                        ((HeadlessExtensionHost)viewModel.ExtensionHost).NotifyReaderStateChanged();
                    }
                };

                await viewModel.ReadChipCommand.ExecuteAsync(null);

                Assert.True(changed);
                Assert.Equal(1, events);
            });
        }

        [Fact]
        public async Task AHandlerOfTheEventOfTheReadButton_MayScanAgain_BecauseTheReadHasLetGoOfTheReader()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                provider.Script(ERROR.NoError, LfCard("0123456789"));
                provider.Script(ERROR.NoError, LfCard("0123456789"));
                Task<ReaderSnapshot>? scan = null;
                viewModel.ExtensionHost.Reader.ReaderStateChanged += (_, _) => scan ??= viewModel.ExtensionHost.Reader.ScanAsync();

                await viewModel.ReadChipCommand.ExecuteAsync(null);

                Assert.NotNull(scan);
                Assert.Equal(ReaderScanState.Ready, (await scan!).State);
                Assert.Equal(2, provider.ReadCount);
            });
        }

        [Fact]
        public async Task TheHostOfTheMainWindow_ScansWithTheGateOfTheMainWindow()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                Assert.True(viewModel.ReaderGate.TryEnter());

                var snapshot = await viewModel.ExtensionHost.Reader.ScanAsync();

                Assert.Equal(ReaderScanState.Busy, snapshot.State);
                Assert.Equal(0, provider.ReadCount);
                viewModel.ReaderGate.Exit();
            });
        }

        [Fact]
        public async Task TheTimerTick_SkipsItsRead_WhileTheReaderIsHeld_AndReadsAndGivesItBackOtherwise()
        {
            await WithViewModel(async (viewModel, provider, _) =>
            {
                var tick = typeof(MainWindowViewModel).GetMethod("UpdateChip", Private)!;

                // The clock only has an effect while automatic mode is on (it is off until it is asked for).
                viewModel.AutoMode.TryStart(requireReady: false, keepApplicationOpen: false);
                Assert.True(viewModel.ReaderGate.TryEnter());

                tick.Invoke(viewModel, new object?[] { null, EventArgs.Empty });

                Assert.Equal(0, provider.ReadCount);
                Assert.NotEqual(true, viewModel.IsReaderBusy);
                viewModel.ReaderGate.Exit();

                tick.Invoke(viewModel, new object?[] { null, EventArgs.Empty });
                await WaitUntil(() => provider.ReadCount == 1 && !viewModel.ReaderGate.IsHeld, "the tick to read and give the reader back");
                Assert.False(viewModel.IsReaderBusy);
            });
        }

        [Fact]
        public async Task ARunThatMeetsAScan_WaitsForIt_AndThenStarts()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                Assert.True(coordinator.TryBeginScan());

                var start = viewModel.TryBeginExecutionAfterAScanAsync();
                Assert.False(start.IsCompleted);

                coordinator.EndScan();

                Assert.True(await start);
                Assert.True(coordinator.IsExecuting);
                coordinator.EndExecution();
            });
        }

        [Fact]
        public async Task TheWriteOnceCommand_WaitsForAScan_InsteadOfDroppingTheRun()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var tasks = (FakeTaskExecutionService)typeof(MainWindowViewModel).GetField("taskExecutionService", Private)!.GetValue(viewModel)!;
                Assert.True(coordinator.TryBeginScan());

                var run = viewModel.WriteToChipOnceCommand.ExecuteAsync(null);
                Assert.False(run.IsCompleted);
                Assert.Equal(0, tasks.CurrentTaskIndex);

                coordinator.EndScan();
                await Within(run);

                Assert.Equal(1, tasks.CurrentTaskIndex);
                Assert.False(coordinator.IsExecuting);
            });
        }

        [Fact]
        public async Task ARunThatWaitsLongerThanItMay_GivesUp()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                viewModel.MaxWaitForAScan = TimeSpan.FromMilliseconds(100);
                Assert.True(coordinator.TryBeginScan());

                Assert.False(await viewModel.TryBeginExecutionAfterAScanAsync());
                Assert.True(coordinator.IsScanning);
                coordinator.EndScan();
            });
        }

        [Fact]
        public async Task ARunThatMeetsAnotherRun_IsRefusedAtOnce_NotAfterAWait()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                Assert.True(coordinator.TryBeginExecution());

                var start = viewModel.TryBeginExecutionAfterAScanAsync();

                Assert.True(start.IsCompleted);
                Assert.False(await start);
                coordinator.EndExecution();
            });
        }

        // ── changes of the task list are coordinated with runs ──

        private static CommonTaskViewModel FinishedTask() => new CommonTaskViewModel
        {
            CurrentTaskIndex = "1",
            IsTaskCompletedSuccessfully = true,
            CurrentTaskErrorLevel = ERROR.AuthFailure
        };

        [Fact]
        public async Task TheResetAndRemoveCommands_AreRefusedWhileARunIsInProgress_AndTellTheUser()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var task = FinishedTask();
                viewModel.ChipTasks.TaskCollection.Add(task);
                viewModel.SelectedSetupViewModel = task;
                var dialogsBefore = viewModel.Dialogs.Count;
                Assert.True(coordinator.TryBeginExecution());

                var commands = new IAsyncRelayCommand[]
                {
                    viewModel.ResetTaskStatusCommand,
                    viewModel.ResetSelectedTaskStatusCommand,
                    viewModel.ResetReportTaskDirectoryCommand,
                    viewModel.RemoveAllTasksCommand
                };

                foreach (var command in commands)
                {
                    await Within(command.ExecuteAsync(null));
                }

                // A finished task keeps its result (so it cannot run a second time) and stays in the list.
                Assert.True(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.AuthFailure, task.CurrentTaskErrorLevel);
                Assert.Single(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore + commands.Length, viewModel.Dialogs.Count);
                Assert.True(coordinator.IsExecuting);   // the run's slot is not touched
                coordinator.EndExecution();
            });
        }

        // The reset walks every task of the project. An Ultralight task used to stop it with an InvalidCastException, which
        // also stopped the start of a run, as that begins with the reset.
        [Fact]
        public async Task TheResetCommands_ResetAnUltralightTaskToo()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var task = new MifareUltralightSetupViewModel { CurrentTaskIndex = "1" };
                task.IsTaskCompletedSuccessfully = true;
                task.CurrentTaskErrorLevel = ERROR.AuthFailure;
                viewModel.ChipTasks.TaskCollection.Add(task);
                viewModel.SelectedSetupViewModel = task;

                await Within(viewModel.ResetTaskStatusCommand.ExecuteAsync(null));
                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);

                task.IsTaskCompletedSuccessfully = true;
                task.CurrentTaskErrorLevel = ERROR.AuthFailure;
                await Within(viewModel.ResetSelectedTaskStatusCommand.ExecuteAsync(null));
                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);

                Assert.True(coordinator.TryBeginProjectOperation());   // every command gave the slot back
                coordinator.EndProjectOperation();
            });
        }

        [Fact]
        public async Task TheResetAndRemoveCommands_WorkWhenNothingIsRunning_AndGiveTheSlotBack()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var task = FinishedTask();
                viewModel.ChipTasks.TaskCollection.Add(task);
                viewModel.SelectedSetupViewModel = task;
                var dialogsBefore = viewModel.Dialogs.Count;

                await Within(viewModel.ResetTaskStatusCommand.ExecuteAsync(null));
                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);

                task.IsTaskCompletedSuccessfully = true;
                task.CurrentTaskErrorLevel = ERROR.AuthFailure;
                await Within(viewModel.ResetSelectedTaskStatusCommand.ExecuteAsync(null));
                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);

                task.IsTaskCompletedSuccessfully = true;
                await Within(viewModel.ResetReportTaskDirectoryCommand.ExecuteAsync(null));
                Assert.Null(task.IsTaskCompletedSuccessfully);

                await Within(viewModel.RemoveAllTasksCommand.ExecuteAsync(null));
                Assert.Empty(viewModel.ChipTasks.TaskCollection);

                Assert.Equal(dialogsBefore, viewModel.Dialogs.Count);
                Assert.True(coordinator.TryBeginProjectOperation());   // every command gave the slot back
                coordinator.EndProjectOperation();
            });
        }

        [Fact]
        public async Task AResetThatMeetsAScan_WaitsForIt_AndThenResets()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                // The reader timer resets before it starts a run; a scan of an extension must not drop that step.
                var task = FinishedTask();
                viewModel.ChipTasks.TaskCollection.Add(task);
                Assert.True(coordinator.TryBeginScan());

                var reset = viewModel.ResetTaskStatusCommand.ExecuteAsync(null);
                Assert.False(reset.IsCompleted);
                Assert.True(task.IsTaskCompletedSuccessfully);

                coordinator.EndScan();
                await Within(reset);

                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);
                Assert.True(coordinator.TryBeginProjectOperation());
                coordinator.EndProjectOperation();
            });
        }

        [Fact]
        public async Task DeletingTheSelectedTask_IsRefusedWhileARunIsInProgress_AndWorksOtherwise()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var task = FinishedTask();
                viewModel.ChipTasks.TaskCollection.Add(task);
                viewModel.SelectedSetupViewModel = task;
                var dialogsBefore = viewModel.Dialogs.Count;
                Assert.True(coordinator.TryBeginExecution());

                Assert.False(viewModel.TryDeleteSelectedTask());

                Assert.Single(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);   // the user is told
                Assert.True(coordinator.IsExecuting);
                coordinator.EndExecution();

                Assert.True(viewModel.TryDeleteSelectedTask());

                Assert.Empty(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);
                Assert.True(coordinator.TryBeginProjectOperation());   // the slot was given back
                coordinator.EndProjectOperation();
                await Task.CompletedTask;
            });
        }

        // ---- Tasks that extensions add ----

        private static RFiDGear.Services.ExtensionTasks.ExtensionTaskRegistry TwoKinds() =>
            RFiDGear.Services.ExtensionTasks.ExtensionTaskRegistry.Create(new[]
            {
                RFiDGear.Tests.ExtensionTasks.ExtensionTaskRegistryTests.Export("b.write", new RFiDGear.Tests.ExtensionTasks.ExtensionTaskRegistryTests.ScriptedTask { DefaultPayload = () => "<write/>" }, "Write"),
                RFiDGear.Tests.ExtensionTasks.ExtensionTaskRegistryTests.Export("a.read", new RFiDGear.Tests.ExtensionTasks.ExtensionTaskRegistryTests.ScriptedTask { DefaultPayload = () => "<read/>" }, "Read")
            });

        [Fact]
        public async Task TheWindow_OffersTheKindsOfExtensionTasks_ByName_AndNoMenuWithoutAny()
        {
            await WithViewModel(
                (viewModel, _, _) =>
                {
                    Assert.Equal(new[] { "a.read", "b.write" }, viewModel.ExtensionTaskKinds.Select(kind => kind.Id));
                    Assert.Equal(new[] { "Read", "Write" }, viewModel.ExtensionTaskKinds.Select(kind => kind.DisplayName));
                    Assert.True(viewModel.HasExtensionTaskKinds);

                    return Task.CompletedTask;
                },
                TwoKinds());

            await WithViewModel((viewModel, _, _) =>
            {
                Assert.Empty(viewModel.ExtensionTaskKinds);
                Assert.False(viewModel.HasExtensionTaskKinds);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheMenu_IsToldOfTheKinds_WhenTheyAreFound_BecauseTheWindowBindsItBeforeThat()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var tempRoot = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);

                try
                {
                    var (viewModel, initialize) = MainWindowViewModelTests.CreateUninitializedViewModel(tempRoot, null, TwoKinds());
                    var told = new System.Collections.Generic.List<string?>();
                    viewModel.PropertyChanged += (_, e) => told.Add(e.PropertyName);

                    Assert.Empty(viewModel.ExtensionTaskKinds);   // bound before the start-up has found them

                    await initialize(null);

                    Assert.Contains(nameof(MainWindowViewModel.ExtensionTaskKinds), told);
                    Assert.Contains(nameof(MainWindowViewModel.HasExtensionTaskKinds), told);
                    Assert.Equal(2, viewModel.ExtensionTaskKinds.Count);
                }
                finally
                {
                    try
                    {
                        Directory.Delete(tempRoot, true);
                    }
                    catch (IOException)
                    {
                        // A file that is still held is removed with the temporary folder later.
                    }
                }
            });
        }

        [Fact]
        public async Task TheCommandOfAKind_OpensTheDialogOfANewTask_WithTheSettingsThatTheKindMakes()
        {
            await WithViewModel(
                async (viewModel, _, _) =>
                {
                    var before = viewModel.Dialogs.Count;

                    await viewModel.CreateExtensionTaskCommand.ExecuteAsync("b.write");

                    Assert.Equal(before + 1, viewModel.Dialogs.Count);
                    var dialog = Assert.IsType<ExtensionTaskDialogViewModel>(viewModel.Dialogs[^1]);
                    Assert.Null(dialog.Original);
                    Assert.Equal("b.write", dialog.Draft.KindId);
                    Assert.Equal("<write/>", dialog.Draft.Payload);
                    Assert.Equal("Write", dialog.KindDisplayName);
                    Assert.Empty(viewModel.ChipTasks.TaskCollection);
                },
                TwoKinds());
        }

        [Theory]
        [InlineData("not.installed")]
        [InlineData("")]
        [InlineData(null)]
        public async Task TheCommandOfAKindThatIsNotThere_OpensNothing(string? kindId)
        {
            await WithViewModel(
                async (viewModel, _, _) =>
                {
                    var before = viewModel.Dialogs.Count;

                    await viewModel.CreateExtensionTaskCommand.ExecuteAsync(kindId!);

                    Assert.Equal(before, viewModel.Dialogs.Count);
                },
                TwoKinds());
        }

        [Fact]
        public async Task ConfirmingTheDialogOfANewTask_AddsTheTaskToTheProject_AndTheListIsTold()
        {
            await WithViewModel(
                async (viewModel, _, coordinator) =>
                {
                    var refreshed = false;
                    viewModel.PropertyChanged += (_, e) => refreshed |= e.PropertyName == nameof(MainWindowViewModel.ChipTasks);
                    await viewModel.CreateExtensionTaskCommand.ExecuteAsync("a.read");
                    var dialog = Assert.IsType<ExtensionTaskDialogViewModel>(viewModel.Dialogs[^1]);
                    dialog.Draft.SelectedTaskDescription = "reads the tag";

                    await dialog.OKCommand.ExecuteAsync(null);

                    var task = Assert.IsType<ExtensionTaskViewModel>(Assert.Single(viewModel.ChipTasks.TaskCollection));
                    Assert.Equal("a.read", task.KindId);
                    Assert.Equal("<read/>", task.Payload);
                    Assert.Equal("reads the tag", task.SelectedTaskDescription);
                    Assert.Equal("0", task.CurrentTaskIndex);
                    Assert.True(refreshed);
                    Assert.True(coordinator.TryBeginProjectOperation());   // the edit slot was given back
                    coordinator.EndProjectOperation();
                },
                TwoKinds());
        }

        [Fact]
        public async Task ConfirmingTheDialogWhileARunIsInProgress_ChangesNothing_AndTellsTheUser()
        {
            await WithViewModel(
                async (viewModel, _, coordinator) =>
                {
                    await viewModel.CreateExtensionTaskCommand.ExecuteAsync("a.read");
                    var dialog = Assert.IsType<ExtensionTaskDialogViewModel>(viewModel.Dialogs[^1]);
                    var dialogsBefore = viewModel.Dialogs.Count;
                    Assert.True(coordinator.TryBeginExecution());

                    await dialog.OKCommand.ExecuteAsync(null);

                    Assert.Empty(viewModel.ChipTasks.TaskCollection);
                    Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);   // the user is told that the list is busy
                    coordinator.EndExecution();
                },
                TwoKinds());
        }

        [Fact]
        public async Task ChangingASelectedTaskOfAnExtension_OpensTheDialogOfThatTask()
        {
            await WithViewModel(
                async (viewModel, _, _) =>
                {
                    var task = new ExtensionTaskViewModel { KindId = "a.read", Payload = "<kept/>", CurrentTaskIndex = "4" };
                    viewModel.ChipTasks.TaskCollection.Add(task);
                    viewModel.SelectedSetupViewModel = task;
                    var before = viewModel.Dialogs.Count;

                    await viewModel.GetAddEditCommand.ExecuteAsync(null);

                    Assert.Equal(before + 1, viewModel.Dialogs.Count);
                    var dialog = Assert.IsType<ExtensionTaskDialogViewModel>(viewModel.Dialogs[^1]);
                    Assert.Same(task, dialog.Original);
                    Assert.Equal("<kept/>", dialog.Draft.Payload);
                    Assert.Equal("4", dialog.Draft.CurrentTaskIndex);
                },
                TwoKinds());
        }

        [Fact]
        public async Task ChangingASelectedTaskOfAKindThatIsNotInstalled_OpensTheDialogToo_WithTheSettingsAsText()
        {
            await WithViewModel((viewModel, _, _) =>
            {
                var task = new ExtensionTaskViewModel { KindId = "only.on.another.pc", Payload = "{\"x\":1}", CurrentTaskIndex = "0" };
                viewModel.ChipTasks.TaskCollection.Add(task);
                viewModel.SelectedSetupViewModel = task;

                viewModel.GetAddEditCommand.Execute(null);

                var dialog = Assert.IsType<ExtensionTaskDialogViewModel>(viewModel.Dialogs[^1]);
                Assert.True(dialog.IsKindMissing);
                Assert.Equal("{\"x\":1}", dialog.PayloadText);

                return Task.CompletedTask;
            });
        }
        [Fact]
        public async Task TheNfcType4Tasks_AreAddedAfterTheTasksOfTheProject_AndTheUserIsToldTheirIndexes()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                viewModel.ChipTasks.TaskCollection.Add(FinishedTask());
                var dialogsBefore = viewModel.Dialogs.Count;
                var refreshed = false;
                viewModel.PropertyChanged += (_, e) => refreshed |= e.PropertyName == nameof(MainWindowViewModel.ChipTasks);

                Assert.True(viewModel.TryAddType4TagTasks(out var first));

                Assert.True(refreshed);   // the tree of tasks is told
                Assert.Equal(2, first);
                Assert.Equal(1 + Type4TagPreset.TaskCount, viewModel.ChipTasks.TaskCollection.Count);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);
                var message = Assert.IsType<MessageBoxViewModel>(viewModel.Dialogs[^1]);
                Assert.Contains("2 ", message.Message, StringComparison.Ordinal);
                Assert.Contains(" 6", message.Message, StringComparison.Ordinal);
                Assert.True(coordinator.TryBeginProjectOperation());   // the slot was given back
                coordinator.EndProjectOperation();
                await Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheNfcType4Tasks_AreRefusedWhileARunIsInProgress_AndNothingIsAdded()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var dialogsBefore = viewModel.Dialogs.Count;
                Assert.True(coordinator.TryBeginExecution());

                Assert.False(viewModel.TryAddType4TagTasks(out var first));

                Assert.Equal(-1, first);
                Assert.Empty(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);   // the user is told that the list is busy, not that tasks were added
                coordinator.EndExecution();

                Assert.True(viewModel.TryAddType4TagTasks(out var second));
                Assert.Equal(0, second);
                Assert.Equal(Type4TagPreset.TaskCount, viewModel.ChipTasks.TaskCollection.Count);
                await Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheNfcType4Tasks_AreRefusedWithAMessage_WhenATaskHasAnIndexThatLeavesNoRoom()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var high = new MifareDesfireSetupViewModel { CurrentTaskIndex = (int.MaxValue - 4).ToString() };
                viewModel.ChipTasks.TaskCollection.Add(high);
                var dialogsBefore = viewModel.Dialogs.Count;

                Assert.False(viewModel.TryAddType4TagTasks(out var first));

                Assert.Equal(-1, first);
                Assert.Single(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);
                var message = Assert.IsType<MessageBoxViewModel>(viewModel.Dialogs[^1]);
                Assert.Equal(ResourceLoader.GetResource("messageBoxNfcType4TasksNoRoomMessage"), message.Message);
                Assert.True(coordinator.TryBeginProjectOperation());   // the slot was given back
                coordinator.EndProjectOperation();
                await Task.CompletedTask;
            });
        }

        [Theory]
        [InlineData("menuItemAddNfcType4Tasks")]
        [InlineData("messageBoxNfcType4TasksNoRoomMessage")]
        [InlineData("messageBoxNfcType4TasksAddedCaption")]
        [InlineData("messageBoxNfcType4TasksAddedMessage")]
        public void TheTextsOfThePreset_ExistInBothLanguages(string key)
        {
            foreach (var manifest in new[] { "Manifest.en.resx", "Manifest.de.resx" })
            {
                var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "RFiDGear", "Resources", manifest);
                var text = System.Xml.Linq.XDocument.Load(path).Descendants("data").Single(data => (string?)data.Attribute("name") == key).Element("value")!.Value;

                Assert.False(string.IsNullOrWhiteSpace(text));

                if (key == "messageBoxNfcType4TasksAddedMessage")
                {
                    Assert.Contains("{0}", text, StringComparison.Ordinal);
                    Assert.Contains("{1}", text, StringComparison.Ordinal);
                }
            }
        }

        [Fact]
        public async Task DeletingASelectionThatIsNotInTheTaskList_IsNotReportedAsRemoved()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                viewModel.ChipTasks.TaskCollection.Add(FinishedTask());
                viewModel.SelectedSetupViewModel = FinishedTask();   // a task that the list does not hold
                var dialogsBefore = viewModel.Dialogs.Count;

                Assert.False(viewModel.TryDeleteSelectedTask());

                Assert.Single(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(dialogsBefore, viewModel.Dialogs.Count);   // the edit was admitted: nobody is told it is busy
                Assert.True(coordinator.TryBeginProjectOperation());   // and the slot was given back
                coordinator.EndProjectOperation();
                await Task.CompletedTask;
            });
        }

        [Fact]
        public async Task ConfirmingTheCommonTaskDialog_IsRefusedWhileARunIsInProgress_AndKeepsTheDialogOpen()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                await Within(viewModel.CreateGenericTaskCommand.ExecuteAsync(null));
                var dialog = viewModel.Dialogs.OfType<CommonTaskViewModel>().Single();
                dialog.SelectedTaskType = TaskType_CommonTask.CheckLogicCondition;
                dialog.CurrentTaskIndex = "7";
                var closed = 0;
                dialog.DialogClosing += (_, _) => closed++;
                var dialogsBefore = viewModel.Dialogs.Count;

                // A run starts while the dialog is open; confirming it now must not change the list under the run.
                Assert.True(coordinator.TryBeginExecution());
                dialog.OnOk(dialog);

                Assert.Empty(viewModel.ChipTasks.TaskCollection);
                Assert.Equal(0, closed);
                Assert.Equal(dialogsBefore + 1, viewModel.Dialogs.Count);   // the message
                coordinator.EndExecution();

                // After the run the same confirmation goes through.
                dialog.OnOk(dialog);

                Assert.Contains(dialog, viewModel.ChipTasks.TaskCollection);
                Assert.Equal(1, closed);
                Assert.True(coordinator.TryBeginProjectOperation());
                coordinator.EndProjectOperation();
            });
        }

        [Fact]
        public async Task TheRunsOwnReset_IsNotRefusedByTheGuard()
        {
            await WithViewModel(async (viewModel, _, coordinator) =>
            {
                var task = FinishedTask();
                viewModel.ChipTasks.TaskCollection.Add(task);

                // The run holds the execution slot; its reset at the start must not ask for the project-edit slot.
                await Within(viewModel.WriteToChipOnceCommand.ExecuteAsync(null));

                Assert.Null(task.IsTaskCompletedSuccessfully);
                Assert.Equal(ERROR.Empty, task.CurrentTaskErrorLevel);
                Assert.False(coordinator.IsExecuting);
            });
        }

        [Fact]
        public async Task TheReader_IsInitializing_UntilTheMonitorHasLookedAtIt_AndTheStatusBarIsToldWhenThatEnds()
        {
            await WithViewModel(async (viewModel, _, _) =>
            {
                var announced = 0;
                viewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(viewModel.IsReaderInitializing))
                    {
                        announced++;
                    }
                };

                // Nothing has looked at the reader yet, whatever IsReaderBusy says: the status bar must not show IDLE.
                Assert.True(viewModel.IsReaderInitializing);
                Assert.False(viewModel.IsReaderBusy);

                await viewModel.CheckReaderAsync();

                Assert.False(viewModel.IsReaderInitializing);
                Assert.Equal(1, announced);

                // It is the start-up that is over, not one look: later looks change nothing, and say nothing.
                await viewModel.CheckReaderAsync();

                Assert.False(viewModel.IsReaderInitializing);
                Assert.Equal(1, announced);
            });
        }

        [Fact]
        public async Task ALookThatIsSkippedBecauseTheReaderIsBusy_DoesNotEndTheInitialization()
        {
            await WithViewModel(async (viewModel, _, _) =>
            {
                viewModel.IsReaderBusy = true;

                await viewModel.CheckReaderAsync();

                Assert.True(viewModel.IsReaderInitializing);

                // The same for a reader a scan of an extension holds.
                viewModel.IsReaderBusy = false;
                Assert.True(viewModel.ReaderGate.TryEnter());

                await viewModel.CheckReaderAsync();

                Assert.True(viewModel.IsReaderInitializing);
                viewModel.ReaderGate.Exit();

                await viewModel.CheckReaderAsync();

                Assert.False(viewModel.IsReaderInitializing);
            });
        }

        [Fact]
        public async Task WithoutAReader_TheInitializationEnds_BecauseThereIsNothingToWaitFor()
        {
            await WithViewModel(async (viewModel, _, _) =>
            {
                using (ReaderDeviceScope.Use(null))
                {
                    Assert.True(viewModel.IsReaderInitializing);

                    await viewModel.CheckReaderAsync();

                    Assert.False(viewModel.IsReaderInitializing);
                }
            });
        }

        // The buttons, the menu and the shortcuts: a run that starts while the reader is being set up meets the first look of the monitor.
        // A start from code (the external control, automatic mode and AUTORUN have their own rules) is not the button.
        [Fact]
        public async Task TheCommandsThatTouchTheCard_AreNotAvailableWhileTheReaderIsInitializing_AndAreAfterTheFirstLook()
        {
            await WithViewModel(async (viewModel, _, _) =>
            {
                var commands = new[] { viewModel.ReadChipCommand, viewModel.ExecuteQuickCheckCommand, viewModel.WriteToChipOnceCommand, viewModel.WriteSelectedTaskToChipOnceCommand };
                var announced = new int[commands.Length];
                for (var i = 0; i < commands.Length; i++)
                {
                    var index = i;
                    commands[i].CanExecuteChanged += (_, _) => announced[index]++;
                }

                Assert.True(viewModel.IsReaderInitializing);
                Assert.All(commands, command => Assert.False(command.CanExecute(null)));

                // One object each, not a new one on every read of the property: the menus built in the constructor and the buttons share it.
                Assert.Same(commands[0], viewModel.ReadChipCommand);
                Assert.Same(commands[1], viewModel.ExecuteQuickCheckCommand);
                Assert.Same(commands[2], viewModel.WriteToChipOnceCommand);
                Assert.Same(commands[3], viewModel.WriteSelectedTaskToChipOnceCommand);

                await viewModel.CheckReaderAsync();

                Assert.False(viewModel.IsReaderInitializing);
                Assert.All(commands, command => Assert.True(command.CanExecute(null)));
                Assert.All(announced, count => Assert.True(count > 0, "a command was not told that INIT has ended"));
            });
        }

        // The right-click menus are built once, in the constructor, which is during INIT: their items have to follow the commands.
        [Fact]
        public async Task TheItemsOfTheContextMenusThatStartCardWork_AreAvailableAfterTheFirstLook()
        {
            await WithViewModel(async (viewModel, _, _) =>
            {
                var cardWork = new System.Collections.Generic.HashSet<System.Windows.Input.ICommand>
                {
                    viewModel.ReadChipCommand,
                    viewModel.WriteToChipOnceCommand,
                    viewModel.WriteSelectedTaskToChipOnceCommand,
                };
                var items = viewModel.RowContextMenu.Concat(viewModel.EmptySpaceTreeViewContextMenu)
                    .Where(item => item != null && cardWork.Contains(item.Command))
                    .ToList();

                // Run the selected task, run all tasks (the menu of a row) and read the chip (the menu of the empty tree).
                Assert.Equal(3, items.Count);
                Assert.All(items, item => Assert.False(item.IsEnabled));

                await viewModel.CheckReaderAsync();

                Assert.All(items, item => Assert.True(item.IsEnabled, "a menu item stayed disabled after INIT"));
            }, realMenus: true);
        }
        [Fact]
        public async Task ALookThatEndsAfterTheReaderWasTaken_DoesNotSayThatTheReaderIsFree()
        {
            await WithViewModel((viewModel, _, _) =>
            {
                // The SAM setup (like a scan) took the reader while the look was under way: it has said that the reader is busy.
                viewModel.IsReaderBusy = true;
                Assert.True(viewModel.ReaderGate.TryEnter());

                viewModel.ApplyProbeResult(new RFiDGear.Services.ReaderProbeResult(true, false, "the label"));

                Assert.True(viewModel.IsReaderBusy);
                Assert.Equal("the label", viewModel.CurrentReader);

                // Nobody holds the reader: what the look found is what the status bar shows.
                viewModel.ReaderGate.Exit();
                viewModel.ApplyProbeResult(new RFiDGear.Services.ReaderProbeResult(true, false, "the next label"));

                Assert.False(viewModel.IsReaderBusy);
                Assert.Equal("the next label", viewModel.CurrentReader);

                // A look that does not change the busy state never does, with the gate held or free.
                viewModel.IsReaderBusy = true;
                viewModel.ApplyProbeResult(new RFiDGear.Services.ReaderProbeResult(false, null, "still"));

                Assert.True(viewModel.IsReaderBusy);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheMonitorProbe_IsToldTheReaderIsBusy_WhileAScanHoldsIt()
        {
            await WithViewModel((viewModel, _, _) =>
            {
                viewModel.IsReaderBusy = false;
                Assert.False(viewModel.ReaderBusyForProbe());

                Assert.True(viewModel.ReaderGate.TryEnter());
                Assert.True(viewModel.ReaderBusyForProbe());
                viewModel.ReaderGate.Exit();

                viewModel.IsReaderBusy = true;
                Assert.True(viewModel.ReaderBusyForProbe());

                return Task.CompletedTask;
            });
        }
    }
}
