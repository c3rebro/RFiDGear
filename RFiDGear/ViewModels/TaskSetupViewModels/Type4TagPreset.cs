#nullable enable
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.Tasks.Interfaces;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace RFiDGear.ViewModel.TaskSetupViewModels
{
    /// <summary>
    /// The tasks that make a blank DESFire EV1/EV2/EV3 card an NFC Forum Type 4 tag: <em>ordinary DESFire tasks</em>, not a task of a new
    /// kind, so a project that holds them can be read, run and changed like any other. The preset only inserts them, after the tasks
    /// that the project holds already:
    /// <list type="number">
    /// <item><description>Create Application <c>0x000001</c>, the ISO ID of the DF <c>E110</c> and the DF name <c>D2760000850101</c>
    /// (AES, one key, key settings <c>0F</c>: creating without the master key is allowed, which the TWN4 needs);</description></item>
    /// <item><description>Create File 1, <c>E103</c>, 15 bytes (the capability container), plain: read free, write and change with key 0;</description></item>
    /// <item><description>Create File 2, <c>E104</c>, 2048 bytes (the NDEF message with its 2-byte length), plain: read and write free
    /// (a phone writes it), change with key 0;</description></item>
    /// <item><description>Write Data to file 1: the capability container;</description></item>
    /// <item><description>Change File Settings of file 1: read free, nothing else (the container is read-only for a phone).</description></item>
    /// </list>
    /// Every task but the first runs only when the one before it ended without an error. The keys in the tasks are the factory keys
    /// (the PICC key of a card that nobody changed is 2K3DES of zeros, the key of the new application is AES of zeros): change them in
    /// the tasks, or move them to a key provider, for a card that has others. The card must be blank, or the application <c>1</c> must
    /// not exist (a second creation is refused by the card and ends the first task, so none of the rest runs).
    /// </summary>
    internal static class Type4TagPreset
    {
        /// <summary>The number of tasks the preset inserts.</summary>
        internal static int TaskCount => 5;

        /// <summary>The ISO ID of the DF of the NFC application.</summary>
        internal static string DfId => "E110";

        /// <summary>The DF name of the NFC Forum Type 4 tag application.</summary>
        internal static string DfName => "D2760000850101";

        /// <summary>The ISO file ID of the capability container.</summary>
        internal static string CapabilityContainerFileId => "E103";

        /// <summary>The ISO file ID of the NDEF file.</summary>
        internal static string NdefFileId => "E104";

        /// <summary>The size of the NDEF file in bytes, with its 2-byte length (the maximum NDEF file size of the container).</summary>
        internal static int NdefFileSize => 2048;

        private static string ApplicationNumber => "0x000001";

        private static string ZeroKey => "00000000000000000000000000000000";

        /// <summary>
        /// Gets a copy of the capability container that goes into the file <c>E103</c>: length 15, mapping version 2.0, the largest read
        /// 58 bytes and the largest write 52 bytes, and the NDEF file control TLV (file <c>E104</c>, 2048 bytes, free read and write). It
        /// is what a card that another program had prepared held (read on 2026-12-21), and what was written to an EV3 in the hardware
        /// cases.
        /// </summary>
        /// <returns>The 15 bytes.</returns>
        internal static byte[] CapabilityContainer() => Convert.FromHexString("000F20003A00340406E10408000000");

        /// <summary>
        /// Finds the first task index that no task of the project uses and that is higher than all of them, when the five tasks of the
        /// preset still fit below the largest number. A task of the project may have any index that is a number, so the highest one can
        /// leave no room (a task with the index 2147483643 does not: five more would not fit).
        /// </summary>
        /// <param name="tasks">The tasks of the project.</param>
        /// <param name="first">0 for an empty project, otherwise one more than the highest index; -1 when there is no room.</param>
        /// <returns><see langword="true"/> when the preset fits.</returns>
        internal static bool TryNextFreeIndex(IEnumerable<object> tasks, out int first)
        {
            ArgumentNullException.ThrowIfNull(tasks);

            var highest = -1L;

            foreach (var task in tasks.OfType<IGenericTask>())
            {
                if (int.TryParse(task.CurrentTaskIndex, out var index) && index > highest)
                {
                    highest = index;
                }
            }

            var candidate = highest + 1;

            if (candidate > int.MaxValue - (TaskCount - 1))
            {
                first = -1;

                return false;
            }

            first = (int)candidate;

            return true;
        }

        /// <summary>Builds the tasks of the preset, with the indexes <paramref name="firstIndex"/> and the next four.</summary>
        /// <param name="firstIndex">The index of the first task.</param>
        /// <returns>The five tasks, in the order they run.</returns>
        internal static IReadOnlyList<MifareDesfireSetupViewModel> Build(int firstIndex)
        {
            if (firstIndex < 0 || firstIndex > int.MaxValue - (TaskCount - 1))
            {
                throw new ArgumentOutOfRangeException(nameof(firstIndex));
            }

            var capabilityContainer = CapabilityContainer();

            var createApplication = new MifareDesfireSetupViewModel
            {
                SelectedTaskType = TaskType_MifareDesfireTask.CreateApplication,
                AppNumberNew = ApplicationNumber,
                SelectedDesfireAppKeyEncryptionTypeCreateNewApp = DESFireKeyType.DF_KEY_AES,
                SelectedDesfireAppKeySettingsCreateNewApp = AccessCondition_MifareDesfireAppCreation.ChangeKeyUsingMK,
                IsAllowChangeMKChecked = true,
                IsAllowListingWithoutMKChecked = true,
                IsAllowCreateDelWithoutMKChecked = true,
                IsAllowConfigChangableChecked = true,
                SelectedDesfireAppMaxNumberOfKeys = "1",
                SelectedDesfireMasterKeyEncryptionTypeCurrent = DESFireKeyType.DF_KEY_DES,
                DesfireMasterKeyCurrent = ZeroKey,
                IsoAppFileId = DfId,
                IsoAppDfName = DfName
            };

            var capabilityContainerFile = FileTask(TaskType_MifareDesfireTask.CreateFile, fileNumber: 1, size: capabilityContainer.Length, write: TaskAccessRights.AR_KEY0);
            capabilityContainerFile.IsoNewFileId = CapabilityContainerFileId;

            var ndefFile = FileTask(TaskType_MifareDesfireTask.CreateFile, fileNumber: 2, size: NdefFileSize, write: TaskAccessRights.AR_FREE);
            ndefFile.IsoNewFileId = NdefFileId;

            var write = FileTask(TaskType_MifareDesfireTask.WriteData, fileNumber: 1, size: capabilityContainer.Length);
            write.SelectedDesfireWriteKeyEncryptionType = DESFireKeyType.DF_KEY_AES;
            write.DesfireWriteKeyCurrent = ZeroKey;
            write.SelectedDesfireWriteKeyNumber = "0";
            write.RefreshDesfireDataFromFileBeforeWrite = false;
            write.ChildNodeViewModelTemp.Children.Add(new RFiDChipGrandChildLayerViewModel(new MifareDesfireFileModel(capabilityContainer, 1), write.ChildNodeViewModelTemp)
            {
                SelectedDataIndexStartInBytes = 0,
                SelectedDataLengthInBytes = capabilityContainer.Length
            });

            // The container is read-only for a phone: read free, no write, no read-and-write; the key 0 can still change the rights.
            var finalize = FileTask(TaskType_MifareDesfireTask.ChangeFileSettings, fileNumber: 1, size: capabilityContainer.Length);
            finalize.SelectedDesfireFileAccessRightRead = TaskAccessRights.AR_FREE;
            finalize.SelectedDesfireFileAccessRightWrite = TaskAccessRights.AR_NEVER;
            finalize.SelectedDesfireFileAccessRightReadWrite = TaskAccessRights.AR_NEVER;
            finalize.SelectedDesfireFileAccessRightChange = TaskAccessRights.AR_KEY0;

            var tasks = new[] { createApplication, capabilityContainerFile, ndefFile, write, finalize };

            for (var i = 0; i < tasks.Length; i++)
            {
                tasks[i].CurrentTaskIndex = (firstIndex + i).ToString(System.Globalization.CultureInfo.InvariantCulture);

                if (i > 0)
                {
                    // The level first: the index is checked against it.
                    tasks[i].SelectedExecuteConditionErrorLevel = ERROR.NoError;
                    tasks[i].SelectedExecuteConditionTaskIndex = (firstIndex + i - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            return tasks;
        }

        /// <summary>Adds the tasks of the preset to the end of a project's task list, with the indexes after the highest one that is used.</summary>
        /// <param name="tasks">The task list of the project.</param>
        /// <returns>The index of the first task that was added, or -1 when the highest index leaves no room for them (nothing is added then).</returns>
        internal static int AddTo(ObservableCollection<object> tasks)
        {
            ArgumentNullException.ThrowIfNull(tasks);

            if (!TryNextFreeIndex(tasks, out var first))
            {
                return -1;
            }

            foreach (var task in Build(first))
            {
                tasks.Add(task);
            }

            return first;
        }

        // Read is free (a phone reads both files); the key that writes is the argument, and the right to change the rights is the key 0.
        private static MifareDesfireSetupViewModel FileTask(TaskType_MifareDesfireTask type, int fileNumber, int size, TaskAccessRights write = TaskAccessRights.AR_KEY0) => new MifareDesfireSetupViewModel
        {
            SelectedTaskType = type,
            AppNumberCurrent = ApplicationNumber,
            SelectedDesfireAppKeyEncryptionTypeCurrent = DESFireKeyType.DF_KEY_AES,
            DesfireAppKeyCurrent = ZeroKey,
            SelectedDesfireAppKeyNumberCurrent = "0",
            FileNumberCurrent = fileNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FileSizeCurrent = size.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SelectedDesfireFileType = FileType_MifareDesfireFileType.StdDataFile,
            SelectedDesfireFileCryptoMode = EncryptionMode.CM_PLAIN,
            SelectedDesfireFileAccessRightRead = TaskAccessRights.AR_FREE,
            SelectedDesfireFileAccessRightWrite = write,
            SelectedDesfireFileAccessRightReadWrite = write,
            SelectedDesfireFileAccessRightChange = TaskAccessRights.AR_KEY0
        };
    }
}
