#nullable enable
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Serilog.Events;
using System.Threading.Tasks;
using System.Xml.Serialization;

using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Models;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The tasks that make a blank DESFire card an NFC Forum Type 4 tag (<see cref="Type4TagPreset"/>): ordinary DESFire tasks, in the
    /// order they must run, each one conditioned on the one before, saved and loaded like any other.
    /// </summary>
    public class Type4TagPresetTests
    {
        private static Task OnSta(Action action) => StaTestRunner.RunOnStaThreadAsync(() =>
        {
            action();

            return Task.CompletedTask;
        });

        private static MifareDesfireSetupViewModel[] Tasks(int first = 0) => Type4TagPreset.Build(first).ToArray();

        [Fact]
        public async Task ThePreset_IsFiveDesfireTasks_InTheOrderTheyRun()
        {
            await OnSta(() =>
            {
                var tasks = Tasks(3);

                Assert.Equal(Type4TagPreset.TaskCount, tasks.Length);
                Assert.Equal(
                    new[]
                    {
                        TaskType_MifareDesfireTask.CreateApplication,
                        TaskType_MifareDesfireTask.CreateFile,
                        TaskType_MifareDesfireTask.CreateFile,
                        TaskType_MifareDesfireTask.WriteData,
                        TaskType_MifareDesfireTask.ChangeFileSettings
                    },
                    tasks.Select(task => task.SelectedTaskType));
                Assert.Equal(new[] { "3", "4", "5", "6", "7" }, tasks.Select(task => task.CurrentTaskIndex));
            });
        }

        [Fact]
        public async Task EveryTaskButTheFirst_RunsOnlyWhenTheOneBeforeItEndedWithoutAnError()
        {
            await OnSta(() =>
            {
                var tasks = Tasks(10);

                Assert.Equal(ERROR.Empty, tasks[0].SelectedExecuteConditionErrorLevel);

                for (var i = 1; i < tasks.Length; i++)
                {
                    Assert.Equal(ERROR.NoError, tasks[i].SelectedExecuteConditionErrorLevel);
                    Assert.Equal((10 + i - 1).ToString(), tasks[i].SelectedExecuteConditionTaskIndex);
                }
            });
        }

        [Fact]
        public async Task TheApplication_HasTheIsoNamesOfAType4Tag_AndKeySettingsThatLetTheTwn4CreateWithoutAKey()
        {
            await OnSta(() =>
            {
                var app = Tasks()[0];

                Assert.Equal("0x000001", app.AppNumberNew);
                Assert.Equal("E110", app.IsoAppFileId);
                Assert.Equal("D2760000850101", app.IsoAppDfName);
                Assert.Equal(DESFireKeyType.DF_KEY_AES, app.SelectedDesfireAppKeyEncryptionTypeCreateNewApp);
                Assert.Equal("1", app.SelectedDesfireAppMaxNumberOfKeys);

                // The first key settings byte the task sends: the change-key nibble and the four flags.
                var settings = (DESFireKeySettings)app.SelectedDesfireAppKeySettingsCreateNewApp;
                settings |= app.IsAllowChangeMKChecked ? DESFireKeySettings.AllowChangeMasterKey : 0;
                settings |= app.IsAllowListingWithoutMKChecked ? DESFireKeySettings.AllowFreeListingWithoutMasterKey : 0;
                settings |= app.IsAllowCreateDelWithoutMKChecked ? DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey : 0;
                settings |= app.IsAllowConfigChangableChecked ? DESFireKeySettings.ConfigurationChangeable : 0;
                Assert.Equal(0x0F, (byte)settings);

                // The PICC key of a card that nobody changed.
                Assert.Equal(DESFireKeyType.DF_KEY_DES, app.SelectedDesfireMasterKeyEncryptionTypeCurrent);
                Assert.Equal(new string('0', 32), app.DesfireMasterKeyCurrent);
            });
        }

        [Fact]
        public async Task TheTwoFiles_AreTheCapabilityContainerAndTheNdefFile_WithTheirIsoFileIds()
        {
            await OnSta(() =>
            {
                var tasks = Tasks();
                var cc = tasks[1];
                var ndef = tasks[2];

                Assert.Equal("E103", cc.IsoNewFileId);
                Assert.Equal("1", cc.FileNumberCurrent);
                Assert.Equal("15", cc.FileSizeCurrent);
                Assert.Equal("E104", ndef.IsoNewFileId);
                Assert.Equal("2", ndef.FileNumberCurrent);
                Assert.Equal("2048", ndef.FileSizeCurrent);

                foreach (var file in new[] { cc, ndef })
                {
                    Assert.Equal("0x000001", file.AppNumberCurrent);
                    Assert.Equal(FileType_MifareDesfireFileType.StdDataFile, file.SelectedDesfireFileType);
                    Assert.Equal(EncryptionMode.CM_PLAIN, file.SelectedDesfireFileCryptoMode);
                    Assert.Equal(TaskAccessRights.AR_FREE, file.SelectedDesfireFileAccessRightRead);
                    Assert.Equal(TaskAccessRights.AR_KEY0, file.SelectedDesfireFileAccessRightChange);
                    Assert.Equal(DESFireKeyType.DF_KEY_AES, file.SelectedDesfireAppKeyEncryptionTypeCurrent);
                    Assert.Equal("0", file.SelectedDesfireAppKeyNumberCurrent);
                }

                // The container is written with key 0; a phone writes the NDEF file, so it is free.
                Assert.Equal(TaskAccessRights.AR_KEY0, cc.SelectedDesfireFileAccessRightWrite);
                Assert.Equal(TaskAccessRights.AR_KEY0, cc.SelectedDesfireFileAccessRightReadWrite);
                Assert.Equal(TaskAccessRights.AR_FREE, ndef.SelectedDesfireFileAccessRightWrite);
                Assert.Equal(TaskAccessRights.AR_FREE, ndef.SelectedDesfireFileAccessRightReadWrite);
            });
        }

        [Fact]
        public async Task TheWriteTask_WritesTheCapabilityContainer_FromTheDataThatItHolds()
        {
            await OnSta(() =>
            {
                var write = Tasks()[3];

                Assert.Equal("1", write.FileNumberCurrent);
                Assert.False(write.RefreshDesfireDataFromFileBeforeWrite);
                Assert.Equal(DESFireKeyType.DF_KEY_AES, write.SelectedDesfireWriteKeyEncryptionType);
                Assert.Equal("0", write.SelectedDesfireWriteKeyNumber);
                Assert.True(write.TryGetDesfireWritePayload(out var payload, out var problem), problem);
                Assert.Equal("000F20003A00340406E10408000000", Convert.ToHexString(payload));
            });
        }

        [Fact]
        public void TheCapabilityContainer_IsConsistentWithTheFilesOfThePreset()
        {
            var cc = Type4TagPreset.CapabilityContainer();

            Assert.Equal(15, cc.Length);
            Assert.Equal(cc.Length, (cc[0] << 8) | cc[1]);                                           // CCLEN
            Assert.Equal(0x20, cc[2]);                                                               // mapping version 2.0
            Assert.Equal(new byte[] { 0x04, 0x06 }, new[] { cc[7], cc[8] });                         // the NDEF file control TLV
            Assert.Equal(Type4TagPreset.NdefFileId, Convert.ToHexString(new[] { cc[9], cc[10] }));    // its file ID
            Assert.Equal(Type4TagPreset.NdefFileSize, (cc[11] << 8) | cc[12]);                        // its largest size
            Assert.Equal(new byte[] { 0x00, 0x00 }, new[] { cc[13], cc[14] });                       // free read, free write
        }

        [Fact]
        public void TheCapabilityContainer_IsACopyEveryTime()
        {
            var first = Type4TagPreset.CapabilityContainer();
            first[0] = 0xFF;

            Assert.Equal(0x00, Type4TagPreset.CapabilityContainer()[0]);
        }

        [Fact]
        public async Task TheLastTask_MakesTheContainerReadOnly_AndKeepsTheRightToChangeIt()
        {
            await OnSta(() =>
            {
                var finalize = Tasks()[4];

                Assert.Equal("1", finalize.FileNumberCurrent);
                Assert.Equal(TaskAccessRights.AR_FREE, finalize.SelectedDesfireFileAccessRightRead);
                Assert.Equal(TaskAccessRights.AR_NEVER, finalize.SelectedDesfireFileAccessRightWrite);
                Assert.Equal(TaskAccessRights.AR_NEVER, finalize.SelectedDesfireFileAccessRightReadWrite);
                Assert.Equal(TaskAccessRights.AR_KEY0, finalize.SelectedDesfireFileAccessRightChange);
                Assert.Equal(EncryptionMode.CM_PLAIN, finalize.SelectedDesfireFileCryptoMode);
            });
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(int.MaxValue)]
        [InlineData(int.MaxValue - 3)]   // the fifth task would be one past the largest number
        public async Task AnIndexThatLeavesNoRoomForTheFiveTasks_IsRefused(int first)
        {
            await OnSta(() => Assert.Throws<ArgumentOutOfRangeException>(() => Type4TagPreset.Build(first)));
        }

        [Fact]
        public async Task TheNextFreeIndex_IsOneAfterTheHighest_AndIgnoresWhatHasNoIndex()
        {
            await OnSta(() =>
            {
                Assert.True(Type4TagPreset.TryNextFreeIndex(Array.Empty<object>(), out var empty));
                Assert.Equal(0, empty);

                var tasks = new object[]
                {
                    new MifareDesfireSetupViewModel { CurrentTaskIndex = "0" },
                    new MifareDesfireSetupViewModel { CurrentTaskIndex = "7" },
                    new MifareDesfireSetupViewModel { CurrentTaskIndex = "3" },
                    new MifareDesfireSetupViewModel { CurrentTaskIndex = "x" },
                    "not a task"
                };

                Assert.True(Type4TagPreset.TryNextFreeIndex(tasks, out var next));
                Assert.Equal(8, next);
            });
        }

        [Theory]
        [InlineData(int.MaxValue - 5, true)]    // the five tasks take the last five numbers
        [InlineData(int.MaxValue - 4, false)]   // one number too few
        [InlineData(int.MaxValue - 1, false)]
        [InlineData(int.MaxValue, false)]
        public async Task AProjectWhoseHighestIndexLeavesNoRoom_GetsNothing_AndNoException(int highest, bool fits)
        {
            await OnSta(() =>
            {
                var collection = new ObservableCollection<object> { new MifareDesfireSetupViewModel { CurrentTaskIndex = highest.ToString() } };

                Assert.Equal(fits, Type4TagPreset.TryNextFreeIndex(collection, out var first));
                Assert.Equal(fits ? highest + 1 : -1, first);

                var added = Type4TagPreset.AddTo(collection);

                Assert.Equal(first, added);
                Assert.Equal(fits ? 1 + Type4TagPreset.TaskCount : 1, collection.Count);

                if (fits)
                {
                    Assert.Equal(int.MaxValue, collection.Cast<MifareDesfireSetupViewModel>().Max(task => task.SelectedTaskIndexAsInt));
                }
            });
        }

        [Fact]
        public async Task ThePresetIsAddedAfterTheTasksThatTheProjectHolds_WithoutTouchingThem()
        {
            await OnSta(() =>
            {
                var existing = new MifareDesfireSetupViewModel { CurrentTaskIndex = "4", SelectedTaskType = TaskType_MifareDesfireTask.FormatDesfireCard };
                var collection = new ObservableCollection<object> { existing };

                var first = Type4TagPreset.AddTo(collection);

                Assert.Equal(5, first);
                Assert.Equal(1 + Type4TagPreset.TaskCount, collection.Count);
                Assert.Same(existing, collection[0]);
                Assert.Equal("4", existing.CurrentTaskIndex);
                Assert.Equal(new[] { "4", "5", "6", "7", "8", "9" }, collection.Cast<MifareDesfireSetupViewModel>().Select(task => task.CurrentTaskIndex));

                // The indexes validate as the dialog validates them: unique, and the condition of each points at a task that is there.
                foreach (var task in collection.Cast<MifareDesfireSetupViewModel>())
                {
                    Assert.True(TaskIndexValidation.TryValidateTaskIndex(task.CurrentTaskIndex, collection, task, out _));
                    Assert.True(TaskIndexValidation.TryValidateExecuteConditionIndex(task.SelectedExecuteConditionTaskIndex, task.SelectedExecuteConditionErrorLevel, collection, out _));
                }
            });
        }

        [Fact]
        public async Task ThePresetAddedTwice_GetsTwoSetsOfIndexes()
        {
            await OnSta(() =>
            {
                var collection = new ObservableCollection<object>();

                Assert.Equal(0, Type4TagPreset.AddTo(collection));
                Assert.Equal(5, Type4TagPreset.AddTo(collection));
                Assert.Equal(10, collection.Count);
                Assert.Equal(10, collection.Cast<MifareDesfireSetupViewModel>().Select(task => task.CurrentTaskIndex).Distinct().Count());
            });
        }

        [Fact]
        public async Task TheTasks_AreSavedAndLoadedLikeAnyOther_WithTheirNamesConditionsAndData()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                Type4TagPreset.AddTo(model.TaskCollection);

                var serializer = new XmlSerializer(typeof(ChipTaskHandlerModel));
                using var stream = new MemoryStream();
                serializer.Serialize(stream, model);
                stream.Position = 0;
                var loaded = (ChipTaskHandlerModel)serializer.Deserialize(stream)!;

                var tasks = loaded.TaskCollection.Cast<MifareDesfireSetupViewModel>().ToArray();

                Assert.Equal(5, tasks.Length);
                Assert.Equal("E110", tasks[0].IsoAppFileId);
                Assert.Equal("D2760000850101", tasks[0].IsoAppDfName);
                Assert.Equal("E103", tasks[1].IsoNewFileId);
                Assert.Equal("E104", tasks[2].IsoNewFileId);
                Assert.Equal(ERROR.NoError, tasks[4].SelectedExecuteConditionErrorLevel);
                Assert.Equal("3", tasks[4].SelectedExecuteConditionTaskIndex);
                Assert.Equal(TaskAccessRights.AR_NEVER, tasks[4].SelectedDesfireFileAccessRightWrite);

                // The data of the write is saved with the task, and what is written is the whole container.
                Assert.True(tasks[3].TryGetDesfireWritePayload(out var payload, out var problem), problem);
                Assert.Equal("000F20003A00340406E10408000000", Convert.ToHexString(payload));
            });
        }

        // A double click on a task opens a copy of it: every public property of the task is copied into the view model of the dialog.
        // The tasks of the preset are made with the default constructor, which leaves some strings null, and a setter that took the length
        // of its value ended in a NullReferenceException (found by hand on 2026-12-23 in a debug build: AppNumberCurrent). The constructor
        // of the dialog catches and logs everything, so in a normal run that was no crash but a dialog whose copy stopped half way and
        // went on with defaults: the test looks at the log, and at the values that the person relies on.
        private static void AssertOpensWithEverythingCopied(MifareDesfireSetupViewModel task)
        {
            using var logs = CapturedLogs.Install();

            var editor = new MifareDesfireSetupViewModel(task, new ObservableCollection<IDialogViewModel>());

            Assert.Empty(logs.From(nameof(MifareDesfireSetupViewModel)).Where(entry => entry.Level == LogEventLevel.Error));
            Assert.Equal(task.SelectedTaskType, editor.SelectedTaskType);
            Assert.Equal(task.CurrentTaskIndex, editor.CurrentTaskIndex);
            Assert.Equal(task.SelectedTaskDescription, editor.SelectedTaskDescription);
            Assert.Equal(task.SelectedExecuteConditionTaskIndex, editor.SelectedExecuteConditionTaskIndex);
            Assert.Equal(task.SelectedExecuteConditionErrorLevel, editor.SelectedExecuteConditionErrorLevel);
            Assert.Equal(task.AppNumberNew, editor.AppNumberNew);
            Assert.Equal(task.AppNumberCurrent, editor.AppNumberCurrent);
            Assert.Equal(task.IsoAppFileId, editor.IsoAppFileId);
            Assert.Equal(task.IsoAppDfName, editor.IsoAppDfName);
            Assert.Equal(task.IsoNewFileId, editor.IsoNewFileId);
            Assert.Equal(task.FileNumberCurrent, editor.FileNumberCurrent);
            Assert.Equal(task.FileSizeCurrent, editor.FileSizeCurrent);
            Assert.Equal(task.SelectedDesfireAppKeyEncryptionTypeCreateNewApp, editor.SelectedDesfireAppKeyEncryptionTypeCreateNewApp);
        }
        [Fact]
        public async Task EveryTask_CanBeOpenedForEditing_AsADoubleClickDoes_WithEverythingCopied()
        {
            await OnSta(() =>
            {
                foreach (var task in Tasks())
                {
                    AssertOpensWithEverythingCopied(task);
                }
            });
        }

        [Fact]
        public async Task EveryTask_CanBeOpenedForEditing_AfterTheProjectWasSavedAndLoaded_WithEverythingCopied()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                Type4TagPreset.AddTo(model.TaskCollection);
                var serializer = new XmlSerializer(typeof(ChipTaskHandlerModel));
                using var stream = new MemoryStream();
                serializer.Serialize(stream, model);
                stream.Position = 0;
                var loaded = (ChipTaskHandlerModel)serializer.Deserialize(stream)!;

                foreach (var task in loaded.TaskCollection.Cast<MifareDesfireSetupViewModel>())
                {
                    AssertOpensWithEverythingCopied(task);
                }
            });
        }
    }
}