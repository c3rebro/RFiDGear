/*
 * Created by SharpDevelop.
 * Date: 10/11/2017
 * Time: 22:15
 *
 */

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RFiDGear.Models;

using RFiDGear.UI.MVVMDialogs.ViewModels;

using System;
using System.Diagnostics.CodeAnalysis;
using System.ComponentModel.Composition;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Xml.Serialization;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using Serilog;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.UI.UIExtensions;
using RFiDGear.UI.UIExtensions.Interfaces;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Services.SecureKeys;
using RFiDGear.Services.TaskExecution;
using Elatec.NET;
using SecureKeyUsage = RFiDGear.Contracts.SecureKeyUsage;
namespace RFiDGear.ViewModel.TaskSetupViewModels
{
    /// <summary>
    /// Description of MifareDesfireSetupViewModel.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is MifareDesfireSetupViewModel.Sam.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class MifareDesfireSetupViewModel : ObservableObject, IUserDialogViewModel, IGenericTask, ITaskOutcomeDetails, IKeySlotHost, IKeyMigrationHost
    {
        #region Fields
        private readonly object editedTaskReference; // Tracks the original task instance during edit mode.
        private bool hasFinalizedTask;
        private int uiCheckRunning; // 1 while a button of the dialog talks to the reader, see RunFromUiAsync.
        private string desfireDataFilePath;
        private bool refreshDesfireDataFromFileBeforeWrite;
        private string desfireReadDataFilePath;
        private bool overwriteReadDataFileOnRead;

        private protected SettingsReaderWriter settings = new SettingsReaderWriter();

        public MifareDesfireChipModel MifareDesfireChipModelToUse
        {
            get => chip;
            set
            {
                chip = value;
            }
        }
        private MifareDesfireChipModel chip;
        private protected MifareDesfireAppModel app;
        private DESFireAccessRights accessRights;

        #endregion

        #region Constructors
        /// <summary>
        ///
        /// </summary>
        public MifareDesfireSetupViewModel()
        {
            accessRights = new DESFireAccessRights();
            chip = new MifareDesfireChipModel(string.Format("Task Description: {0}", SelectedTaskDescription), CARD_TYPE.DESFireEV1);

            app = new MifareDesfireAppModel(0);

            childNodeViewModelFromChip = new RFiDChipChildLayerViewModel(app, null, chip.CardType, new ObservableCollection<IDialogViewModel>(), true);
            childNodeViewModelTemp = new RFiDChipChildLayerViewModel(app, null, chip.CardType, new ObservableCollection<IDialogViewModel>(), true);

            MifareDesfireKeys = CustomConverter.GenerateStringSequence(0, 16).ToArray();
            MifareDesfireKeyCount = CustomConverter.GenerateStringSequence(1, 16).ToArray();
            KeyVersionCurrent = "00";
            KeyVersionTarget = "00";
            SelectedDesfireAppKeyVersionTarget = "00";

            isAllowChangeMKChecked = true;
            isAllowConfigChangableChecked = true;
            isAllowListingWithoutMKChecked = true;

        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="_selectedSetupViewModel"></param>
        /// <param name="_dialogs"></param>
        public MifareDesfireSetupViewModel(object _selectedSetupViewModel, ObservableCollection<IDialogViewModel> _dialogs)
        {
            try
            {
                MefHelper.Instance.EnsureCompose();
                MefHelper.Instance.Container?.ComposeParts(this); //Load Plugins

                chip = new MifareDesfireChipModel(string.Format("Task Description: {0}", ""), CARD_TYPE.DESFireEV1);
                app = new MifareDesfireAppModel(0);

                childNodeViewModelFromChip = new RFiDChipChildLayerViewModel(app, null, chip.CardType, _dialogs, true);
                childNodeViewModelTemp = new RFiDChipChildLayerViewModel(app, null, chip.CardType, _dialogs, true);

                MifareDesfireKeys = CustomConverter.GenerateStringSequence(0, 16).ToArray();
                MifareDesfireKeyCount = CustomConverter.GenerateStringSequence(1, 16).ToArray();
                KeyVersionCurrent = "00";
                KeyVersionTarget = "00";
                SelectedDesfireAppKeyVersionTarget = "00";
                isAllowChangeMKChecked = true;
                isAllowConfigChangableChecked = true;
                isAllowListingWithoutMKChecked = true;

                if (_selectedSetupViewModel is MifareDesfireSetupViewModel)
                {
                    editedTaskReference = _selectedSetupViewModel;
                    var properties = typeof(MifareDesfireSetupViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance);

                    foreach (var p in properties.Where(x => x.PropertyType != items.GetType()))
                    {
                        // If not writable then cannot null it; if not readable then cannot check it's value
                        if (!p.CanWrite || !p.CanRead) { continue; }

                        var mget = p.GetGetMethod(false);
                        var mset = p.GetSetMethod(false);

                        // Get and set methods have to be public
                        if (mget == null) { continue; }
                        if (mset == null) { continue; }

                        p.SetValue(this, p.GetValue(_selectedSetupViewModel));
                    }
                }

                else
                {
                    editedTaskReference = null;
                    DesfireMasterKeyCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey).Key;
                    SelectedDesfireMasterKeyEncryptionTypeCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey).EncryptionType;

                    DesfireMasterKeyTarget = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey).Key;
                    SelectedDesfireMasterKeyEncryptionTypeTarget = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey).EncryptionType;

                    DesfireAppKeyCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey).Key;
                    SelectedDesfireAppKeyEncryptionTypeCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey).EncryptionType;
                    SelectedDesfireAppKeyNumberCurrent = "0";

                    DesfireAppKeyCurrentOld = DesfireAppKeyCurrent;

                    // The type first: the key is cut to the length of the type it has when it is set.
                    SelectedDesfireAppKeyEncryptionTypeTarget = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey).EncryptionType;
                    DesfireAppKeyTarget = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey).Key;


                    DesfireReadKeyCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardReadKey).Key;
                    SelectedDesfireReadKeyNumber = "1";

                    DesfireWriteKeyCurrent = settings.DefaultSpecification.MifareDesfireDefaultSecuritySettings.First(x => x.KeyType == KeyType_MifareDesFireKeyType.DefaultDesfireCardWriteKey).Key;
                    SelectedDesfireWriteKeyNumber = "1";

                    KeyVersionCurrent = "00";
                    KeyVersionTarget = "00";
                    SelectedDesfireAppKeyVersionTarget = "00";

                    accessRights = new DESFireAccessRights();

                    AppNumberNew = "1";
                    AppNumberCurrent = "0";
                    AppNumberTarget = "0";

                    SelectedDesfireAppMaxNumberOfKeys = "1";

                    IsValidDesfireMasterKeyCurrent = null;
                    IsValidDesfireMasterKeyTarget = null;

                    IsValidDesfireAppKeyCurrent = null;
                    IsValidDesfireAppKeyCurrentOld = null;
                    IsValidDesfireAppKeyTarget = null;

                    IsValidAppNumberCurrent = null;
                    IsValidAppNumberTarget = null;
                    IsValidAppNumberNew = null;

                    IsValidDesfireReadKeyCurrent = null;
                    IsValidDesfireWriteKeyCurrent = null;

                    CurrentTaskIndex = "0";
                    SelectedTaskDescription = ResourceLoader.GetResource("textBoxPleaseEnterTaskDescription");

                    FileNumberCurrent = "0";
                    FileSizeCurrent = "16";

                    IsValidFileNumberCurrent = null;
                    IsValidFileSizeCurrent = null;

                    SetTabAvailability(false, false, false, false, false, false, false);
                }

                HasPlugins = items != null && items.Any();

                if (HasPlugins)
                {
                    SelectedPlugin = Items.FirstOrDefault();
                }
                SelectFirstVisibleTab();
            }
            catch (Exception e)
            {
                Log.ForContext<MifareDesfireSetupViewModel>().Error(e, "Mifare DESFire setup operation failed.");
            }
        }
        #endregion

        #region Dialogs
        [XmlIgnore]
        public ObservableCollection<IDialogViewModel> Dialogs => dialogs;
        private readonly ObservableCollection<IDialogViewModel> dialogs = new ObservableCollection<IDialogViewModel>();
        #region Plugins

        /// <summary>
        /// True if Count of Imported Views is > 0; See constructor
        /// </summary>
        [XmlIgnore]
        public bool HasPlugins
        {
            get => hasPlugins;
            set
            {
                hasPlugins = value;
                OnPropertyChanged(nameof(HasPlugins));
            }
        }
        private bool hasPlugins;

        /// <summary>
        /// Selected Plugin in ComboBox
        /// </summary>
        [XmlIgnore]
        public object SelectedPlugin
        {
            get => selectedPlugin;
            set
            {
                selectedPlugin = value;
                OnPropertyChanged(nameof(SelectedPlugin));
            }
        }
        private object selectedPlugin;

        /// <summary>
        /// Imported Views by URI
        /// </summary>
        [XmlIgnore]
        [ImportMany()]
        public Lazy<IUIExtension, IUIExtensionDetails>[] Items
        {
            get => items;

            set
            {
                items = (from g in value
                         where g.Metadata.HostPlacement != HostPlacement.Application
                         orderby g.Metadata.SortOrder, g.Metadata.Name
                         select g).ToArray();

                OnPropertyChanged(nameof(Items));
            }
        }
        private Lazy<IUIExtension, IUIExtensionDetails>[] items;

        #endregion

        #endregion Dialogs

        #region Dependency Properties

        /// <summary>
        /// The Indexnumber of the ExecuteCondition Task As String
        /// </summary>
        public string SelectedExecuteConditionTaskIndex
        {
            get => selectedExecuteConditionTaskIndex;

            set
            {
                selectedExecuteConditionTaskIndex = value;
                IsValidSelectedExecuteConditionTaskIndex = TaskIndexValidation.TryValidateExecuteConditionIndex(value, SelectedExecuteConditionErrorLevel, AvailableTasks, out _);
                int.TryParse(value, out selectedExecuteConditionTaskIndexAsInt);
                OnPropertyChanged(nameof(SelectedExecuteConditionTaskIndex));
            }
        }
        private string selectedExecuteConditionTaskIndex;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidSelectedExecuteConditionTaskIndex
        {
            get => isValidSelectedExecuteConditionTaskIndex;
            set
            {
                isValidSelectedExecuteConditionTaskIndex = value;
                OnPropertyChanged(nameof(IsValidSelectedExecuteConditionTaskIndex));
            }
        }
        private bool? isValidSelectedExecuteConditionTaskIndex;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int SelectedExecuteConditionTaskIndexAsInt => selectedExecuteConditionTaskIndexAsInt;
        private int selectedExecuteConditionTaskIndexAsInt;

        /// <summary>
        /// 
        /// </summary>
        public ERROR SelectedExecuteConditionErrorLevel
        {
            get => selectedExecuteConditionErrorLevel;

            set
            {
                selectedExecuteConditionErrorLevel = value;
                RevalidateSelectedExecuteConditionTaskIndex();
                OnPropertyChanged(nameof(SelectedExecuteConditionErrorLevel));
            }
        }
        private ERROR selectedExecuteConditionErrorLevel;

        /// <summary>
        /// 
        /// </summary>
        public bool IsDesfireFileAuthoringTabEnabled
        {
            get => isDesfireFileAuthoringTabEnabled;
            set
            {
                isDesfireFileAuthoringTabEnabled = value;
                OnPropertyChanged(nameof(IsDesfireFileAuthoringTabEnabled));
            }
        }
        private bool isDesfireFileAuthoringTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDataExplorerEditTabEnabled
        {
            get => isDataExplorerEditTabEnabled;
            set
            {
                isDataExplorerEditTabEnabled = value;
                OnPropertyChanged(nameof(IsDataExplorerEditTabEnabled));
            }
        }
        private bool isDataExplorerEditTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDesfirePICCAuthoringTabEnabled
        {
            get => isDesfirePICCAuthoringTabEnabled;
            set
            {
                isDesfirePICCAuthoringTabEnabled = value;
                OnPropertyChanged(nameof(IsDesfirePICCAuthoringTabEnabled));
            }
        }
        private bool isDesfirePICCAuthoringTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDesfireAuthenticationTabEnabled
        {
            get => isDesfireAuthenticationTabEnabled;
            set
            {
                isDesfireAuthenticationTabEnabled = value;
                OnPropertyChanged(nameof(IsDesfireAuthenticationTabEnabled));
            }
        }
        private bool isDesfireAuthenticationTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDesfireAppAuthenticationTabEnabled
        {
            get => isDesfireAppAuthenticationTabEnabled;
            set
            {
                isDesfireAppAuthenticationTabEnabled = value;
                OnPropertyChanged(nameof(IsDesfireAppAuthenticationTabEnabled));
            }
        }
        private bool isDesfireAppAuthenticationTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDesfireAppAuthoringTabEnabled
        {
            get => isDesfireAppAuthoringTabEnabled;
            set => SetProperty(ref isDesfireAppAuthoringTabEnabled, value);
        }
        private bool isDesfireAppAuthoringTabEnabled;

        /// <summary>
        ///
        /// </summary>
        public bool IsDesfireAppCreationTabEnabled
        {
            get => isDesfireAppCreationTabEnabled;
            set => SetProperty(ref isDesfireAppCreationTabEnabled, value);
        }
        private bool isDesfireAppCreationTabEnabled;

        /// <summary>
        /// Zero-based index of the currently selected tab, driven by <see cref="SelectedTaskType"/>.
        /// </summary>
        [XmlIgnore]
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set { _selectedTabIndex = value; OnPropertyChanged(nameof(SelectedTabIndex)); }
        }
        private int _selectedTabIndex;

        /// <summary>
        /// Updates the enabled state of the DESFire authoring and authentication tabs in one place to reduce duplication.
        /// </summary>
        /// <param name="fileAuthoring">Flag indicating whether file authoring UI is enabled.</param>
        /// <param name="dataExplorerEdit">Flag indicating whether the data explorer editing UI is enabled.</param>
        /// <param name="desfirePiccAuthoring">Flag indicating whether PICC authoring UI is enabled.</param>
        /// <param name="desfireAuthentication">Flag indicating whether DESFire authentication UI is enabled.</param>
        /// <param name="desfireAppAuthentication">Flag indicating whether DESFire application authentication UI is enabled.</param>
        /// <param name="desfireAppAuthoring">Flag indicating whether DESFire application authoring UI is enabled.</param>
        /// <param name="desfireAppCreation">Flag indicating whether DESFire application creation UI is enabled.</param>
        private void SetTabAvailability(
            bool fileAuthoring,
            bool dataExplorerEdit,
            bool desfirePiccAuthoring,
            bool desfireAuthentication,
            bool desfireAppAuthentication,
            bool desfireAppAuthoring,
            bool desfireAppCreation)
        {
            IsDesfireFileAuthoringTabEnabled = fileAuthoring;
            IsDataExplorerEditTabEnabled = dataExplorerEdit;
            IsDesfirePICCAuthoringTabEnabled = desfirePiccAuthoring;
            IsDesfireAuthenticationTabEnabled = desfireAuthentication;
            IsDesfireAppAuthenticationTabEnabled = desfireAppAuthentication;
            IsDesfireAppAuthoringTabEnabled = desfireAppAuthoring;
            IsDesfireAppCreationTabEnabled = desfireAppCreation;
            SelectFirstVisibleTab();
        }

        private void ApplyDeleteApplicationTabs()
        {
            if (SelectedDesfireDeleteAuthMethod == DesfireDeleteAuthMethod.ApplicationMasterKey0)
                SetTabAvailability(false, false, false, false, true, true, true);
            else
                SetTabAvailability(false, false, true, true, false, false, true);
        }

        private void SelectFirstVisibleTab()
        {
            if (IsDesfirePICCAuthoringTabEnabled) SelectedTabIndex = 0;
            else if (IsDesfireAppCreationTabEnabled) SelectedTabIndex = 1;
            else if (IsDesfireAppAuthoringTabEnabled) SelectedTabIndex = 2;
            else if (IsDesfireFileAuthoringTabEnabled) SelectedTabIndex = 3;
            else if (IsDataExplorerEditTabEnabled) SelectedTabIndex = 4;
            else SelectedTabIndex = HasPlugins ? 5 : 0;
        }

        /// <summary>
        /// Updates the status text and error level for a failed operation and refreshes the reader status.
        /// </summary>
        /// <param name="errorResult">The error result to assign to <see cref="CurrentTaskErrorLevel"/>.</param>
        /// <param name="messageFormat">The format string appended to <see cref="StatusText"/>.</param>
        /// <param name="args">Arguments used to format the status message.</param>
        private async Task SetErrorStatusAsync(ERROR errorResult, string messageFormat, params object[] args)
        {
            StatusText += string.Format(messageFormat, args);
            CurrentTaskErrorLevel = errorResult;
            await UpdateReaderStatusCommand.ExecuteAsync(false);
        }

        /// <summary>
        /// Updates the status text and error level for an operation and refreshes the reader status.
        /// </summary>
        /// <param name="operationResult">Result of the operation.</param>
        /// <param name="successFormat">Status message to append when the operation succeeds.</param>
        /// <param name="successArgs">Arguments for the success status message.</param>
        /// <param name="errorFormat">Status message to append when the operation fails.</param>
        /// <param name="errorArgs">Arguments for the error status message.</param>
        private async Task<bool> SetOperationResultAsync(
            ERROR operationResult,
            string successFormat,
            object[] successArgs,
            string errorFormat,
            object[] errorArgs)
        {
            if (operationResult == ERROR.NoError)
            {
                StatusText += string.Format(successFormat, successArgs);
                CurrentTaskErrorLevel = operationResult;
                await UpdateReaderStatusCommand.ExecuteAsync(false);
                return true;
            }

            await SetErrorStatusAsync(operationResult, errorFormat, errorArgs);
            return false;
        }

        /// <summary>
        /// Runs a check that a button of the task dialog starts. A task that runs in the task loop is prepared by the
        /// command delegator, which allows it to finish again; a button press is not, so the second press of a button
        /// would not have updated <see cref="IsTaskCompletedSuccessfully"/> or the reader status, and a command that
        /// threw would never have finished at all. One button at a time: the buttons share the reader, the error level
        /// and the guard against finishing twice, so a press while another button is still working is ignored, as the
        /// press of a button that is already running is.
        /// </summary>
        /// <param name="command">The check to run.</param>
        /// <returns>
        /// A task that completes when the check has run and the task has been finished, once, or at once when another
        /// button of the dialog is still working.
        /// </returns>
        private async Task RunFromUiAsync(Func<Task> command)
        {
            if (Interlocked.CompareExchange(ref uiCheckRunning, 1, 0) != 0)
            {
                return;
            }

            try
            {
                hasFinalizedTask = false;

                try
                {
                    await command();
                }
                finally
                {
                    // Does nothing when the command has finished the task itself.
                    await FinalizeTaskAsync();
                }
            }
            finally
            {
                Interlocked.Exchange(ref uiCheckRunning, 0);
            }
        }

        /// <summary>
        /// Finalizes a task by updating success state and reader status.
        /// </summary>
        private async Task FinalizeTaskAsync()
        {
            if (hasFinalizedTask)
            {
                return;
            }

            hasFinalizedTask = true;
            IsTaskCompletedSuccessfully = CurrentTaskErrorLevel == ERROR.NoError;
            await UpdateReaderStatusCommand.ExecuteAsync(false);
        }

        /// <summary>
        /// Encapsulates the resolved inputs for an application key change call.
        /// </summary>
        /// <param name="AppId">Target application identifier.</param>
        /// <param name="TargetKeyNo">Target key slot number.</param>
        /// <param name="TargetKeyType">Cryptographic type of the new key.</param>
        /// <param name="CurrentTargetKeyHex">Current key value for the target slot.</param>
        /// <param name="NewTargetKeyHex">New key value for the target slot.</param>
        /// <param name="NewTargetKeyVersion">Version byte for the new key.</param>
        /// <param name="MasterKeyHex">Authentication key value (key 0 when policy requires it).</param>
        /// <param name="MasterKeyType">Cryptographic type of the authentication key.</param>
        /// <param name="CurrentKeySettings">Current key settings used for authentication policy and provider builder context. They are not modified.</param>
        internal sealed record AppKeyChangePayload(
            uint AppId,
            byte TargetKeyNo,
            DESFireKeyType TargetKeyType,
            string CurrentTargetKeyHex,
            string NewTargetKeyHex,
            byte NewTargetKeyVersion,
            string MasterKeyHex,
            DESFireKeyType MasterKeyType,
            DESFireKeySettings CurrentKeySettings)
        {
            // A record prints all its members. This one holds three keys, which no log line or message may show.
            public override string ToString() =>
                $"AppKeyChangePayload {{ AppId = {AppId}, TargetKeyNo = {TargetKeyNo}, TargetKeyType = {TargetKeyType}, MasterKeyType = {MasterKeyType}, keys = [redacted] }}";
        }

        /// <summary>
        /// Builds the input payload for changing an application key.
        /// </summary>
        /// <param name="appId">Target application identifier.</param>
        /// <param name="keyNumberForChange">Target key slot number.</param>
        /// <param name="authKeyHex">Authentication key value (master key or targeted key).</param>
        /// <param name="oldKeyForTargetSlot">Current key value for the target slot.</param>
        /// <param name="newTargetKeyHex">New key value for the target slot, as obtained for the command.</param>
        /// <param name="currentKeySettings">Current key settings used for authentication policy and provider builder context.</param>
        /// <returns>Resolved change-key payload for provider calls.</returns>
        internal AppKeyChangePayload BuildAppKeyChangePayload(
            int appId,
            int keyNumberForChange,
            string authKeyHex,
            string oldKeyForTargetSlot,
            string newTargetKeyHex,
            DESFireKeySettings currentKeySettings)
        {
            return new AppKeyChangePayload(
                (uint)appId,
                (byte)keyNumberForChange,
                SelectedDesfireAppKeyEncryptionTypeTarget,
                oldKeyForTargetSlot,
                newTargetKeyHex,
                (byte)selectedDesfireAppKeyVersionTargetAsInt,
                authKeyHex,
                SelectedDesfireAppKeyEncryptionTypeCurrent,
                currentKeySettings);
        }

        private DESFireKeySettings GetGeneralDesfireKeyFlags()
        {
            var keySettings = DESFireKeySettings.ChangeKeyWithMasterKey;

            keySettings |= IsAllowChangeMKChecked ? DESFireKeySettings.AllowChangeMasterKey : 0;
            keySettings |= IsAllowListingWithoutMKChecked ? DESFireKeySettings.AllowFreeListingWithoutMasterKey : 0;
            keySettings |= IsAllowCreateDelWithoutMKChecked ? DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey : 0;
            keySettings |= IsAllowConfigChangableChecked ? DESFireKeySettings.ConfigurationChangeable : 0;

            return keySettings;
        }

        private DESFireKeySettings GetChangeKeyModeForApplication(int appId)
        {
            var changeKeyMode = appId == 0
                ? DESFireKeySettings.ChangeKeyWithMasterKey
                : (DESFireKeySettings)((DESFireKeySettings)SelectedDesfireAppKeySettingsCreateNewApp & DESFireKeySettings.ChangeKeyFrozen);

            AccessConditionValidation.EnsureValid(changeKeyMode);

            return changeKeyMode;
        }

        /// <summary>
        /// Builds the authentication status line for app-key changes.
        /// </summary>
        /// <param name="timestamp">Timestamp used for status output.</param>
        /// <param name="appId">Current application identifier.</param>
        /// <param name="appKeyNumber">Selected application key number.</param>
        /// <param name="selectedSettings">Selected key settings.</param>
        /// <param name="authKeyNo">Computed authentication key number.</param>
        internal static string BuildChangeAppKeyAuthStatusLine(
            DateTime timestamp,
            int appId,
            int appKeyNumber,
            DESFireKeySettings selectedSettings,
            int authKeyNo)
        {
            return string.Format(
                "{0}: AppID {1}, KeyNo {2}, Settings {3}, AuthKeyNo {4}\n",
                timestamp,
                appId,
                appKeyNumber,
                DescribeKeySettings(selectedSettings),
                authKeyNo);
        }

        /// <summary>
        /// Builds a readable string for DESFire key settings, ensuring change-key policies are visible.
        /// </summary>
        /// <param name="settings">Selected key settings.</param>
        /// <returns>Readable key settings string.</returns>
        internal static string DescribeKeySettings(DESFireKeySettings settings)
        {
            var parts = new List<string>();
            var changeKeyMode = settings & DESFireKeySettings.ChangeKeyFrozen;

            if (changeKeyMode == DESFireKeySettings.ChangeKeyWithMasterKey)
            {
                parts.Add(DESFireKeySettings.ChangeKeyWithMasterKey.ToString());
            }
            else if (changeKeyMode == DESFireKeySettings.ChangeKeyWithTargetedKeyNumber
                     || changeKeyMode == DESFireKeySettings.ChangeKeyFrozen)
            {
                parts.Add(changeKeyMode.ToString());
            }

            if (settings.HasFlag(DESFireKeySettings.AllowChangeMasterKey))
            {
                parts.Add(DESFireKeySettings.AllowChangeMasterKey.ToString());
            }

            if (settings.HasFlag(DESFireKeySettings.AllowFreeListingWithoutMasterKey))
            {
                parts.Add(DESFireKeySettings.AllowFreeListingWithoutMasterKey.ToString());
            }

            if (settings.HasFlag(DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey))
            {
                parts.Add(DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey.ToString());
            }

            if (settings.HasFlag(DESFireKeySettings.ConfigurationChangeable))
            {
                parts.Add(DESFireKeySettings.ConfigurationChangeable.ToString());
            }

            return parts.Count == 0 ? settings.ToString() : string.Join(", ", parts);
        }

        /// <summary>
        /// Determines the authentication key number for change-app-key operations.
        /// </summary>
        /// <param name="appId">Current application identifier.</param>
        /// <param name="currentKeySettings">Complete current key settings for the selected scope.</param>
        /// <param name="appKeyNumber">Selected application key number.</param>
        internal static int GetAuthKeyNumberForChangeAppKey(int appId, DESFireKeySettings currentKeySettings, int appKeyNumber)
        {
            if (appId == 0)
            {
                return 0;
            }

            var changeKeyMode = currentKeySettings & DESFireKeySettings.ChangeKeyFrozen;
            return changeKeyMode == DESFireKeySettings.ChangeKeyWithTargetedKeyNumber
                ? appKeyNumber
                : 0;
        }

        internal static bool IsChangeKeyFrozen(DESFireKeySettings currentKeySettings) =>
            (currentKeySettings & DESFireKeySettings.ChangeKeyFrozen) == DESFireKeySettings.ChangeKeyFrozen;

        /// <summary>
        /// Builds a warning line for frozen change-key policies.
        /// </summary>
        /// <param name="timestamp">Timestamp used for status output.</param>
        internal static string BuildChangeKeyFrozenWarningLine(DateTime timestamp)
        {
            return string.Format(
                "{0}: Warning: Change key policy is frozen (ChangeKeyFrozen).\n",
                timestamp);
        }

        /// <summary>
        /// Appends an authentication diagnostic status line for change-app-key operations.
        /// </summary>
        /// <param name="authKeyNo">Authentication key number used for the app.</param>
        /// <param name="currentKeySettings">Complete current settings used as ChangeKey context.</param>
        private void AppendChangeAppKeyAuthStatusLine(int authKeyNo, DESFireKeySettings currentKeySettings)
        {
            StatusText += BuildChangeAppKeyAuthStatusLine(
                DateTime.Now,
                AppNumberCurrentAsInt,
                selectedDesfireAppKeyNumberCurrentAsInt,
                currentKeySettings,
                authKeyNo);
        }

        private DESFireKeySettings BuildSelectedKeySettings(int appId)
        {
            var keySettings = GetGeneralDesfireKeyFlags();
            keySettings &= ~DESFireKeySettings.ChangeKeyFrozen;
            keySettings |= GetChangeKeyModeForApplication(appId);

            AccessConditionValidation.EnsureValid(keySettings);

            return keySettings;
        }

        private void UpdateOldAppKeyDefaults()
        {
            if (ShowAppKeyOldInputs)
            {
                return;
            }

            DesfireAppKeyCurrentOld = DesfireAppKeyCurrent ?? string.Empty;
            IsValidDesfireAppKeyCurrentOld = IsValidDesfireAppKeyCurrent;
        }

        /// <summary>
        ///
        /// </summary>
        public SettingsReaderWriter Settings => settings;

        /// <summary>
        ///
        /// </summary>
        public TaskType_MifareDesfireTask SelectedTaskType
        {
            get =>
                selectedAccessBitsTaskType;
            set
            {
                selectedAccessBitsTaskType = value;
                switch (value)
                {
                    case TaskType_MifareDesfireTask.None:
                        SetTabAvailability(false, false, false, false, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.ReadAppSettings:
                        // The panel with the application id and the key is enabled by the "authentication" flag; both
                        // checks read the application with that key.
                        SetTabAvailability(false, false, true, true, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.CheckAppKeyCount:
                        SetTabAvailability(false, false, true, true, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.AppExistCheck:
                        SetTabAvailability(false, false, false, false, false, false, true);
                        break;

                    case TaskType_MifareDesfireTask.ApplicationKeyChangeover:
                        SetTabAvailability(false, false, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.ApplicationKeySettingsChangeover:
                        SetTabAvailability(false, false, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.CreateApplication:
                        SetTabAvailability(false, false, true, true, false, false, true);
                        break;

                    case TaskType_MifareDesfireTask.AuthenticateApplication:
                        SetTabAvailability(false, false, false, true, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.CreateFile:
                        SetTabAvailability(true, false, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.DeleteApplication:
                        ApplyDeleteApplicationTabs();
                        break;

                    case TaskType_MifareDesfireTask.DeleteFile:
                        SetTabAvailability(true, false, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.FormatDesfireCard:
                        SetTabAvailability(false, false, true, true, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.PICCMasterKeyChangeover:
                        SetTabAvailability(false, false, true, true, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.PICCMasterKeySettingsChangeover:
                        SetTabAvailability(false, false, true, true, false, false, false);
                        break;

                    case TaskType_MifareDesfireTask.ReadData:
                        SetTabAvailability(true, true, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.WriteData:
                        SetTabAvailability(true, true, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.ChangeFileSettings:
                        SetTabAvailability(true, false, false, false, true, true, false);
                        break;

                    case TaskType_MifareDesfireTask.CheckFileSettings:
                        SetTabAvailability(true, false, false, false, true, true, false);
                        break;
                }
                OnPropertyChanged(nameof(SelectedTaskType));
                OnPropertyChanged(nameof(IsFormatTaskSelected));
                OnPropertyChanged(nameof(ShowAppKeyTargetInputs));
                OnPropertyChanged(nameof(ShowAppKeySettingsInputs));
                OnPropertyChanged(nameof(ShowAppKeySettingsEditButton));
                OnPropertyChanged(nameof(KeySettingsPanelHeader));
                OnPropertyChanged(nameof(TargetGroupHeader));
                OnPropertyChanged(nameof(ShowKeySettingsGroup));
                OnPropertyChanged(nameof(ShowAppKeyTargetSection));
                OnPropertyChanged(nameof(ShowPiccMasterKeyTargetInputs));
                OnPropertyChanged(nameof(ShowPiccMasterKeySettingsInputs));
                OnPropertyChanged(nameof(ShowPiccMasterKeyCurrentSection));
                OnPropertyChanged(nameof(ShowPiccMasterKeySettingsEditButton));
                OnPropertyChanged(nameof(ShowAppSettingsCheckModeSelector));
                OnPropertyChanged(nameof(ShowExpectedKeyPolicySelector));
                OnPropertyChanged(nameof(ShowAppLevelCurrentPanel));
                OnPropertyChanged(nameof(ShowAppKeyCountCheckInputs));
                OnPropertyChanged(nameof(ShowPiccMasterKeyAuthoringSection));
                OnPropertyChanged(nameof(ShowCreateApplicationInputs));
                OnPropertyChanged(nameof(ShowDeleteApplicationInputs));
                OnPropertyChanged(nameof(ShowAppKeyCurrentInputs));
                OnPropertyChanged(nameof(ShowAppKeyNumberInput));
                OnPropertyChanged(nameof(ShowAppKeyOldInputs));
                OnPropertyChanged(nameof(ShowFileAccessRights));
                OnPropertyChanged(nameof(ShowFileAuthoringCommands));
                OnPropertyChanged(nameof(ShowChangeFileSettingsButton));
                OnPropertyChanged(nameof(ShowCheckFileSettingsButton));
                RaiseFileSettingsSelectionChanged();

                UpdateOldAppKeyDefaults();
            }
        }
        private TaskType_MifareDesfireTask selectedAccessBitsTaskType;

        [XmlIgnore]
        public bool IsFormatTaskSelected => SelectedTaskType == TaskType_MifareDesfireTask.FormatDesfireCard;

        /// <summary>
        /// Gets a value indicating whether UI elements for providing a target application key should be shown.
        /// The target key is unnecessary when changing only the application key settings.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyTargetInputs => SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeyChangeover;

        /// <summary>
        /// Gets a value indicating whether the application key-settings controls should be shown.
        /// A key-change task uses them as the current ChangeKey builder context; a settings-change
        /// task uses them as the target settings to apply.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeySettingsInputs =>
            SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeyChangeover ||
            SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeySettingsChangeover;

        /// <summary>
        /// Gets a value indicating whether the application "Update Key Settings" action should be shown.
        /// Key-change tasks display the settings as context only and must not expose this action.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeySettingsEditButton =>
            SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeySettingsChangeover;

        /// <summary>
        /// Describes whether the visible settings are current ChangeKey context, settings the check task expects, or
        /// target settings to apply.
        /// </summary>
        [XmlIgnore]
        public string KeySettingsPanelHeader => ResourceLoader.GetResource(
            SelectedTaskType switch
            {
                TaskType_MifareDesfireTask.ApplicationKeyChangeover or TaskType_MifareDesfireTask.PICCMasterKeyChangeover
                    => "labelCurrentDesfireKeySettingsContext",
                TaskType_MifareDesfireTask.ReadAppSettings => "labelExpectedDesfireKeySettings",
                _ => "labelTargetDesfireKeySettings",
            });

        /// <summary>
        /// Gets the header of the right-hand group of the Card Mastering tab. The two check tasks show the settings they
        /// expect there; for the others it is the PICC key setup to apply.
        /// </summary>
        [XmlIgnore]
        public string TargetGroupHeader => ResourceLoader.GetResource(
            SelectedTaskType == TaskType_MifareDesfireTask.ReadAppSettings ||
            SelectedTaskType == TaskType_MifareDesfireTask.CheckAppKeyCount
                ? "groupBoxHeaderMifareDesfireExpectedAppSettings"
                : "groupBoxheaderMifareDesfireCardMasterSettingTarget");

        /// <summary>
        /// Gets a value indicating whether the target application key settings section should be shown.
        /// The target key section is unnecessary for file and data operations.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyTargetSection => SelectedTaskType != TaskType_MifareDesfireTask.CreateFile
                                               && SelectedTaskType != TaskType_MifareDesfireTask.DeleteFile
                                               && SelectedTaskType != TaskType_MifareDesfireTask.ReadData
                                               && SelectedTaskType != TaskType_MifareDesfireTask.WriteData
                                               && SelectedTaskType != TaskType_MifareDesfireTask.ChangeFileSettings
                                               && SelectedTaskType != TaskType_MifareDesfireTask.CheckFileSettings
                                               && SelectedTaskType != TaskType_MifareDesfireTask.DeleteApplication;

        /// <summary>
        /// Gets a value indicating whether UI elements for supplying the current application key should be shown.
        /// The current key inputs are unnecessary when reading or writing data.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyCurrentInputs => SelectedTaskType != TaskType_MifareDesfireTask.ReadData
                                               && SelectedTaskType != TaskType_MifareDesfireTask.WriteData;

        /// <summary>
        /// Gets a value indicating whether the key-number selector should be shown.
        /// Hidden for <see cref="TaskType_MifareDesfireTask.DeleteApplication"/> with
        /// <see cref="DesfireDeleteAuthMethod.ApplicationMasterKey0"/>: key 0 is always used.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyNumberInput => !(SelectedTaskType == TaskType_MifareDesfireTask.DeleteApplication
                                               && SelectedDesfireDeleteAuthMethod == DesfireDeleteAuthMethod.ApplicationMasterKey0)
                                             && ShowAppKeyCurrentInputs;

        /// <summary>
        /// Gets a value indicating whether UI elements for providing a target PICC master key should be shown.
        /// The target key is unnecessary when changing only the PICC master key settings.
        /// </summary>
        [XmlIgnore]
        public bool ShowPiccMasterKeyTargetInputs => SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeyChangeover;

        /// <summary>
        /// Gets a value indicating whether the PICC-level current-key inputs should be shown.
        /// Hidden for <see cref="TaskType_MifareDesfireTask.ReadAppSettings"/> and
        /// <see cref="TaskType_MifareDesfireTask.CheckAppKeyCount"/>, which show app-level inputs instead.
        /// </summary>
        [XmlIgnore]
        public bool ShowPiccMasterKeyCurrentSection => SelectedTaskType != TaskType_MifareDesfireTask.ReadAppSettings
                                                       && SelectedTaskType != TaskType_MifareDesfireTask.CheckAppKeyCount;

        /// <summary>
        /// Gets a value indicating whether the "Update Key Settings" edit button should be shown.
        /// Only relevant when the user is changing PICC master key settings, not when checking app settings.
        /// </summary>
        [XmlIgnore]
        public bool ShowPiccMasterKeySettingsEditButton => SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeySettingsChangeover;

        /// <summary>
        /// Gets a value indicating whether the PICC key-settings controls should be shown.
        /// A key-change task uses them as ELATEC builder context; a settings-change task uses
        /// them as the target settings to apply.
        /// </summary>
        [XmlIgnore]
        public bool ShowPiccMasterKeySettingsInputs =>
            SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeyChangeover ||
            SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeySettingsChangeover;

        /// <summary>
        /// Gets a value indicating whether the group with the key-settings check boxes should be shown: for the PICC key
        /// tasks (see <see cref="ShowPiccMasterKeySettingsInputs"/>) and, as the settings it expects, for
        /// <see cref="TaskType_MifareDesfireTask.ReadAppSettings"/>. It has its own property because the check boxes are
        /// not PICC inputs for that task; widening the PICC property would show PICC-only controls with them.
        /// </summary>
        [XmlIgnore]
        public bool ShowKeySettingsGroup => ShowPiccMasterKeySettingsInputs || ShowAppSettingsCheckModeSelector;

        /// <summary>
        /// Gets a value indicating whether the check-mode radio buttons should be shown.
        /// Only relevant for the <see cref="TaskType_MifareDesfireTask.ReadAppSettings"/> task.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppSettingsCheckModeSelector => SelectedTaskType == TaskType_MifareDesfireTask.ReadAppSettings;

        /// <summary>
        /// Gets a value indicating whether the expected change-key policy should be chosen. Only the exact comparison
        /// looks at it: the upper nibble of the key-settings byte is a policy, not a set of bits, so "all" and "any" of the
        /// ticked settings leave it out.
        /// </summary>
        [XmlIgnore]
        public bool ShowExpectedKeyPolicySelector =>
            ShowAppSettingsCheckModeSelector && AppSettingsCompareMode == DesfireAppSettingsCompareMode.Exact;

        /// <summary>
        /// Gets a value indicating whether the app-level current-key panel should be shown.
        /// True for both <see cref="TaskType_MifareDesfireTask.ReadAppSettings"/> and
        /// <see cref="TaskType_MifareDesfireTask.CheckAppKeyCount"/>.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppLevelCurrentPanel => SelectedTaskType == TaskType_MifareDesfireTask.ReadAppSettings
                                                || SelectedTaskType == TaskType_MifareDesfireTask.CheckAppKeyCount;

        /// <summary>
        /// Gets a value indicating whether the expected key count input and compare button should be shown.
        /// Only relevant for the <see cref="TaskType_MifareDesfireTask.CheckAppKeyCount"/> task.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyCountCheckInputs => SelectedTaskType == TaskType_MifareDesfireTask.CheckAppKeyCount;

        /// <summary>
        /// Gets or sets how the key-settings byte read from the card is compared with the expected settings: all ticked
        /// flags set, any ticked flag set, or the whole byte equal. Saved in the project file by name.
        /// </summary>
        public DesfireAppSettingsCompareMode AppSettingsCompareMode
        {
            get => appSettingsCompareMode;
            set
            {
                if (appSettingsCompareMode == value)
                {
                    return;
                }

                appSettingsCompareMode = value;
                OnPropertyChanged(nameof(AppSettingsCompareMode));
                OnPropertyChanged(nameof(IsCompareModeAll));
                OnPropertyChanged(nameof(IsCompareModeAny));
                OnPropertyChanged(nameof(IsCompareModeExact));
                OnPropertyChanged(nameof(IsAppSettingsExactMatch));
                OnPropertyChanged(nameof(ShowExpectedKeyPolicySelector));
            }
        }
        private DesfireAppSettingsCompareMode appSettingsCompareMode = DesfireAppSettingsCompareMode.AllSelected;

        /// <summary>
        /// Legacy form of <see cref="AppSettingsCompareMode"/>. Versions before it saved a yes/no: <see langword="true"/>
        /// is <see cref="DesfireAppSettingsCompareMode.Exact"/>. It is still read from project files that have it, but
        /// never written (see <see cref="ShouldSerializeIsAppSettingsExactMatch"/>). <see langword="false"/> changes
        /// nothing: it meant "all selected", which is the default, and setting it must not undo a mode set by a property
        /// that is read later, as the constructor that copies a task does.
        /// </summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool IsAppSettingsExactMatch
        {
            get => AppSettingsCompareMode == DesfireAppSettingsCompareMode.Exact;
            set
            {
                if (value)
                {
                    AppSettingsCompareMode = DesfireAppSettingsCompareMode.Exact;
                }
            }
        }

        /// <summary>
        /// Tells the serializer not to write <see cref="IsAppSettingsExactMatch"/>: it only reads it from older files.
        /// </summary>
        /// <returns>Always <see langword="false"/>.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3400:Methods should not return constants", Justification = "XmlSerializer ShouldSerialize pattern: the legacy flag is read but never written.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S2325:Methods and properties that don't access instance data should be static", Justification = "XmlSerializer finds the ShouldSerialize pattern on the instance.")]
        public bool ShouldSerializeIsAppSettingsExactMatch() => false;

        #region Key bindings

        private KeyBindingEntry[] keyBindings = Array.Empty<KeyBindingEntry>();

        /// <summary>
        /// Gets or sets the key slots of this task whose key comes from a secure key provider instead of from the project.
        /// A slot that has an entry here never uses its embedded key. The list is replaced as a whole and both accessors
        /// copy it: the dialog that edits a task copies every public property by reference, and a shared list would let a
        /// cancelled edit change the task.
        /// </summary>
        public KeyBindingEntry[] KeyBindings
        {
            get => KeyBindingList.Copy(keyBindings);
            set
            {
                keyBindings = KeyBindingList.Copy(value);
                OnPropertyChanged();
            }
        }

        /// <summary>Tells the serializer to write <see cref="KeyBindings"/> only when there are any, so that a task without bindings is saved as before.</summary>
        /// <returns><see langword="true"/> when the task has at least one key binding.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeKeyBindings() => keyBindings.Length > 0;

        /// <summary>Returns whether a slot has a key binding, usable or not; see <see cref="SecureKeySlots"/> for the slot ids.</summary>
        /// <param name="slotId">The slot id.</param>
        /// <returns><see langword="true"/> when the slot has an entry in <see cref="KeyBindings"/>.</returns>
        public bool IsKeyBound(string slotId) => KeyBindingList.IsBound(keyBindings, slotId);

        /// <summary>Returns a copy of the binding of a slot.</summary>
        /// <param name="slotId">The slot id.</param>
        /// <returns>The binding, or <see langword="null"/> when the slot has none.</returns>
        public KeyBindingEntry GetKeyBinding(string slotId) => KeyBindingList.Find(keyBindings, slotId)?.Clone();

        // The embedded key of a slot that is bound is not written, so a project that was moved to a provider does not
        // keep the old key beside the reference. The properties stay readable and writable, to load older projects.

        /// <summary>Tells the serializer not to write the embedded PICC master key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireMasterKeyCurrent() => !IsKeyBound(SecureKeySlots.DesfirePiccCurrent);

        /// <summary>Tells the serializer not to write the embedded new PICC master key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireMasterKeyTarget() => !IsKeyBound(SecureKeySlots.DesfirePiccNew);

        /// <summary>Tells the serializer not to write the embedded application key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireAppKeyCurrent() => !IsKeyBound(SecureKeySlots.DesfireAppCurrent);

        /// <summary>
        /// Tells the serializer not to write the embedded old application key of a bound slot. While the old-key inputs are
        /// not shown, the old key is only a copy of the application key (see <c>UpdateOldAppKeyDefaults</c>), and it stays
        /// a copy when the inputs appear later (a task changes to a key change). So it is not written when the application
        /// key is bound and the old key is hidden, or is still equal to the key it was copied from: the copy would put the
        /// key back into the file. An old key that someone typed differently is a key of its own and is written.
        /// </summary>
        /// <returns><see langword="true"/> when neither the old key's slot nor the key it mirrors is bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireAppKeyCurrentOld() =>
            !IsKeyBound(SecureKeySlots.DesfireAppOld) && !IsMirrorOfBoundApplicationKey();

        private bool IsMirrorOfBoundApplicationKey()
        {
            if (!IsKeyBound(SecureKeySlots.DesfireAppCurrent))
            {
                return false;
            }

            return !ShowAppKeyOldInputs
                || (!string.IsNullOrEmpty(DesfireAppKeyCurrent)
                    && string.Equals(DesfireAppKeyCurrentOld, DesfireAppKeyCurrent, StringComparison.Ordinal));
        }

        /// <summary>Tells the serializer not to write the embedded new application key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireAppKeyTarget() => !IsKeyBound(SecureKeySlots.DesfireAppNew);

        /// <summary>Tells the serializer not to write the embedded read key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireReadKeyCurrent() => !IsKeyBound(SecureKeySlots.DesfireRead);

        /// <summary>Tells the serializer not to write the embedded write key of a bound slot.</summary>
        /// <returns><see langword="true"/> when the slot is not bound.</returns>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public bool ShouldSerializeDesfireWriteKeyCurrent() => !IsKeyBound(SecureKeySlots.DesfireWrite);

        #endregion

        #region Key acquisition

        // Every command that touches the card asks for the keys it needs first, here, and goes on only with what comes back.
        // A slot with a key binding gets its key from the provider and never from the property; a slot without one is read
        // from the property and checked as it always was. This method is the only place that reads the key properties on
        // the way to the card.

        private Task<AcquiredKeys> AcquireKeysAsync(params KeyNeed[] needs) => AcquireKeysAsync(SamKeyPolicy.Refuse, needs);

        // A command that can use keys of the SAM says so with the policy (see MifareDesfireSetupViewModel.Sam.cs); every other command
        // refuses a slot that names one, before any card call.
        private async Task<AcquiredKeys> AcquireKeysAsync(SamKeyPolicy samPolicy, params KeyNeed[] needs)
        {
            // While a provider answers the dialog does not take input: what a person changes in the meantime would no longer
            // be what the keys were asked for.
            SetFetchingKeys(true);

            try
            {
                return await KeyAcquisition.AcquireAsync(needs, KeyBindings, SecureKeySlots.Desfire, EmbeddedKeyOf, KeyResolutionScope.Current, samPolicy);
            }
            finally
            {
                SetFetchingKeys(false);
            }
        }

        private bool isFetchingKeys;

        /// <summary>Gets whether the keys of a command are being obtained from their providers; the dialog is locked meanwhile.</summary>
        [XmlIgnore]
        public bool IsFetchingKeys => isFetchingKeys;

        /// <summary>Gets whether the inputs of the dialog take input: they do not while the keys of a command are being obtained.</summary>
        [XmlIgnore]
        public bool AreInputsEnabled => !isFetchingKeys;

        private void SetFetchingKeys(bool fetching)
        {
            if (isFetchingKeys == fetching)
            {
                return;
            }

            isFetchingKeys = fetching;
            OnPropertyChanged(nameof(IsFetchingKeys));
            OnPropertyChanged(nameof(AreInputsEnabled));
        }

        private string EmbeddedKeyOf(string slotId) => slotId switch
        {
            SecureKeySlots.DesfirePiccCurrent => DesfireMasterKeyCurrent,
            SecureKeySlots.DesfirePiccNew => DesfireMasterKeyTarget,
            SecureKeySlots.DesfireAppCurrent => DesfireAppKeyCurrent,
            SecureKeySlots.DesfireAppOld => DesfireAppKeyCurrentOld,
            SecureKeySlots.DesfireAppNew => DesfireAppKeyTarget,
            SecureKeySlots.DesfireRead => DesfireReadKeyCurrent,
            SecureKeySlots.DesfireWrite => DesfireWriteKeyCurrent,
            _ => throw new ArgumentOutOfRangeException(nameof(slotId), "Not a key slot of a DESFire task."),
        };

        private static KeyNeed Need(string slot, DESFireKeyType keyType, SecureKeyUsage usage, int applicationId, int keyNumber) =>
            new KeyNeed(slot, KeyAcquisition.AlgorithmOf(keyType), usage, applicationId < 0 ? (uint?)null : (uint)applicationId, keyNumber < 0 ? (int?)null : keyNumber);

        /// <summary>
        /// Returns whether a command may go on with the key of a slot. A key from a provider was checked when it was
        /// obtained. An embedded key is checked as before: it has to be hexadecimal text of the length of its type, and a
        /// command whose key is not does nothing.
        /// </summary>
        private static bool KeyIsUsable(AcquiredKeys keys, string slot, DESFireKeyType keyType) =>
            !keys.Failed
            && (keys.IsBound(slot) || CustomConverter.FormatMifareDesfireKeyStringWithSpacesEachByte(keys.Hex(slot), keyType) == KEY_ERROR.NO_ERROR);

        /// <summary>
        /// Says that the keys could not be obtained: the task ends with <see cref="ERROR.KeyUnavailable"/> and the line names
        /// the slot, never the reference or the provider's own words. The command has made no card call.
        /// </summary>
        private void ReportKeyUnavailable(AcquiredKeys keys)
        {
            StatusText += LocalizedStatusLine("textBoxStatusKeyUnavailable", DateTime.Now, keys.Failure?.Slot ?? string.Empty);
            StatusText += SamKeyProblemLine(keys.Failure);
            CurrentTaskErrorLevel = ERROR.KeyUnavailable;
        }

        #endregion

        #region Key slot editing

        // What the key slot editors of the dialog ask of the task (see IKeySlotHost). IsKeyBound and GetKeyBinding are above.

        /// <inheritdoc />
        public bool HasEmbeddedKey(string slotId) => !string.IsNullOrEmpty(EmbeddedKeyOf(slotId));

        /// <inheritdoc />
        public int ExpectedKeyHexLength(string slotId) => CustomConverter.GetExpectedKeyHexLength(KeyTypeOf(slotId));

        /// <inheritdoc />
        public void BindKeySlot(string slotId, string providerId, string reference)
        {
            ArgumentNullException.ThrowIfNull(providerId);
            ArgumentNullException.ThrowIfNull(reference);

            if (!SecureKeySlots.Desfire.Contains(slotId))
            {
                throw new ArgumentOutOfRangeException(nameof(slotId), "Not a key slot of a DESFire task.");
            }

            // The binding first and the key second: a slot has one or the other, and a failure in between leaves the binding.
            KeyBindings = KeyBindingList.With(keyBindings, new KeyBindingEntry { Slot = slotId, ProviderId = providerId, Reference = reference });

            // With the old-key inputs showing, the old key is a box of its own. When it holds a copy of the key that is
            // discarded here, it would carry the secret on in the project, so it goes too; an old key that differs stays.
            if (slotId == SecureKeySlots.DesfireAppCurrent
                && !string.IsNullOrEmpty(DesfireAppKeyCurrent)
                && string.Equals(DesfireAppKeyCurrentOld, DesfireAppKeyCurrent, StringComparison.Ordinal))
            {
                DesfireAppKeyCurrentOld = string.Empty;
            }

            SetEmbeddedKey(slotId, string.Empty);
        }

        /// <inheritdoc />
        public void UnbindKeySlot(string slotId)
        {
            // A task that was loaded can hold a key next to its binding (a file that was edited by hand): it is not
            // reactivated by "Use key", the person types the key again. It goes while the slot is still bound, so that no
            // save in between can write it.
            if (SecureKeySlots.Desfire.Contains(slotId) && IsKeyBound(slotId))
            {
                SetEmbeddedKey(slotId, string.Empty);
            }

            KeyBindings = KeyBindingList.Without(keyBindings, slotId);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> EmbeddedKeySlots() =>
            SecureKeySlots.Desfire.Where(slot => HasEmbeddedKey(slot) && IsWrittenToProject(slot)).ToList();

        /// <inheritdoc />
        public string GetEmbeddedKey(string slotId) => EmbeddedKeyOf(slotId) ?? string.Empty;

        // The rules the serializer asks, so that this is the list of what the file holds. With the old-key inputs hidden the
        // old key is a copy of the current one that the task keeps for itself: it is not a key of its own, and it goes with
        // the current key when that is bound.
        private bool IsWrittenToProject(string slotId) => slotId switch
        {
            SecureKeySlots.DesfirePiccCurrent => ShouldSerializeDesfireMasterKeyCurrent(),
            SecureKeySlots.DesfirePiccNew => ShouldSerializeDesfireMasterKeyTarget(),
            SecureKeySlots.DesfireAppCurrent => ShouldSerializeDesfireAppKeyCurrent(),
            SecureKeySlots.DesfireAppOld => ShouldSerializeDesfireAppKeyCurrentOld() && ShowAppKeyOldInputs,
            SecureKeySlots.DesfireAppNew => ShouldSerializeDesfireAppKeyTarget(),
            SecureKeySlots.DesfireRead => ShouldSerializeDesfireReadKeyCurrent(),
            SecureKeySlots.DesfireWrite => ShouldSerializeDesfireWriteKeyCurrent(),
            _ => throw new ArgumentOutOfRangeException(nameof(slotId), "Not a key slot of a DESFire task."),
        };

        private DESFireKeyType KeyTypeOf(string slotId) => slotId switch
        {
            SecureKeySlots.DesfirePiccCurrent => SelectedDesfireMasterKeyEncryptionTypeCurrent,
            SecureKeySlots.DesfirePiccNew => SelectedDesfireMasterKeyEncryptionTypeTarget,
            SecureKeySlots.DesfireAppCurrent => SelectedDesfireAppKeyEncryptionTypeCurrent,
            SecureKeySlots.DesfireAppOld => SelectedDesfireAppKeyEncryptionTypeCurrent,
            SecureKeySlots.DesfireAppNew => SelectedDesfireAppKeyEncryptionTypeTarget,
            SecureKeySlots.DesfireRead => SelectedDesfireReadKeyEncryptionType,
            SecureKeySlots.DesfireWrite => SelectedDesfireWriteKeyEncryptionType,
            _ => throw new ArgumentOutOfRangeException(nameof(slotId), "Not a key slot of a DESFire task."),
        };

        private void SetEmbeddedKey(string slotId, string value)
        {
            switch (slotId)
            {
                case SecureKeySlots.DesfirePiccCurrent:
                    DesfireMasterKeyCurrent = value;
                    break;
                case SecureKeySlots.DesfirePiccNew:
                    DesfireMasterKeyTarget = value;
                    break;
                case SecureKeySlots.DesfireAppCurrent:
                    DesfireAppKeyCurrent = value;
                    break;
                case SecureKeySlots.DesfireAppOld:
                    DesfireAppKeyCurrentOld = value;
                    break;
                case SecureKeySlots.DesfireAppNew:
                    DesfireAppKeyTarget = value;
                    break;
                case SecureKeySlots.DesfireRead:
                    DesfireReadKeyCurrent = value;
                    break;
                case SecureKeySlots.DesfireWrite:
                    DesfireWriteKeyCurrent = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(slotId), "Not a key slot of a DESFire task.");
            }
        }

        #endregion

        /// <summary>Gets or sets whether all ticked flags must be set; bound to a radio button.</summary>
        [XmlIgnore]
        public bool IsCompareModeAll
        {
            get => AppSettingsCompareMode == DesfireAppSettingsCompareMode.AllSelected;
            set { if (value) { AppSettingsCompareMode = DesfireAppSettingsCompareMode.AllSelected; } }
        }

        /// <summary>Gets or sets whether any ticked flag must be set; bound to a radio button.</summary>
        [XmlIgnore]
        public bool IsCompareModeAny
        {
            get => AppSettingsCompareMode == DesfireAppSettingsCompareMode.AnySelected;
            set { if (value) { AppSettingsCompareMode = DesfireAppSettingsCompareMode.AnySelected; } }
        }

        /// <summary>Gets or sets whether the whole byte must match; bound to a radio button.</summary>
        [XmlIgnore]
        public bool IsCompareModeExact
        {
            get => AppSettingsCompareMode == DesfireAppSettingsCompareMode.Exact;
            set { if (value) { AppSettingsCompareMode = DesfireAppSettingsCompareMode.Exact; } }
        }

        /// <summary>
        /// Gets a value indicating whether PICC master key authoring inputs should be shown.
        /// The PICC controls are unnecessary when creating or deleting applications.
        /// </summary>
        [XmlIgnore]
        public bool ShowPiccMasterKeyAuthoringSection => SelectedTaskType != TaskType_MifareDesfireTask.FormatDesfireCard
                                                         && SelectedTaskType != TaskType_MifareDesfireTask.CreateApplication
                                                         && SelectedTaskType != TaskType_MifareDesfireTask.DeleteApplication
                                                         && SelectedTaskType != TaskType_MifareDesfireTask.ChangeFileSettings;

        /// <summary>
        /// Gets a value indicating whether file access rights controls should be shown.
        /// The access rights are unnecessary when reading or writing file data.
        /// </summary>
        [XmlIgnore]
        public bool ShowFileAccessRights => SelectedTaskType != TaskType_MifareDesfireTask.ReadData
                                            && SelectedTaskType != TaskType_MifareDesfireTask.WriteData;

        /// <summary>
        /// Gets a value indicating whether file authoring commands should be shown.
        /// The create/delete actions are unnecessary when reading or writing file data or when changing or checking
        /// file settings.
        /// </summary>
        [XmlIgnore]
        public bool ShowFileAuthoringCommands => SelectedTaskType != TaskType_MifareDesfireTask.ReadData
                                                 && SelectedTaskType != TaskType_MifareDesfireTask.WriteData
                                                 && SelectedTaskType != TaskType_MifareDesfireTask.ChangeFileSettings
                                                 && SelectedTaskType != TaskType_MifareDesfireTask.CheckFileSettings;

        /// <summary>
        /// Gets a value indicating whether the Change File Settings button should be shown.
        /// </summary>
        [XmlIgnore]
        public bool ShowChangeFileSettingsButton => SelectedTaskType == TaskType_MifareDesfireTask.ChangeFileSettings;

        /// <summary>
        /// Gets a value indicating whether the read-only file-settings comparison button should be shown.
        /// </summary>
        [XmlIgnore]
        public bool ShowCheckFileSettingsButton => SelectedTaskType == TaskType_MifareDesfireTask.CheckFileSettings;

        #region Check File Settings: which settings are compared

        private bool isFileTypeCompared = true;
        private bool isFileSizeCompared = true;
        private bool isFileCommunicationModeCompared = true;
        private bool isFileReadRightCompared = true;
        private bool isFileWriteRightCompared = true;
        private bool isFileReadWriteRightCompared = true;
        private bool isFileChangeRightCompared = true;
        private DesfireFileSettingsCompareMode fileSettingsCompareMode = DesfireFileSettingsCompareMode.AllSelected;
        private NumericRelation fileSizeRelation = NumericRelation.Equal;

        /// <summary>
        /// Gets or sets a value indicating whether <see cref="TaskType_MifareDesfireTask.CheckFileSettings"/> compares the
        /// file type. A setting that is not compared is ignored. All the settings are compared by default, which is how
        /// the task behaved before it could choose.
        /// </summary>
        public bool IsFileTypeCompared
        {
            get => isFileTypeCompared;
            set { if (SetProperty(ref isFileTypeCompared, value)) { OnPropertyChanged(nameof(IsFileTypeInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the file size.</summary>
        public bool IsFileSizeCompared
        {
            get => isFileSizeCompared;
            set { if (SetProperty(ref isFileSizeCompared, value)) { OnPropertyChanged(nameof(IsFileSizeInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the communication mode.</summary>
        public bool IsFileCommunicationModeCompared
        {
            get => isFileCommunicationModeCompared;
            set { if (SetProperty(ref isFileCommunicationModeCompared, value)) { OnPropertyChanged(nameof(IsFileCommunicationModeInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the key that may read.</summary>
        public bool IsFileReadRightCompared
        {
            get => isFileReadRightCompared;
            set { if (SetProperty(ref isFileReadRightCompared, value)) { OnPropertyChanged(nameof(IsFileReadRightInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the key that may write.</summary>
        public bool IsFileWriteRightCompared
        {
            get => isFileWriteRightCompared;
            set { if (SetProperty(ref isFileWriteRightCompared, value)) { OnPropertyChanged(nameof(IsFileWriteRightInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the key that may read and write.</summary>
        public bool IsFileReadWriteRightCompared
        {
            get => isFileReadWriteRightCompared;
            set { if (SetProperty(ref isFileReadWriteRightCompared, value)) { OnPropertyChanged(nameof(IsFileReadWriteRightInputEnabled)); } }
        }

        /// <summary>Gets or sets a value indicating whether the file-settings check compares the key that may change the access rights.</summary>
        public bool IsFileChangeRightCompared
        {
            get => isFileChangeRightCompared;
            set { if (SetProperty(ref isFileChangeRightCompared, value)) { OnPropertyChanged(nameof(IsFileChangeRightInputEnabled)); } }
        }

        /// <summary>
        /// Gets or sets whether all of the compared settings, or at least one of them, have to match. Saved in the project
        /// file by name.
        /// </summary>
        public DesfireFileSettingsCompareMode FileSettingsCompareMode
        {
            get => fileSettingsCompareMode;
            set
            {
                if (SetProperty(ref fileSettingsCompareMode, value))
                {
                    OnPropertyChanged(nameof(IsFileCompareModeAll));
                    OnPropertyChanged(nameof(IsFileCompareModeAny));
                }
            }
        }

        /// <summary>
        /// Gets or sets how the size of the file is compared with the size entered: equal to, at least or at most. Saved in
        /// the project file by name. The other settings are compared for equality only.
        /// </summary>
        public NumericRelation FileSizeRelation
        {
            get => fileSizeRelation;
            set => SetProperty(ref fileSizeRelation, value);
        }

        /// <summary>
        /// Gets or sets a value indicating whether every compared setting has to match. It is the radio button of
        /// <see cref="FileSettingsCompareMode"/>, so it only acts when it is set to <see langword="true"/>.
        /// </summary>
        [XmlIgnore]
        public bool IsFileCompareModeAll
        {
            get => FileSettingsCompareMode == DesfireFileSettingsCompareMode.AllSelected;
            set { if (value) { FileSettingsCompareMode = DesfireFileSettingsCompareMode.AllSelected; } }
        }

        /// <summary>
        /// Gets or sets a value indicating whether one matching compared setting is enough. It is the radio button of
        /// <see cref="FileSettingsCompareMode"/>, so it only acts when it is set to <see langword="true"/>.
        /// </summary>
        [XmlIgnore]
        public bool IsFileCompareModeAny
        {
            get => FileSettingsCompareMode == DesfireFileSettingsCompareMode.AnySelected;
            set { if (value) { FileSettingsCompareMode = DesfireFileSettingsCompareMode.AnySelected; } }
        }

        /// <summary>
        /// Gets a value indicating whether the file tab offers the choice of what is compared: the check boxes, the size
        /// relation and the radio buttons. Only the file-settings check does.
        /// </summary>
        [XmlIgnore]
        public bool ShowFileSettingsSelection => SelectedTaskType == TaskType_MifareDesfireTask.CheckFileSettings;

        /// <summary>Gets a value indicating whether the plain captions of the file type, size and communication mode are shown (the check boxes replace them where the choice is offered).</summary>
        [XmlIgnore]
        public bool ShowFileCaptionLabels => !ShowFileSettingsSelection;

        /// <summary>Gets a value indicating whether the plain captions of the access rights are shown.</summary>
        [XmlIgnore]
        public bool ShowFileAccessRightCaptionLabels => ShowFileAccessRights && !ShowFileSettingsSelection;

        /// <summary>
        /// Gets a value indicating whether the file type can be edited: always, except where the choice is offered and the
        /// setting is not compared. (The input is shared with other tasks, so it must not follow the check box there.)
        /// </summary>
        [XmlIgnore]
        public bool IsFileTypeInputEnabled => !ShowFileSettingsSelection || IsFileTypeCompared;

        /// <summary>Gets a value indicating whether the file size and its relation can be edited.</summary>
        [XmlIgnore]
        public bool IsFileSizeInputEnabled => !ShowFileSettingsSelection || IsFileSizeCompared;

        /// <summary>Gets a value indicating whether the communication mode can be edited.</summary>
        [XmlIgnore]
        public bool IsFileCommunicationModeInputEnabled => !ShowFileSettingsSelection || IsFileCommunicationModeCompared;

        /// <summary>Gets a value indicating whether the read key can be edited.</summary>
        [XmlIgnore]
        public bool IsFileReadRightInputEnabled => !ShowFileSettingsSelection || IsFileReadRightCompared;

        /// <summary>Gets a value indicating whether the write key can be edited.</summary>
        [XmlIgnore]
        public bool IsFileWriteRightInputEnabled => !ShowFileSettingsSelection || IsFileWriteRightCompared;

        /// <summary>Gets a value indicating whether the read-write key can be edited.</summary>
        [XmlIgnore]
        public bool IsFileReadWriteRightInputEnabled => !ShowFileSettingsSelection || IsFileReadWriteRightCompared;

        /// <summary>Gets a value indicating whether the change key can be edited.</summary>
        [XmlIgnore]
        public bool IsFileChangeRightInputEnabled => !ShowFileSettingsSelection || IsFileChangeRightCompared;

        /// <summary>Tells the view that what depends on the task type has changed.</summary>
        private void RaiseFileSettingsSelectionChanged()
        {
            OnPropertyChanged(nameof(ShowFileSettingsSelection));
            OnPropertyChanged(nameof(ShowFileCaptionLabels));
            OnPropertyChanged(nameof(ShowFileAccessRightCaptionLabels));
            OnPropertyChanged(nameof(IsFileTypeInputEnabled));
            OnPropertyChanged(nameof(IsFileSizeInputEnabled));
            OnPropertyChanged(nameof(IsFileCommunicationModeInputEnabled));
            OnPropertyChanged(nameof(IsFileReadRightInputEnabled));
            OnPropertyChanged(nameof(IsFileWriteRightInputEnabled));
            OnPropertyChanged(nameof(IsFileReadWriteRightInputEnabled));
            OnPropertyChanged(nameof(IsFileChangeRightInputEnabled));
        }

        /// <summary>Collects which settings the task compares and how, as the dialog states it now.</summary>
        /// <returns>The selection.</returns>
        private DesfireFileSettingsSelection BuildFileSettingsSelection()
        {
            var kinds = DesfireFileSettingKinds.None;

            if (IsFileTypeCompared) { kinds |= DesfireFileSettingKinds.FileType; }
            if (IsFileSizeCompared) { kinds |= DesfireFileSettingKinds.FileSize; }
            if (IsFileCommunicationModeCompared) { kinds |= DesfireFileSettingKinds.CommunicationMode; }
            if (IsFileReadRightCompared) { kinds |= DesfireFileSettingKinds.Read; }
            if (IsFileWriteRightCompared) { kinds |= DesfireFileSettingKinds.Write; }
            if (IsFileReadWriteRightCompared) { kinds |= DesfireFileSettingKinds.ReadWrite; }
            if (IsFileChangeRightCompared) { kinds |= DesfireFileSettingKinds.Change; }

            return new DesfireFileSettingsSelection(kinds, FileSettingsCompareMode, FileSizeRelation);
        }

        #endregion

        /// <summary>
        /// Gets the expected and actual file settings of the last attempt of <see cref="TaskType_MifareDesfireTask.CheckFileSettings"/>,
        /// or <see langword="null"/> when that attempt compared nothing. It is replaced at the start of every attempt and
        /// every run. It is internal, so it is neither saved in a project nor copied when a task is edited.
        /// </summary>
        internal DesfireFileSettingsComparison LastFileSettingsComparison { get; private set; }

        /// <inheritdoc />
        string ITaskOutcomeDetails.OutcomeDetailsSection => "FileSettingsComparison";

        /// <inheritdoc />
        IReadOnlyDictionary<string, object> ITaskOutcomeDetails.GetOutcomeDetails() =>
            SelectedTaskType == TaskType_MifareDesfireTask.CheckFileSettings && LastFileSettingsComparison != null
                ? LastFileSettingsComparison.ToLogValues()
                : NoOutcomeDetails;

        private static readonly IReadOnlyDictionary<string, object> NoOutcomeDetails = new Dictionary<string, object>();

        /// <inheritdoc />
        void ITaskOutcomeDetails.ClearOutcomeDetails() => LastFileSettingsComparison = null;

        /// <summary>
        /// Gets a value indicating whether application creation inputs should be shown.
        /// </summary>
        [XmlIgnore]
        public bool ShowCreateApplicationInputs => SelectedTaskType == TaskType_MifareDesfireTask.CreateApplication;

        /// <summary>
        /// Gets a value indicating whether application deletion inputs should be shown.
        /// </summary>
        [XmlIgnore]
        public bool ShowDeleteApplicationInputs => SelectedTaskType == TaskType_MifareDesfireTask.DeleteApplication;

        /// <summary>
        /// Gets a value indicating whether UI elements for supplying the previous application key should be shown.
        /// These inputs are only needed when changing a non-PICC key using master-key mode (MK) for authentication.
        /// </summary>
        [XmlIgnore]
        public bool ShowAppKeyOldInputs
        {
            get
            {
                var changeKeyMode = GetChangeKeyModeForApplication(AppNumberCurrentAsInt);

                return changeKeyMode == DESFireKeySettings.ChangeKeyWithMasterKey
                       && SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeyChangeover
                       && AppNumberCurrentAsInt != 0
                       && selectedDesfireAppKeyNumberCurrentAsInt != 0;
            }
        }

        /// <summary>
        ///
        /// </summary>
        public string CurrentTaskIndex
        {
            get => currentTaskIndex;
            set
            {
                currentTaskIndex = value;
                IsValidSelectedTaskIndex = TaskIndexValidation.TryValidateTaskIndex(value, AvailableTasks, editedTaskReference ?? this, out _);
                int.TryParse(value, out selectedTaskIndexAsInt);
            }
        }
        private string currentTaskIndex;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int SelectedTaskIndexAsInt => selectedTaskIndexAsInt;
        private int selectedTaskIndexAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidSelectedTaskIndex
        {
            get => isValidSelectedTaskIndex;
            set
            {
                isValidSelectedTaskIndex = value;
                OnPropertyChanged(nameof(IsValidSelectedTaskIndex));
            }
        }
        private bool? isValidSelectedTaskIndex;

        /// <summary>
        /// The collection of available tasks for validation.
        /// </summary>
        [XmlIgnore]
        public ObservableCollection<object> AvailableTasks
        {
            get => availableTasks;
            set
            {
                availableTasks = value;
                RevalidateSelectedTaskIndex();
                RevalidateSelectedExecuteConditionTaskIndex();
            }
        }
        private ObservableCollection<object> availableTasks;

        private void RevalidateSelectedTaskIndex()
        {
            IsValidSelectedTaskIndex = TaskIndexValidation.TryValidateTaskIndex(CurrentTaskIndex, AvailableTasks, editedTaskReference ?? this, out _);
        }

        private void RevalidateSelectedExecuteConditionTaskIndex()
        {
            IsValidSelectedExecuteConditionTaskIndex = TaskIndexValidation.TryValidateExecuteConditionIndex(SelectedExecuteConditionTaskIndex, SelectedExecuteConditionErrorLevel, AvailableTasks, out _);
        }

        /// <summary>
        ///
        /// </summary>
        public string SelectedTaskDescription
        {
            get =>
                //classicKeyAKeyCurrent = SectorTrailer.Split(',')[0];
                selectedAccessBitsTaskDescription;
            set => selectedAccessBitsTaskDescription = value;
        }
        private string selectedAccessBitsTaskDescription;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsTaskCompletedSuccessfully
        {
            get => isTaskCompletedSuccessfully;
            set
            {
                if (isTaskCompletedSuccessfully == value)
                {
                    return;
                }

                isTaskCompletedSuccessfully = value;
                UiDispatcher.InvokeIfRequired(() => OnPropertyChanged(nameof(IsTaskCompletedSuccessfully)));
            }
        }
        private bool? isTaskCompletedSuccessfully;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool IsValidSelectedAccessBitsTaskIndex
        {
            get =>
                //classicKeyAKeyCurrent = SectorTrailer.Split(',')[0];
                isValidSelectedAccessBitsTaskIndex;
            set
            {
                isValidSelectedAccessBitsTaskIndex = value;
                OnPropertyChanged(nameof(IsValidSelectedAccessBitsTaskIndex));
            }
        }
        private bool isValidSelectedAccessBitsTaskIndex;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public string StatusText
        {
            get => statusText;
            set
            {
                statusText = value;
                OnPropertyChanged(nameof(StatusText));
            }
        }
        private string statusText;

        /// <summary>
        /// Result of this Task
        /// </summary>
        [XmlIgnore]
        public ERROR CurrentTaskErrorLevel { get; set; }

        [XmlIgnore]
        public TaskExecutionState ExecutionState { get; set; } = TaskExecutionState.NotStarted;

        [XmlIgnore]
        public ObservableCollection<TaskAttemptResult> AttemptResults { get; } = new ObservableCollection<TaskAttemptResult>();

        #region Key Properties Card Master

        [XmlIgnore]
        public string[] MifareDesfireKeys { get; set; }

        [XmlIgnore]
        public string[] MifareDesfireKeyCount { get; set; }

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidKeyVersionCurrent
        {
            get => isValidKeyVersionCurrent;
            private set
            {
                isValidKeyVersionCurrent = value;
                OnPropertyChanged(nameof(IsValidKeyVersionCurrent));
            }
        }
        private bool? isValidKeyVersionCurrent;

        /// <summary>
        ///
        /// </summary>
        public string KeyVersionCurrent
        {
            get => keyVersionCurrent;
            set
            {
                keyVersionCurrent = value?.ToUpperInvariant();

                if (TryParseDesfireByteValue(keyVersionCurrent, out var parsedVersion))
                {
                    keyVersionCurrentAsInt = parsedVersion;
                    keyVersionCurrent = parsedVersion.ToString("X2", CultureInfo.InvariantCulture);
                    IsValidKeyVersionCurrent = true;
                }
                else
                {
                    keyVersionCurrentAsInt = 0;
                    IsValidKeyVersionCurrent = false;
                }

                OnPropertyChanged(nameof(KeyVersionCurrent));
            }
        }
        private string keyVersionCurrent;
        private int keyVersionCurrentAsInt;

        /// <summary>
        ///
        /// </summary>
        public string KeyVersionTarget
        {
            get => keyVersionTarget;
            set
            {
                keyVersionTarget = value?.ToUpperInvariant();

                if (byte.TryParse(keyVersionTarget, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedVersion))
                {
                    keyVersionTargetAsInt = parsedVersion;
                    keyVersionTarget = parsedVersion.ToString("X2", CultureInfo.InvariantCulture);
                    IsValidKeyVersionTarget = true;
                }
                else
                {
                    keyVersionTargetAsInt = 0;
                    IsValidKeyVersionTarget = false;
                }

                OnPropertyChanged(nameof(KeyVersionTarget));
            }
        }
        private string keyVersionTarget;
        private int keyVersionTargetAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidKeyVersionTarget
        {
            get => isValidKeyVersionTarget;
            set
            {
                isValidKeyVersionTarget = value;
                OnPropertyChanged(nameof(IsValidKeyVersionTarget));
            }
        }
        private bool? isValidKeyVersionTarget;

        /// <summary>
        /// 
        /// </summary>
        public DESFireKeyType SelectedDesfireMasterKeyEncryptionTypeCurrent
        {
            get => selectedDesfireMasterKeyEncryptionTypeCurrent;
            set
            {
                selectedDesfireMasterKeyEncryptionTypeCurrent = value;
                OnPropertyChanged(nameof(SelectedDesfireMasterKeyEncryptionTypeCurrent));
                IsValidDesfireMasterKeyCurrent = string.IsNullOrEmpty(desfireMasterKeyCurrent) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireMasterKeyCurrent) && desfireMasterKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(value);
            }
        }
        private DESFireKeyType selectedDesfireMasterKeyEncryptionTypeCurrent;

        /// <summary>
        ///
        /// </summary>
        public string DesfireMasterKeyCurrent
        {
            get => desfireMasterKeyCurrent;
            set
            {
                desfireMasterKeyCurrent = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireMasterKeyEncryptionTypeCurrent));
                IsValidDesfireMasterKeyCurrent = (CustomConverter.IsInHexFormat(desfireMasterKeyCurrent) && desfireMasterKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireMasterKeyEncryptionTypeCurrent));
                OnPropertyChanged(nameof(DesfireMasterKeyCurrent));
            }
        }
        private string desfireMasterKeyCurrent;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireMasterKeyCurrent
        {
            get => isValidDesfireMasterKeyCurrent;
            set
            {
                isValidDesfireMasterKeyCurrent = value;
                OnPropertyChanged(nameof(IsValidDesfireMasterKeyCurrent));
            }
        }
        private bool? isValidDesfireMasterKeyCurrent;

        /// <summary>
        /// 
        /// </summary>
        public DESFireKeyType SelectedDesfireMasterKeyEncryptionTypeTarget
        {
            get => selectedDesfireMasterKeyEncryptionTypeTarget;
            set
            {
                selectedDesfireMasterKeyEncryptionTypeTarget = value;
                OnPropertyChanged(nameof(SelectedDesfireMasterKeyEncryptionTypeTarget));
                IsValidDesfireMasterKeyTarget = string.IsNullOrEmpty(desfireMasterKeyTarget) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireMasterKeyTarget) && desfireMasterKeyTarget.Length == CustomConverter.GetExpectedKeyHexLength(value);
            }
        }
        private DESFireKeyType selectedDesfireMasterKeyEncryptionTypeTarget;

        /// <summary>
        ///
        /// </summary>
        public string DesfireMasterKeyTarget
        {
            get => desfireMasterKeyTarget;
            set
            {
                desfireMasterKeyTarget = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireMasterKeyEncryptionTypeTarget));
                IsValidDesfireMasterKeyTarget = (
                    CustomConverter.IsInHexFormat(desfireMasterKeyTarget) &&
                    desfireMasterKeyTarget.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireMasterKeyEncryptionTypeTarget));
                OnPropertyChanged(nameof(DesfireMasterKeyTarget));
            }
        }
        private string desfireMasterKeyTarget;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireMasterKeyTarget
        {
            get => isValidDesfireMasterKeyTarget;
            set
            {
                isValidDesfireMasterKeyTarget = value;
                OnPropertyChanged(nameof(IsValidDesfireMasterKeyTarget));
            }
        }
        private bool? isValidDesfireMasterKeyTarget;

        #endregion Key Properties Card Master

        #region Key Properties App Master

        #region App Creation

        /// <summary>
        ///
        /// </summary>
        public DESFireKeyType SelectedDesfireAppKeyEncryptionTypeCreateNewApp
        {
            get => selectedCreateDesfireAppKeyEncryptionTypeCurrent;
            set
            {
                selectedCreateDesfireAppKeyEncryptionTypeCurrent = value;
                OnPropertyChanged(nameof(SelectedDesfireAppKeyEncryptionTypeCreateNewApp));
            }
        }
        private DESFireKeyType selectedCreateDesfireAppKeyEncryptionTypeCurrent;

        /// <summary>
        ///
        /// </summary>
        public string SelectedDesfireAppMaxNumberOfKeys
        {
            get => selectedDesfireAppMaxNumberOfKeys;
            set
            {
                if (int.TryParse(value, out selectedDesfireAppMaxNumberOfKeysAsInt))
                {
                    selectedDesfireAppMaxNumberOfKeys = value;
                }
                OnPropertyChanged(nameof(SelectedDesfireAppMaxNumberOfKeys));
            }
        }
        private string selectedDesfireAppMaxNumberOfKeys;
        private int selectedDesfireAppMaxNumberOfKeysAsInt;

        /// <summary>
        ///
        /// </summary>
        public AccessCondition_MifareDesfireAppCreation SelectedDesfireAppKeySettingsCreateNewApp
        {
            get => selectedDesfireAppKeySettingsTarget;
            set
            {
                selectedDesfireAppKeySettingsTarget = value;
                OnPropertyChanged(nameof(SelectedDesfireAppKeySettingsCreateNewApp));
                OnPropertyChanged(nameof(ShowAppKeyOldInputs));

                UpdateOldAppKeyDefaults();
            }
        }
        private AccessCondition_MifareDesfireAppCreation selectedDesfireAppKeySettingsTarget;

        /// <summary>
        /// Selects which principal authenticates before <c>DeleteApplication</c>.
        /// Persisted so project files remember the chosen method.
        /// Defaults to <see cref="DesfireDeleteAuthMethod.PiccMasterKey"/> for backward compatibility.
        /// </summary>
        public DesfireDeleteAuthMethod SelectedDesfireDeleteAuthMethod
        {
            get => selectedDesfireDeleteAuthMethod;
            set
            {
                selectedDesfireDeleteAuthMethod = value;
                OnPropertyChanged(nameof(SelectedDesfireDeleteAuthMethod));
                OnPropertyChanged(nameof(ShowAppKeyNumberInput));
                if (SelectedTaskType == TaskType_MifareDesfireTask.DeleteApplication)
                    ApplyDeleteApplicationTabs();
            }
        }
        private DesfireDeleteAuthMethod selectedDesfireDeleteAuthMethod = DesfireDeleteAuthMethod.PiccMasterKey;

        /// <summary>
        ///
        /// </summary>
        public string AppNumberNew
        {
            get => appNumberNew;
            set
            {
                appNumberNew = value != null && value.Length > 8 ? value.ToUpper().Remove(8) : value;
                IsValidAppNumberNew = TryParseDesfireAppId(value, out appNumberNewAsInt);
                OnPropertyChanged(nameof(AppNumberNew));
            }
        }
        private string appNumberNew;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int AppNumberNewAsInt => appNumberNewAsInt;
        private int appNumberNewAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidAppNumberNew
        {
            get => isValidAppNumberNew;
            set
            {
                isValidAppNumberNew = value;
                OnPropertyChanged(nameof(IsValidAppNumberNew));
            }
        }
        private bool? isValidAppNumberNew;

        /// <summary>
        /// Parses a DESFire application identifier from decimal or hexadecimal input.
        /// </summary>
        /// <param name="value">The user input to parse.</param>
        /// <param name="appId">The parsed application identifier.</param>
        /// <returns><c>true</c> when the input yields a valid app ID.</returns>
        private static bool TryParseDesfireAppId(string value, out int appId)
        {
            appId = 0;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();
            var isHex = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var candidate = isHex ? trimmed.Substring(2) : trimmed;

            if (isHex && int.TryParse(candidate, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out appId))
            {
                return appId <= (int)0xFFFFFF;
            }

            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out appId)
                   && appId <= (int)0xFFFFFF;
        }

        /// <summary>
        /// Parses a byte value from decimal or hexadecimal input.
        /// </summary>
        /// <param name="value">The user input to parse.</param>
        /// <param name="parsed">The parsed byte value.</param>
        /// <returns><c>true</c> when the input yields a valid byte.</returns>
        private static bool TryParseDesfireByteValue(string value, out byte parsed)
        {
            parsed = 0;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();
            var isHex = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var candidate = isHex ? trimmed.Substring(2) : trimmed;

            if (isHex && byte.TryParse(candidate, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed))
            {
                return true;
            }

            return byte.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);
        }

        /// <summary>
        /// Normalizes DESFire key input by stripping non-hex characters, uppercasing, and trimming to the expected length.
        /// </summary>
        /// <param name="value">The user-provided key input.</param>
        /// <param name="maxLength">The maximum number of hex characters to retain.</param>
        /// <returns>The normalized key string.</returns>
        private static string NormalizeDesfireKeyInput(string value, int maxLength = 32)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                if (Uri.IsHexDigit(character))
                {
                    builder.Append(char.ToUpperInvariant(character));
                }
            }

            var normalized = builder.ToString();
            return normalized.Length > maxLength ? normalized.Substring(0, maxLength) : normalized;
        }

        /// <summary>
        ///
        /// </summary>
        public bool IsAllowChangeMKChecked
        {
            get => isAllowChangeMKChecked;
            set
            {
                isAllowChangeMKChecked = value;
                OnPropertyChanged(nameof(IsAllowChangeMKChecked));
            }
        }
        private bool isAllowChangeMKChecked;

        /// <summary>
        ///
        /// </summary>
        public bool IsAllowListingWithoutMKChecked
        {
            get => isAllowListingWithoutMKChecked;
            set
            {
                isAllowListingWithoutMKChecked = value;
                OnPropertyChanged(nameof(IsAllowListingWithoutMKChecked));
            }
        }
        private bool isAllowListingWithoutMKChecked;

        /// <summary>
        ///
        /// </summary>
        public bool IsAllowCreateDelWithoutMKChecked
        {
            get => isAllowCreateDelWithoutMKChecked;
            set
            {
                isAllowCreateDelWithoutMKChecked = value;
                OnPropertyChanged(nameof(IsAllowCreateDelWithoutMKChecked));
            }
        }
        private bool isAllowCreateDelWithoutMKChecked;

        /// <summary>
        ///
        /// </summary>
        public bool IsAllowConfigChangableChecked
        {
            get => isAllowConfigChangableChecked;
            set
            {
                isAllowConfigChangableChecked = value;
                OnPropertyChanged(nameof(IsAllowConfigChangableChecked));
            }
        }
        private bool isAllowConfigChangableChecked;

        #endregion App Creation

        #region Key Properties App Master Current

        /// <summary>
        ///
        /// </summary>
        public DESFireKeyType SelectedDesfireAppKeyEncryptionTypeCurrent
        {
            get => selectedDesfireAppKeyEncryptionTypeCurrent;
            set
            {
                selectedDesfireAppKeyEncryptionTypeCurrent = value;
                OnPropertyChanged(nameof(SelectedDesfireAppKeyEncryptionTypeCurrent));
                IsValidDesfireAppKeyCurrent = string.IsNullOrEmpty(desfireAppKeyCurrent) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireAppKeyCurrent) && desfireAppKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(value);
                IsValidDesfireAppKeyCurrentOld = string.IsNullOrEmpty(desfireAppKeyCurrentOld) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireAppKeyCurrentOld) && desfireAppKeyCurrentOld.Length == CustomConverter.GetExpectedKeyHexLength(value);

                // An application cannot change the type of its keys, and the dialog has one box for the type: the new key
                // has the type of the current one. A task that was saved with another target type gets it back when the
                // properties are restored, because the target type is declared, and so restored, after this one.
                SelectedDesfireAppKeyEncryptionTypeTarget = value;
            }
        }
        private DESFireKeyType selectedDesfireAppKeyEncryptionTypeCurrent;

        /// <summary>
        ///
        /// </summary>
        public string SelectedDesfireAppKeyNumberCurrent
        {
            get => selectedDesfireAppKeyNumberCurrent;
            set
            {
                // Nothing (null or empty) is what a list writes while it is filled again, and then it writes its choice: it changes neither the
                // text nor the number. A text that is no number leaves the number at 0, and a command that must not take a key that it cannot
                // read for key 0 asks whether the last text was a number (the commands with a key of the SAM do). That text is kept, so that
                // what saves the task or copies its public properties carries it and not a number that was there before, and whatever sets it
                // again gets the same answer.
                if (!string.IsNullOrEmpty(value))
                {
                    var isNumber = int.TryParse(value, out selectedDesfireAppKeyNumberCurrentAsInt);
                    selectedDesfireAppKeyNumberCurrentIsUnreadable = !isNumber;
                    selectedDesfireAppKeyNumberCurrent = value;
                }
                OnPropertyChanged(nameof(SelectedDesfireAppKeyNumberCurrent));
                OnPropertyChanged(nameof(ShowAppKeyOldInputs));

                UpdateOldAppKeyDefaults();
            }
        }
        private string selectedDesfireAppKeyNumberCurrent;
        private int selectedDesfireAppKeyNumberCurrentAsInt;
        private bool selectedDesfireAppKeyNumberCurrentIsUnreadable;

        /// <summary>
        ///
        /// </summary>
        public string DesfireAppKeyCurrent
        {
            get => desfireAppKeyCurrent;
            set
            {
                desfireAppKeyCurrent = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeCurrent));
                IsValidDesfireAppKeyCurrent = (CustomConverter.IsInHexFormat(desfireAppKeyCurrent) && desfireAppKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeCurrent));
                OnPropertyChanged(nameof(DesfireAppKeyCurrent));

                UpdateOldAppKeyDefaults();
            }
        }
        private string desfireAppKeyCurrent;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireAppKeyCurrent
        {
            get => isValidDesfireAppKeyCurrent;
            set
            {
                isValidDesfireAppKeyCurrent = value;
                OnPropertyChanged(nameof(IsValidDesfireAppKeyCurrent));
            }
        }
        private bool? isValidDesfireAppKeyCurrent;

        /// <summary>
        /// Provides the previous value of the application key when using master-key (MK) change mode for non-PICC keys.
        /// </summary>
        public string DesfireAppKeyCurrentOld
        {
            get => desfireAppKeyCurrentOld;
            set
            {
                desfireAppKeyCurrentOld = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeCurrent));
                IsValidDesfireAppKeyCurrentOld = (CustomConverter.IsInHexFormat(desfireAppKeyCurrentOld) && desfireAppKeyCurrentOld.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeCurrent));
                OnPropertyChanged(nameof(DesfireAppKeyCurrentOld));
            }
        }
        private string desfireAppKeyCurrentOld;

        /// <summary>
        /// Indicates whether the previously configured application key adheres to the expected hex format and length.
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireAppKeyCurrentOld
        {
            get => isValidDesfireAppKeyCurrentOld;
            set
            {
                isValidDesfireAppKeyCurrentOld = value;
                OnPropertyChanged(nameof(IsValidDesfireAppKeyCurrentOld));
            }
        }
        private bool? isValidDesfireAppKeyCurrentOld;

        /// <summary>
        ///
        /// </summary>
        public string AppNumberCurrent
        {
            get => appNumberCurrent;
            set
            {
                // A task that never had a current application (the tasks of the Type 4 preset, a project saved without it) hands over null,
                // as does the copy that the dialog makes of it: the same form as AppNumberNew.
                appNumberCurrent = value != null && value.Length > 8 ? value.ToUpper().Remove(8) : value;
                IsValidAppNumberCurrent = TryParseDesfireAppId(value, out appNumberCurrentAsInt);
                OnPropertyChanged(nameof(AppNumberCurrent));
                OnPropertyChanged(nameof(IsAppKeyChangeEnabled));
                OnPropertyChanged(nameof(ShowAppKeyOldInputs));

                UpdateOldAppKeyDefaults();
            }
        }
        private string appNumberCurrent;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int AppNumberCurrentAsInt => appNumberCurrentAsInt;
        private int appNumberCurrentAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidAppNumberCurrent
        {
            get => isValidAppNumberCurrent;
            set
            {
                isValidAppNumberCurrent = value;
                OnPropertyChanged(nameof(IsValidAppNumberCurrent));
            }
        }
        private bool? isValidAppNumberCurrent;

        /// <summary>
        /// Gets a value indicating whether changing an application key is allowed for the current application ID.
        /// </summary>
        [XmlIgnore]
        public bool IsAppKeyChangeEnabled => AppNumberCurrentAsInt > 0;

        #endregion Key Properties App Master Current

        #region Key Properties App Master Target

        /// <summary>
        ///
        /// </summary>
        public DESFireKeyType SelectedDesfireAppKeyEncryptionTypeTarget
        {
            get => selectedDesfireAppKeyEncryptionTypeTarget;
            set
            {
                selectedDesfireAppKeyEncryptionTypeTarget = value;
                OnPropertyChanged(nameof(SelectedDesfireAppKeyEncryptionTypeTarget));
                IsValidDesfireAppKeyTarget = string.IsNullOrEmpty(desfireAppKeyTarget) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireAppKeyTarget) && desfireAppKeyTarget.Length == CustomConverter.GetExpectedKeyHexLength(value);
            }
        }
        private DESFireKeyType selectedDesfireAppKeyEncryptionTypeTarget;

        /// <summary>
        ///
        /// </summary>
        public string SelectedDesfireAppKeyVersionTarget
        {
            get => selectedDesfireAppKeyVersionTarget;
            set
            {
                selectedDesfireAppKeyVersionTarget = value?.ToUpperInvariant();

                if (TryParseDesfireByteValue(selectedDesfireAppKeyVersionTarget, out var parsedVersion))
                {
                    selectedDesfireAppKeyVersionTargetAsInt = parsedVersion;
                    selectedDesfireAppKeyVersionTarget = parsedVersion.ToString("X2", CultureInfo.InvariantCulture);
                    IsValidDesfireAppKeyVersionTarget = true;
                }
                else
                {
                    selectedDesfireAppKeyVersionTargetAsInt = 0;
                    IsValidDesfireAppKeyVersionTarget = false;
                }
                OnPropertyChanged(nameof(SelectedDesfireAppKeyVersionTarget));
            }
        }
        private string selectedDesfireAppKeyVersionTarget;
        private int selectedDesfireAppKeyVersionTargetAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireAppKeyVersionTarget
        {
            get => isValidDesfireAppKeyVersionTarget;
            set
            {
                isValidDesfireAppKeyVersionTarget = value;
                OnPropertyChanged(nameof(IsValidDesfireAppKeyVersionTarget));
            }
        }
        private bool? isValidDesfireAppKeyVersionTarget;

        /// <summary>
        ///
        /// </summary>
        public string DesfireAppKeyTarget
        {
            get => desfireAppKeyTarget;
            set
            {
                // The new key has the type the change command gives it: the target type, not the current one.
                desfireAppKeyTarget = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeTarget));
                IsValidDesfireAppKeyTarget = (
                    CustomConverter.IsInHexFormat(desfireAppKeyTarget) &&
                    desfireAppKeyTarget.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireAppKeyEncryptionTypeTarget));
                OnPropertyChanged(nameof(DesfireAppKeyTarget));
            }
        }
        private string desfireAppKeyTarget;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireAppKeyTarget
        {
            get => isValidDesfireAppKeyTarget;
            set
            {
                isValidDesfireAppKeyTarget = value;
                OnPropertyChanged(nameof(IsValidDesfireAppKeyTarget));
            }
        }
        private bool? isValidDesfireAppKeyTarget;

        /// <summary>
        ///
        /// </summary>
        public string AppNumberTarget
        {
            get => appNumberTarget;
            set
            {
                appNumberTarget = value?.Trim().ToUpperInvariant();
                IsValidAppNumberTarget = TryParseDesfireAppId(appNumberTarget, out appNumberTargetAsInt);
                OnPropertyChanged(nameof(AppNumberTarget));
            }
        }
        private string appNumberTarget;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int AppNumberTargetAsInt => appNumberTargetAsInt;
        private int appNumberTargetAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidAppNumberTarget
        {
            get => isValidAppNumberTarget;
            set
            {
                isValidAppNumberTarget = value;
                OnPropertyChanged(nameof(IsValidAppNumberTarget));
            }
        }
        private bool? isValidAppNumberTarget;

        #endregion Key Properties App Master Target

        #endregion

        #region Key Properties File Master

        #region File Creation

        /// <summary>
        ///
        /// </summary>
        public TaskAccessRights SelectedDesfireFileAccessRightReadWrite
        {
            get => selectedDesfireFileAccessRightReadWrite;
            set
            {
                selectedDesfireFileAccessRightReadWrite = value;
                OnPropertyChanged(nameof(SelectedDesfireFileAccessRightReadWrite));
            }
        }
        private TaskAccessRights selectedDesfireFileAccessRightReadWrite;

        /// <summary>
        ///
        /// </summary>
        public TaskAccessRights SelectedDesfireFileAccessRightChange
        {
            get => selectedDesfireFileAccessRightChange;
            set
            {
                selectedDesfireFileAccessRightChange = value;
                OnPropertyChanged(nameof(SelectedDesfireFileAccessRightChange));
            }
        }
        private TaskAccessRights selectedDesfireFileAccessRightChange;

        /// <summary>
        ///
        /// </summary>
        public TaskAccessRights SelectedDesfireFileAccessRightRead
        {
            get => selectedDesfireFileAccessRightRead;
            set
            {
                selectedDesfireFileAccessRightRead = value;
                OnPropertyChanged(nameof(SelectedDesfireFileAccessRightRead));
            }
        }
        private TaskAccessRights selectedDesfireFileAccessRightRead;

        /// <summary>
        ///
        /// </summary>
        public TaskAccessRights SelectedDesfireFileAccessRightWrite
        {
            get => selectedDesfireFileAccessRightWrite;
            set
            {
                selectedDesfireFileAccessRightWrite = value;
                OnPropertyChanged(nameof(SelectedDesfireFileAccessRightWrite));
            }
        }
        private TaskAccessRights selectedDesfireFileAccessRightWrite;

        /// <summary>
        ///
        /// </summary>
        public EncryptionMode SelectedDesfireFileCryptoMode
        {
            get => selectedDesfireFileCryptoMode;
            set
            {
                selectedDesfireFileCryptoMode = value;
                OnPropertyChanged(nameof(SelectedDesfireFileCryptoMode));
            }
        }
        private EncryptionMode selectedDesfireFileCryptoMode;

        /// <summary>
        ///
        /// </summary>
        public FileType_MifareDesfireFileType SelectedDesfireFileType
        {
            get => selectedDesfireFileType;
            set
            {
                selectedDesfireFileType = value;
                OnPropertyChanged(nameof(SelectedDesfireFileType));
            }
        }
        private FileType_MifareDesfireFileType selectedDesfireFileType;

        /// <summary>
        ///
        /// </summary>
        public string FileNumberCurrent
        {
            get => fileNumberCurrent;
            set
            {
                fileNumberCurrent = value;
                IsValidFileNumberCurrent = TryParseDesfireByteValue(value, out var parsedFileNumber);
                fileNumberCurrentAsInt = parsedFileNumber;
                OnPropertyChanged(nameof(FileNumberCurrent));
            }
        }
        private string fileNumberCurrent;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int FileNumberCurrentAsInt => fileNumberCurrentAsInt;
        private int fileNumberCurrentAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidFileNumberCurrent
        {
            get => isValidFileNumberCurrent;
            set
            {
                isValidFileNumberCurrent = value;
                OnPropertyChanged(nameof(IsValidFileNumberCurrent));
            }
        }
        private bool? isValidFileNumberCurrent;

        /// <summary>
        ///
        /// </summary>
        public string FileSizeCurrent
        {
            get => fileSizeCurrent;
            set
            {
                fileSizeCurrent = value;
                IsValidFileSizeCurrent = (int.TryParse(value, out fileSizeCurrentAsInt) && fileSizeCurrentAsInt >= 0 && fileSizeCurrentAsInt <= 8000);

                if (IsValidFileSizeCurrent != false)
                {
                    if (childNodeViewModelFromChip.Children.Any(x => x.DesfireFile != null))
                    {
                        try
                        {
                            childNodeViewModelFromChip.Children.Single(y => y.DesfireFile.FileID == FileNumberCurrentAsInt).DesfireFile = new MifareDesfireFileModel(new byte[FileSizeCurrentAsInt], 0);
                            childNodeViewModelTemp.Children.Single(y => y.DesfireFile.FileID == FileNumberCurrentAsInt).DesfireFile = new MifareDesfireFileModel(new byte[FileSizeCurrentAsInt], 0);
                        }
                        catch
                        {
                            return;
                        }

                    }
                    else
                    {
                        childNodeViewModelFromChip.Children.Add(new RFiDChipGrandChildLayerViewModel(new MifareDesfireFileModel(new byte[FileSizeCurrentAsInt], 0), null));
                        childNodeViewModelTemp.Children.Add(new RFiDChipGrandChildLayerViewModel(new MifareDesfireFileModel(new byte[FileSizeCurrentAsInt], 0), null));
                    }
                }

                OnPropertyChanged(nameof(FileSizeCurrent));
            }
        }
        private string fileSizeCurrent;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public int FileSizeCurrentAsInt => fileSizeCurrentAsInt;
        private int fileSizeCurrentAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidFileSizeCurrent
        {
            get => isValidFileSizeCurrent;
            set
            {
                isValidFileSizeCurrent = value;
                OnPropertyChanged(nameof(IsValidFileSizeCurrent));
            }
        }
        private bool? isValidFileSizeCurrent;

        #endregion File Creation

        #endregion Key Properties File Master

        #region DataExplorer

        /// <summary>
        ///
        /// </summary>
        public RFiDChipChildLayerViewModel ChildNodeViewModelFromChip
        {
            get => childNodeViewModelFromChip;
            set => childNodeViewModelFromChip = value;
        }
        private RFiDChipChildLayerViewModel childNodeViewModelFromChip;

        /// <summary>
        ///
        /// </summary>
        public RFiDChipChildLayerViewModel ChildNodeViewModelTemp
        {
            get => childNodeViewModelTemp;
            set
            {
                childNodeViewModelTemp = value;
                OnPropertyChanged(nameof(ChildNodeViewModelTemp));
            }
        }
        private RFiDChipChildLayerViewModel childNodeViewModelTemp;

        /// <summary>
        ///
        /// </summary>
        public RFiDChipGrandChildLayerViewModel GrandChildNodeViewModel => FindDesfireDataNode(ChildNodeViewModelTemp, FileNumberCurrentAsInt);

        /// <summary>
        /// Stores the most recently loaded DESFire data file path for optional refresh operations.
        /// </summary>
        public string DesfireDataFilePath
        {
            get => desfireDataFilePath;
            set
            {
                desfireDataFilePath = value;
                OnPropertyChanged(nameof(DesfireDataFilePath));
            }
        }

        /// <summary>
        /// Determines whether the DESFire data file should be reloaded before executing a write.
        /// </summary>
        public bool RefreshDesfireDataFromFileBeforeWrite
        {
            get => refreshDesfireDataFromFileBeforeWrite;
            set
            {
                refreshDesfireDataFromFileBeforeWrite = value;
                OnPropertyChanged(nameof(RefreshDesfireDataFromFileBeforeWrite));
            }
        }

        /// <summary>
        /// Stores the target file path used to save read DESFire data.
        /// </summary>
        public string DesfireReadDataFilePath
        {
            get => desfireReadDataFilePath;
            set
            {
                desfireReadDataFilePath = value;
                OnPropertyChanged(nameof(DesfireReadDataFilePath));
            }
        }

        /// <summary>
        /// Determines whether read data should overwrite the selected file on each read.
        /// </summary>
        public bool OverwriteReadDataFileOnRead
        {
            get => overwriteReadDataFileOnRead;
            set
            {
                overwriteReadDataFileOnRead = value;
                OnPropertyChanged(nameof(OverwriteReadDataFileOnRead));
            }
        }

        /// <summary>
        ///
        /// </summary>
        public DESFireKeyType SelectedDesfireReadKeyEncryptionType
        {
            get => selectedDesfireReadKeyEncryptionType;
            set
            {
                selectedDesfireReadKeyEncryptionType = value;
                OnPropertyChanged(nameof(SelectedDesfireReadKeyEncryptionType));
                IsValidDesfireReadKeyCurrent = string.IsNullOrEmpty(desfireReadKeyCurrent) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireReadKeyCurrent) && desfireReadKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(value);
            }
        }
        private DESFireKeyType selectedDesfireReadKeyEncryptionType;

        /// <summary>
        ///
        /// </summary>
        public string DesfireReadKeyCurrent
        {
            get => desfireReadKeyCurrent;
            set
            {
                desfireReadKeyCurrent = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireReadKeyEncryptionType));
                IsValidDesfireReadKeyCurrent = (
                    CustomConverter.IsInHexFormat(desfireReadKeyCurrent) &&
                    desfireReadKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireReadKeyEncryptionType));
                OnPropertyChanged(nameof(DesfireReadKeyCurrent));
            }
        }
        private string desfireReadKeyCurrent;

        /// <summary>
        ///
        /// </summary>
        public string SelectedDesfireReadKeyNumber
        {
            get => selectedDesfireReadKeyNumber;
            set
            {
                if (int.TryParse(value, out selectedDesfireReadKeyNumberAsInt))
                {
                    selectedDesfireReadKeyNumber = value;
                }
                OnPropertyChanged(nameof(SelectedDesfireReadKeyNumber));
            }
        }
        private string selectedDesfireReadKeyNumber;
        private int selectedDesfireReadKeyNumberAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireReadKeyCurrent
        {
            get => isValidDesfireReadKeyCurrent;
            set
            {
                isValidDesfireReadKeyCurrent = value;
                OnPropertyChanged(nameof(IsValidDesfireReadKeyCurrent));
            }
        }
        private bool? isValidDesfireReadKeyCurrent;

        /// <summary>
        ///
        /// </summary>
        public DESFireKeyType SelectedDesfireWriteKeyEncryptionType
        {
            get => selectedDesfireWriteKeyEncryptionType;
            set
            {
                selectedDesfireWriteKeyEncryptionType = value;
                OnPropertyChanged(nameof(SelectedDesfireWriteKeyEncryptionType));
                IsValidDesfireWriteKeyCurrent = string.IsNullOrEmpty(desfireWriteKeyCurrent) ? (bool?)null
                    : CustomConverter.IsInHexFormat(desfireWriteKeyCurrent) && desfireWriteKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(value);
            }
        }
        private DESFireKeyType selectedDesfireWriteKeyEncryptionType;

        /// <summary>
        ///
        /// </summary>
        public string DesfireWriteKeyCurrent
        {
            get => desfireWriteKeyCurrent;
            set
            {
                desfireWriteKeyCurrent = NormalizeDesfireKeyInput(value, CustomConverter.GetExpectedKeyHexLength(selectedDesfireWriteKeyEncryptionType));
                IsValidDesfireWriteKeyCurrent = (
                    CustomConverter.IsInHexFormat(desfireWriteKeyCurrent) &&
                    desfireWriteKeyCurrent.Length == CustomConverter.GetExpectedKeyHexLength(selectedDesfireWriteKeyEncryptionType));
                OnPropertyChanged(nameof(DesfireWriteKeyCurrent));
            }
        }
        private string desfireWriteKeyCurrent;

        /// <summary>
        ///
        /// </summary>
        public string SelectedDesfireWriteKeyNumber
        {
            get => selectedDesfireWriteKeyNumber;
            set
            {
                if (int.TryParse(value, out selectedDesfireWriteKeyNumberAsInt))
                {
                    selectedDesfireWriteKeyNumber = value;
                }
                OnPropertyChanged(nameof(SelectedDesfireWriteKeyNumber));
            }
        }
        private string selectedDesfireWriteKeyNumber;
        private int selectedDesfireWriteKeyNumberAsInt;

        /// <summary>
        ///
        /// </summary>
        [XmlIgnore]
        public bool? IsValidDesfireWriteKeyCurrent
        {
            get => isValidDesfireWriteKeyCurrent;
            set
            {
                isValidDesfireWriteKeyCurrent = value;
                OnPropertyChanged(nameof(IsValidDesfireWriteKeyCurrent));
            }
        }
        private bool? isValidDesfireWriteKeyCurrent;

        #endregion

        #endregion

        #region Commands

        public IAsyncRelayCommand CommandDelegator => new AsyncRelayCommand<TaskType_MifareDesfireTask>((x) => OnNewCommandDelegatorCall(x));
        private async Task OnNewCommandDelegatorCall(TaskType_MifareDesfireTask desfireTaskType)
        {
            hasFinalizedTask = false;

            try
            {
                switch (desfireTaskType)
                {
                    case TaskType_MifareDesfireTask.AppExistCheck:
                        await DoesAppExistCommand(new MifareDesfireChipModel());
                        break;

                    case TaskType_MifareDesfireTask.ApplicationKeyChangeover:
                        await OnNewChangeAppKeyCommand();
                        break;

                    case TaskType_MifareDesfireTask.ApplicationKeySettingsChangeover:
                        await OnNewChangeAppKeySettingsCommand();
                        break;

                    case TaskType_MifareDesfireTask.AuthenticateApplication:
                        await OnNewAuthenticateToCardApplicationCommand();
                        break;

                    case TaskType_MifareDesfireTask.CreateApplication:
                        await OnNewCreateAppCommand();
                        break;

                    case TaskType_MifareDesfireTask.CreateFile:
                        await OnNewCreateFileCommand();
                        break;

                    case TaskType_MifareDesfireTask.DeleteApplication:
                        await OnNewDeleteSignleCardApplicationCommand();
                        break;

                    case TaskType_MifareDesfireTask.DeleteFile:
                        await OnNewDeleteFileCommand();
                        break;

                    case TaskType_MifareDesfireTask.FormatDesfireCard:
                        await OnNewFormatDesfireCardCommand();
                        break;

                    case TaskType_MifareDesfireTask.PICCMasterKeyChangeover:
                        await OnNewChangeMasterCardKeyCommand();
                        break;

                    case TaskType_MifareDesfireTask.PICCMasterKeySettingsChangeover:
                        await OnNewChangeAppKeySettingsCommand();
                        break;

                    case TaskType_MifareDesfireTask.ReadAppSettings:
                        await ReadAppSettingsCommand();
                        break;

                    case TaskType_MifareDesfireTask.CheckAppKeyCount:
                        await CheckAppKeyCountCommand();
                        break;

                    case TaskType_MifareDesfireTask.ReadData:
                        await OnNewReadDataCommand();
                        break;

                    case TaskType_MifareDesfireTask.WriteData:
                        await OnNewWriteDataCommand();
                        break;

                    case TaskType_MifareDesfireTask.ChangeFileSettings:
                        await OnNewChangeFileSettingsCommand();
                        break;

                    case TaskType_MifareDesfireTask.CheckFileSettings:
                        await CheckFileSettingsCommand();
                        break;

                    default:
                        break;
                }
            }
            finally
            {
                await FinalizeTaskAsync();
            }
        }
        /// <summary>
        /// return new RelayCommand<LibLogicalAccessProvider>((_device) => OnNewCreateAppCommand(_device));
        /// </summary>
        public IAsyncRelayCommand CreateAppCommand => new AsyncRelayCommand(OnNewCreateAppCommand);
        private async Task OnNewCreateAppCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    // The ISO names are checked before the reader is touched and before a key is asked for: names that cannot be used, and
                    // a reader that cannot create them, end the task as a constraint of the protocol with nothing sent.
                    DesfireIsoNames isoNames = null;

                    if (HasApplicationIsoNames)
                    {
                        if (!TryGetApplicationIsoNames(out isoNames, out var isoProblem))
                        {
                            StatusText += string.Format("{0}: {1} ({2})\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusDesfireIsoNamesInvalid"), isoProblem);
                            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;

                            return;
                        }

                        if (!device.SupportsDesfireIsoNames)
                        {
                            StatusText += string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusDesfireIsoNamesUnsupported"));
                            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;

                            return;
                        }
                    }

                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, 0, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent))
                    {
                        DESFireKeySettings keySettings;
                        keySettings = (DESFireKeySettings)SelectedDesfireAppKeySettingsCreateNewApp;

                        keySettings |= IsAllowChangeMKChecked ? (DESFireKeySettings)1 : (DESFireKeySettings)0;
                        keySettings |= IsAllowListingWithoutMKChecked ? (DESFireKeySettings)2 : (DESFireKeySettings)0;
                        keySettings |= IsAllowCreateDelWithoutMKChecked ? (DESFireKeySettings)4 : (DESFireKeySettings)0;
                        keySettings |= IsAllowConfigChangableChecked ? (DESFireKeySettings)8 : (DESFireKeySettings)0;

                        if (IsValidAppNumberNew != false)
                        {
                            // The provider owns SearchTag -> Select PICC -> Authenticate -> CreateApplication.
                            var createResult = isoNames == null
                                ? await device.CreateMifareDesfireApplication(
                                    keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                    keySettings,
                                    SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                    SelectedDesfireAppKeyEncryptionTypeCreateNewApp,
                                    selectedDesfireAppMaxNumberOfKeysAsInt,
                                    AppNumberNewAsInt)
                                : await device.CreateMifareDesfireApplicationWithIsoNames(
                                    keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                    keySettings,
                                    SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                    SelectedDesfireAppKeyEncryptionTypeCreateNewApp,
                                    selectedDesfireAppMaxNumberOfKeysAsInt,
                                    AppNumberNewAsInt,
                                    isoNames);

                            if (createResult.Code == ERROR.AuthFailure)
                            {
                                // PICC may allow Create/Delete without master-key authentication.
                                StatusText += string.Format("{0}: PICC auth failed; retrying without authentication.\n", DateTime.Now);
                                createResult = isoNames == null
                                    ? await device.CreateMifareDesfireApplication(
                                        keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                        keySettings,
                                        SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                        SelectedDesfireAppKeyEncryptionTypeCreateNewApp,
                                        selectedDesfireAppMaxNumberOfKeysAsInt,
                                        AppNumberNewAsInt,
                                        authenticateToPICCFirst: false)
                                    : await device.CreateMifareDesfireApplicationWithIsoNames(
                                        keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                        keySettings,
                                        SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                        SelectedDesfireAppKeyEncryptionTypeCreateNewApp,
                                        selectedDesfireAppMaxNumberOfKeysAsInt,
                                        AppNumberNewAsInt,
                                        isoNames,
                                        authenticateToPICCFirst: false);
                            }

                            if (createResult.Code == ERROR.NoError)
                            {
                                StatusText += string.Format("{0}: Successfully Created AppID {1}\n", DateTime.Now, AppNumberNewAsInt);
                                CurrentTaskErrorLevel = createResult.Code;
                                SelectedDesfireAppKeyEncryptionTypeCurrent = SelectedDesfireAppKeyEncryptionTypeCreateNewApp;
                                AppNumberCurrent = AppNumberNew;
                            }
                            else
                            {
                                StatusText += string.Format("{0}: Unable to Create App: {1}\n", DateTime.Now, createResult.Message ?? createResult.Code.ToString());
                                CurrentTaskErrorLevel = createResult.Code;
                            }
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// return new RelayCommand<LibLogicalAccessProvider>((_device) => OnNewCreateAppCommand(_device));
        /// </summary>
        public IAsyncRelayCommand CreateFileCommand => new AsyncRelayCommand(OnNewCreateFileCommand);

        /// <summary>
        /// Gets the command that adds a Change File Settings task using the current file and key configuration.
        /// </summary>
        public IAsyncRelayCommand ChangeFileSettingsCommand => new AsyncRelayCommand(OnNewChangeFileSettingsCommand);
        private async Task OnNewCreateFileCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            accessRights.changeAccess = SelectedDesfireFileAccessRightChange;
            accessRights.readAccess = SelectedDesfireFileAccessRightRead;
            accessRights.writeAccess = SelectedDesfireFileAccessRightWrite;
            accessRights.readAndWriteAccess = SelectedDesfireFileAccessRightReadWrite;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    // The ISO file ID is checked before the reader is touched and before a key is asked for (see the application).
                    ushort isoFileId = 0;
                    var hasIsoFileId = IsoNewFileId != null;

                    if (hasIsoFileId)
                    {
                        var kindHasIsoId = SelectedDesfireFileType == FileType_MifareDesfireFileType.StdDataFile || SelectedDesfireFileType == FileType_MifareDesfireFileType.BackupFile;

                        if (!TryGetFileIsoId(out isoFileId) || !kindHasIsoId)
                        {
                            StatusText += string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusDesfireIsoFileIdInvalid"));
                            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;

                            return;
                        }

                        if (!device.SupportsDesfireIsoNames)
                        {
                            StatusText += string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusDesfireIsoNamesUnsupported"));
                            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;

                            return;
                        }
                    }

                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // Both readers authenticate with key 0 of the application to create a file, whichever key number is chosen
                    // for the checks: that is where the key is used, so that is what a provider is told.
                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent) && IsValidAppNumberCurrent != false)
                    {
                        // The provider owns the complete DESFire operation boundary:
                        // SearchTag (TWN4 LEGIC) -> Select -> Authenticate -> CreateFile.
                        var result = hasIsoFileId
                            ? await device.CreateMifareDesfireFileWithIsoId(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                SelectedDesfireFileType,
                                accessRights,
                                SelectedDesfireFileCryptoMode,
                                AppNumberCurrentAsInt,
                                FileNumberCurrentAsInt,
                                FileSizeCurrentAsInt,
                                isoFileId)
                            : await device.CreateMifareDesfireFile(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                SelectedDesfireFileType,
                                accessRights,
                                SelectedDesfireFileCryptoMode,
                                AppNumberCurrentAsInt,
                                FileNumberCurrentAsInt,
                                FileSizeCurrentAsInt);

                        if (result == ERROR.NoError)
                        {
                            StatusText += string.Format("{0}: Successfully Created FileNo: {1} with Size: {2} in AppID: {3}\n", DateTime.Now, FileNumberCurrentAsInt, FileSizeCurrentAsInt, AppNumberCurrentAsInt);
                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }

                        StatusText += string.Format("{0}: Unable to Create File: {1}\n", DateTime.Now, result.ToString());
                        CurrentTaskErrorLevel = result;
                        await UpdateReaderStatusCommand.ExecuteAsync(false);
                        return;
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// 
        /// </summary>
        public IAsyncRelayCommand ReadDataCommand => new AsyncRelayCommand(OnNewReadDataCommand);
        private async Task OnNewReadDataCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireRead, SelectedDesfireReadKeyEncryptionType, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, selectedDesfireReadKeyNumberAsInt));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireRead, SelectedDesfireReadKeyEncryptionType) && IsValidAppNumberCurrent != false)
                    {
                        // The provider owns the complete DESFire operation boundary:
                        // SelectApplication -> Authenticate -> ReadData.
                        var result = await device.ReadMiFareDESFireChipFile(
                            keys.Hex(SecureKeySlots.DesfireRead),
                            SelectedDesfireReadKeyEncryptionType,
                            selectedDesfireReadKeyNumberAsInt,
                            SelectedDesfireFileCryptoMode,
                            FileNumberCurrentAsInt,
                            AppNumberCurrentAsInt,
                            FileSizeCurrentAsInt);

                        if (result == ERROR.NoError)
                        {
                            FileSizeCurrent = device.MifareDESFireData.Length.ToString();
                            StatusText += string.Format("{0}: Successfully Read {2} Bytes Data from FileNo: {1} in AppID: {3}\n", DateTime.Now, FileNumberCurrentAsInt, FileSizeCurrentAsInt, AppNumberCurrentAsInt);

                            var fromChipNode = EnsureDesfireDataNode(childNodeViewModelFromChip, FileNumberCurrentAsInt);
                            var tempNode = EnsureDesfireDataNode(childNodeViewModelTemp, FileNumberCurrentAsInt);
                            fromChipNode.DesfireFile = new MifareDesfireFileModel(device.MifareDESFireData, (byte)FileNumberCurrentAsInt);
                            tempNode.DesfireFile = new MifareDesfireFileModel(device.MifareDESFireData, (byte)FileNumberCurrentAsInt);
                            CurrentTaskErrorLevel = result;
                            OnPropertyChanged(nameof(ChildNodeViewModelTemp));
                            OnPropertyChanged(nameof(ChildNodeViewModelFromChip));
                            SaveReadDataToFile(device.MifareDESFireData);
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }

                        await SetErrorStatusAsync(result, "{0}: Unable to Read File with FileID: {1}: {2}", DateTime.Now, FileNumberCurrentAsInt, result.ToString());
                        return;
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// Opens a data file and loads its hex payload into the in-memory DESFire buffer.
        /// </summary>
        public ICommand GetDataFromFileCommand => new RelayCommand(OnNewGetDataFromFileCommand);
        private void OnNewGetDataFromFileCommand()
        {
            var dlg = new OpenFileDialogViewModel
            {
                Title = ResourceLoader.GetResource("windowCaptionOpenProject"),
                Multiselect = false
            };

            if (dlg.Show(this.Dialogs) && dlg.FileName != null)
            {
                try
                {
                    if (TryLoadDesfireDataFromFile(dlg.FileName, out var bytes, out var errorMessage))
                    {
                        DesfireDataFilePath = dlg.FileName;
                        ApplyDesfireFileData(bytes);
                        StatusText += string.Format("{0}: Loaded {1} bytes from {2}\n", DateTime.Now, bytes.Length, Path.GetFileName(dlg.FileName));
                    }
                    else
                    {
                        StatusText += string.Format("{0}: Unable to load data file: {1}\n", DateTime.Now, errorMessage);
                    }
                }
                catch (Exception e)
                {
                    Log.ForContext<MifareDesfireSetupViewModel>().Error(e, "Mifare DESFire setup operation failed.");
                }
            }
        }

        /// <summary>
        /// Selects the target file to write DESFire read data to.
        /// </summary>
        public ICommand SelectReadDataFileCommand => new RelayCommand(OnNewSelectReadDataFileCommand);
        private void OnNewSelectReadDataFileCommand()
        {
            var dlg = new SaveFileDialogViewModel
            {
                Title = ResourceLoader.GetResource("windowCaptionSaveDesfireReadData"),
                Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                RestoreDirectory = true
            };

            if (dlg.Show(this.Dialogs) && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                DesfireReadDataFilePath = dlg.FileName;
            }
        }

        /// <summary>
        /// Writes the current DESFire buffer contents to the configured file, optionally reloading from disk.
        /// </summary>
        public IAsyncRelayCommand WriteDataCommand => new AsyncRelayCommand(OnNewWriteDataCommand);
        private async Task OnNewWriteDataCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            if (RefreshDesfireDataFromFileBeforeWrite)
            {
                if (string.IsNullOrWhiteSpace(DesfireDataFilePath))
                {
                    StatusText += string.Format("{0}: Data file refresh requested but no file has been selected.\n", DateTime.Now);
                    CurrentTaskErrorLevel = ERROR.Unknown;
                    return;
                }

                if (!TryLoadDesfireDataFromFile(DesfireDataFilePath, out var bytes, out var errorMessage))
                {
                    StatusText += string.Format("{0}: Unable to reload data file: {1}\n", DateTime.Now, errorMessage);
                    CurrentTaskErrorLevel = ERROR.Unknown;
                    return;
                }

                ApplyDesfireFileData(bytes);
            }

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);
                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireWrite, SelectedDesfireWriteKeyEncryptionType, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, selectedDesfireWriteKeyNumberAsInt));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireWrite, SelectedDesfireWriteKeyEncryptionType) && IsValidAppNumberCurrent != false)
                    {
                        if (!TryGetDesfireWritePayload(out var payload, out var errorMessage))
                        {
                            await SetErrorStatusAsync(ERROR.Unknown, "{0}: Unable to prepare DESFire data payload: {1}\n", DateTime.Now, errorMessage);
                            return;
                        }

                        // The provider owns the complete DESFire operation boundary:
                        // SelectApplication -> Authenticate -> WriteData.
                        var result = await device.WriteMiFareDESFireChipFile(
                            keys.Hex(SecureKeySlots.DesfireWrite),
                            SelectedDesfireWriteKeyEncryptionType,
                            selectedDesfireWriteKeyNumberAsInt,
                            SelectedDesfireFileCryptoMode,
                            FileNumberCurrentAsInt,
                            AppNumberCurrentAsInt,
                            payload);

                        if (result == ERROR.NoError)
                        {
                            StatusText += string.Format("{0}: Successfully Wrote {2} Bytes to FileNo: {1} with Size: {2} in AppID: {3}\n", DateTime.Now, FileNumberCurrentAsInt, GrandChildNodeViewModel.SelectedDataLengthInBytes, AppNumberCurrentAsInt);
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                        }

                        if (result == ERROR.NoError && SelectedDesfireFileType == FileType_MifareDesfireFileType.BackupFile && device.GetType() == typeof(ElatecNetProvider))
                        {
                            result = await device.CommitTransactionAsync();
                        }

                        if (result == ERROR.NoError)
                        {
                            if (SelectedDesfireFileType == FileType_MifareDesfireFileType.BackupFile)
                            {
                                StatusText += string.Format("{0}: Commit Successfully FileNo: {1} in AppID: {3}\n", DateTime.Now, FileNumberCurrentAsInt, GrandChildNodeViewModel.SelectedDataLengthInBytes, AppNumberCurrentAsInt);
                            }

                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }

                        await SetErrorStatusAsync(result, "{0}: Unable to Write Data: {1}\n", DateTime.Now, result.ToString());
                        return;
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        private bool TryLoadDesfireDataFromFile(string filePath, out byte[] data, out string errorMessage)
        {
            data = null;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(filePath))
            {
                errorMessage = "File path is empty.";
                return false;
            }

            if (!File.Exists(filePath))
            {
                errorMessage = "File does not exist.";
                return false;
            }

            var fileContents = File.ReadAllText(filePath);
            var discarded = 0;
            var parsedBytes = CustomConverter.GetBytes(fileContents, out discarded);

            if (parsedBytes.Length == 0)
            {
                errorMessage = "File does not contain any valid hex data.";
                return false;
            }

            data = parsedBytes;
            return true;
        }

        private void ApplyDesfireFileData(byte[] data)
        {
            var targetNode = EnsureDesfireDataNode(childNodeViewModelTemp, FileNumberCurrentAsInt);

            targetNode.DesfireFile = new MifareDesfireFileModel(data, (byte)FileNumberCurrentAsInt);
            targetNode.SelectedDataIndexStartInBytes = 0;
            targetNode.SelectedDataLengthInBytes = data.Length;

            OnPropertyChanged(nameof(ChildNodeViewModelTemp));
            OnPropertyChanged(nameof(ChildNodeViewModelFromChip));
        }

        /// <summary>
        /// Attempts to resolve the selected DESFire data slice for writing based on offset and length.
        /// </summary>
        /// <param name="payload">The resolved payload to write.</param>
        /// <param name="errorMessage">Error details when resolution fails.</param>
        /// <returns>True when a valid payload is produced; otherwise false.</returns>
        internal bool TryGetDesfireWritePayload(out byte[] payload, out string errorMessage)
        {
            payload = null;
            errorMessage = null;

            var targetNode = FindDesfireDataNode(childNodeViewModelTemp, FileNumberCurrentAsInt);
            if (targetNode?.DesfireFile?.Data == null)
            {
                errorMessage = "No DESFire data has been loaded.";
                return false;
            }

            var data = targetNode.DesfireFile.Data;
            var startIndex = targetNode.SelectedDataIndexStartInBytes;
            var length = targetNode.SelectedDataLengthInBytes;

            if (startIndex < 0)
            {
                errorMessage = "Start index must be zero or positive.";
                return false;
            }

            if (length <= 0)
            {
                errorMessage = "Length must be greater than zero.";
                return false;
            }

            if (startIndex + length > data.Length)
            {
                errorMessage = "Selected range exceeds available data length.";
                return false;
            }

            payload = new byte[length];
            Buffer.BlockCopy(data, startIndex, payload, 0, length);
            return true;
        }

        /// <summary>
        /// Finds the best matching DESFire data node for the current file number.
        /// </summary>
        /// <param name="parentNode">Parent node that holds DESFire file children.</param>
        /// <param name="fileId">File ID to match when available.</param>
        /// <returns>The matching node or null if none exist.</returns>
        private static RFiDChipGrandChildLayerViewModel FindDesfireDataNode(
            RFiDChipChildLayerViewModel parentNode,
            int fileId)
        {
            if (parentNode?.Children == null)
            {
                return null;
            }

            var dataNodes = parentNode.Children.Where(node => node?.DesfireFile != null).ToList();
            if (dataNodes.Count == 0)
            {
                return null;
            }

            var matchingNode = dataNodes.FirstOrDefault(node => node.DesfireFile.FileID == fileId);
            return matchingNode ?? dataNodes.FirstOrDefault();
        }

        /// <summary>
        /// Ensures a DESFire data node exists for the given file identifier.
        /// </summary>
        /// <param name="parentNode">Parent node that holds DESFire file children.</param>
        /// <param name="fileId">File ID to match.</param>
        /// <returns>A valid DESFire data node.</returns>
        private static RFiDChipGrandChildLayerViewModel EnsureDesfireDataNode(
            RFiDChipChildLayerViewModel parentNode,
            int fileId)
        {
            if (parentNode == null)
            {
                return null;
            }

            var node = FindDesfireDataNode(parentNode, fileId);
            if (node != null)
            {
                return node;
            }

            node = new RFiDChipGrandChildLayerViewModel(new MifareDesfireFileModel(new byte[0], (byte)fileId), parentNode);
            parentNode.Children.Add(node);
            return node;
        }

        /// <summary>
        /// Builds the output path for read data based on overwrite settings.
        /// </summary>
        /// <param name="timestamp">Timestamp used to suffix the file name when not overwriting.</param>
        /// <returns>The output path, or null when no target path is configured.</returns>
        internal string BuildReadDataOutputPath(DateTime timestamp)
        {
            if (string.IsNullOrWhiteSpace(DesfireReadDataFilePath))
            {
                return null;
            }

            if (OverwriteReadDataFileOnRead)
            {
                return DesfireReadDataFilePath;
            }

            var directory = Path.GetDirectoryName(DesfireReadDataFilePath);
            var baseName = Path.GetFileNameWithoutExtension(DesfireReadDataFilePath);
            var extension = Path.GetExtension(DesfireReadDataFilePath);
            var stamp = timestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var fileName = string.Format("{0}_{1}{2}", baseName, stamp, extension);

            return string.IsNullOrWhiteSpace(directory)
                ? fileName
                : Path.Combine(directory, fileName);
        }

        private void SaveReadDataToFile(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                StatusText += string.Format("{0}: No data available to save.\n", DateTime.Now);
                return;
            }

            var outputPath = BuildReadDataOutputPath(DateTime.Now);
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                StatusText += string.Format("{0}: Read data file path is not configured.\n", DateTime.Now);
                return;
            }

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
            {
                StatusText += string.Format("{0}: Target directory does not exist: {1}\n", DateTime.Now, directory);
                return;
            }

            try
            {
                var hexPayload = CustomConverter.HexToString(data);
                File.WriteAllText(outputPath, hexPayload);
                StatusText += string.Format("{0}: Saved read data to {1}\n", DateTime.Now, outputPath);
            }
            catch (Exception e)
            {
                Log.ForContext<MifareDesfireSetupViewModel>().Error(e, "Mifare DESFire setup operation failed.");
                StatusText += string.Format("{0}: Unable to save read data: {1}\n", DateTime.Now, e.Message);
            }
        }

        /// <summary>
        /// Changes the selected DESFire application key with the provided new key value and version. Only when the APP ID is > 0.
        /// </summary>
        public IAsyncRelayCommand ChangeAppKeyCommand => new AsyncRelayCommand(OnNewChangeAppKeyCommand);
        private async Task OnNewChangeAppKeyCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            if (ShouldBlockAppKeyChange())
            {
                return;
            }

            IsDesfireAppCreationTabEnabled = false;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var currentKeySettings = BuildSelectedKeySettings(AppNumberCurrentAsInt);
                    var authKeyNo = GetAuthKeyNumberForChangeAppKey(
                        AppNumberCurrentAsInt,
                        currentKeySettings,
                        selectedDesfireAppKeyNumberCurrentAsInt);

                    if (IsChangeKeyFrozen(currentKeySettings))
                    {
                        StatusText += BuildChangeKeyFrozenWarningLine(DateTime.Now);
                        CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
                        await UpdateReaderStatusCommand.ExecuteAsync(false);
                        return;
                    }

                    var keyNumberForChange = AppNumberCurrentAsInt == 0 ? 0 : selectedDesfireAppKeyNumberCurrentAsInt;
                    var numberOfKeys = AppNumberCurrentAsInt == 0 ? 1 : 15;

                    // A key change uses three keys: the one that authenticates, the one that is replaced (the same key unless
                    // the old-key inputs are shown) and the new one. All of them are obtained now, before the card is
                    // touched, so that a key that cannot be obtained costs nothing.
                    // Whether the old-key inputs are shown is decided once, here: the dialog stays editable while a provider
                    // answers, and the keys that were asked for must be the keys the command goes on to use.
                    var showOldInputs = ShowAppKeyOldInputs;

                    var needs = new List<KeyNeed>
                    {
                        Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, authKeyNo),
                    };

                    if (showOldInputs)
                    {
                        needs.Add(Need(SecureKeySlots.DesfireAppOld, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.ChangeKeyCurrent, AppNumberCurrentAsInt, keyNumberForChange));
                    }

                    needs.Add(Need(SecureKeySlots.DesfireAppNew, SelectedDesfireAppKeyEncryptionTypeTarget, SecureKeyUsage.ChangeKeyNew, AppNumberCurrentAsInt, keyNumberForChange));

                    var keys = await AcquireKeysAsync(SamPolicyOf(device), needs.ToArray());

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (!keys.Failed && keys.IsSam(SecureKeySlots.DesfireAppCurrent))
                    {
                        if (IsValidAppNumberCurrent != false && IsValidAppNumberTarget != false)
                        {
                            await ChangeApplicationKeyWithSamAsync(device, keys, authKeyNo, keyNumberForChange, showOldInputs);
                        }
                        else
                        {
                            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                        }

                        return;
                    }

                    var authKeyValue = keys.Failed ? null : keys.Hex(SecureKeySlots.DesfireAppCurrent);
                    var oldKeyForTargetSlot = keys.Failed ? null : keys.Hex(showOldInputs ? SecureKeySlots.DesfireAppOld : SecureKeySlots.DesfireAppCurrent);
                    var newKeyValue = keys.Failed ? null : keys.Hex(SecureKeySlots.DesfireAppNew);

                    var isAuthKeyValid = KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent);
                    var isOldKeyValid = !showOldInputs || KeyIsUsable(keys, SecureKeySlots.DesfireAppOld, SelectedDesfireAppKeyEncryptionTypeCurrent);

                    if (isAuthKeyValid && isOldKeyValid)
                    {
                        AppendChangeAppKeyAuthStatusLine(authKeyNo, currentKeySettings);

                        var result = await device.AuthToMifareDesfireApplication(
                                authKeyValue,
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                authKeyNo,
                                AppNumberCurrentAsInt);

                        if (IsValidAppNumberCurrent != false &&
                            IsValidAppNumberTarget != false &&
                            (keys.IsBound(SecureKeySlots.DesfireAppNew) || IsValidDesfireAppKeyTarget != false) &&
                            IsValidDesfireAppKeyVersionTarget != false &&
                            result == ERROR.NoError)
                        {
                            StatusText += string.Format("{0}: Successfully Authenticated to AppID {1}\n", DateTime.Now, AppNumberCurrentAsInt);
                            await TryUpdateKeyVersionAsync(device, keyNumberForChange);

                            var payload = BuildAppKeyChangePayload(
                                AppNumberCurrentAsInt,
                                keyNumberForChange,
                                authKeyValue,
                                oldKeyForTargetSlot,
                                newKeyValue,
                                currentKeySettings);

                            var changeCommandResult = await device.ChangeMifareDesfireKeyAsync(
                                payload.AppId,
                                payload.TargetKeyNo,
                                payload.TargetKeyType,
                                payload.CurrentTargetKeyHex,
                                payload.NewTargetKeyHex,
                                payload.NewTargetKeyVersion,
                                payload.MasterKeyHex,
                                payload.MasterKeyType,
                                payload.CurrentKeySettings);

                            // Verify the change by authenticating with the new key in a fresh session.
                            // This is the authoritative result — some providers report AuthFailure from
                            // ChangeKey even when the card accepted the new key material.
                            result = await VerifyChangedApplicationKeyAsync(
                                device,
                                (int)payload.AppId,
                                payload.TargetKeyNo,
                                payload.NewTargetKeyHex,
                                payload.TargetKeyType);

                            if (changeCommandResult != ERROR.NoError && result == ERROR.NoError)
                            {
                                Log.ForContext<MifareDesfireSetupViewModel>().Warning(
                                    "ChangeKey reported {CommandOutcome} but fresh authentication succeeded for AppId={AppId} KeyNo={KeyNo}; treating as success.",
                                    changeCommandResult, payload.AppId, payload.TargetKeyNo);
                            }

                            if (await SetOperationResultAsync(
                                    result,
                                    "{0}: Successfully Changed Key {1} of AppID {2}\n",
                                    new object[] { DateTime.Now, selectedDesfireAppKeyNumberCurrentAsInt, AppNumberCurrentAsInt },
                                    "{0}: Unable to Change Key {1} of AppID {2}: {3}\n",
                                    new object[] { DateTime.Now, selectedDesfireAppKeyNumberCurrentAsInt, AppNumberCurrentAsInt, result.ToString() }))
                            {
                                return;
                            }
                            return;
                        }
                        else
                        {
                            await SetOperationResultAsync(
                                result,
                                "{0}: Successfully Changed Key {1} of AppID {2}\n",
                                new object[] { DateTime.Now, selectedDesfireAppKeyNumberCurrentAsInt, AppNumberTargetAsInt },
                                "{0}: Unable to Change Key {1} of AppID {2}: {3}\n",
                                new object[] { DateTime.Now, selectedDesfireAppKeyNumberCurrentAsInt, AppNumberTargetAsInt, result.ToString() });
                            return;
                        }
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// Verifies a reported key change by authenticating to the same scope and key slot with the new
        /// key via a fresh provider session. The provider's <see cref="ReaderDevice.VerifyMifareDesfireKeyChange"/>
        /// handles any SDK session invalidation needed before the authoritative check.
        /// </summary>
        /// <param name="device">Reader device that performed the key change.</param>
        /// <param name="appId">Application identifier, or 0 for PICC scope.</param>
        /// <param name="keyNumber">Changed key slot.</param>
        /// <param name="newKey">New key value.</param>
        /// <param name="newKeyType">Cryptographic type of the new key.</param>
        /// <returns>Authoritative post-change authentication result.</returns>
        private async Task<ERROR> VerifyChangedApplicationKeyAsync(
            ReaderDevice device,
            int appId,
            int keyNumber,
            string newKey,
            DESFireKeyType newKeyType)
        {
            var verificationResult = await device.VerifyMifareDesfireKeyChange(newKey, newKeyType, keyNumber, appId);

            Log.ForContext<MifareDesfireSetupViewModel>().Information(
                "VerifyChangedApplicationKey: AppId={AppId} KeyNo={KeyNumber} KeyType={KeyType} Outcome={Outcome}",
                appId, keyNumber, newKeyType, verificationResult);

            StatusText += verificationResult == ERROR.NoError
                ? string.Format("{0}: Verified changed key {1} of AppID {2} by fresh authentication\n",
                    DateTime.Now, keyNumber, appId)
                : string.Format("{0}: Unable to verify changed key {1} of AppID {2}: {3}\n",
                    DateTime.Now, keyNumber, appId, verificationResult);

            return verificationResult;
        }

        /// <summary>
        /// Sets a status reminder if the PICC master key should be used instead of an application key.
        /// </summary>
        /// <returns>True when the change-app-key command should be blocked.</returns>
        private bool ShouldBlockAppKeyChange()
        {
            if (AppNumberCurrentAsInt > 0)
            {
                return false;
            }

            StatusText = string.Format(
                "{0}: Select the PICC master key tab to change the PICC master key (App ID 0).\n",
                DateTime.Now);
            return true;
        }

        /// <summary>
        /// Authenticates with the selected PICC or application master key and updates the DESFire key settings.
        /// For PICC (AID 0) the change-key bits are forced to 0x00; applications honour the UI-selected
        /// change-key mode (0x00/0xE0/0xF0) while general flags are derived from the existing checkboxes.
        /// </summary>
        public IAsyncRelayCommand ChangeAppKeySettingsCommand => new AsyncRelayCommand(OnNewChangeAppKeySettingsCommand);
        private async Task OnNewChangeAppKeySettingsCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var appId = AppNumberCurrentAsInt;
                    var authSlot = appId == 0 ? SecureKeySlots.DesfirePiccCurrent : SecureKeySlots.DesfireAppCurrent;
                    var authKeyType = appId == 0 ? SelectedDesfireMasterKeyEncryptionTypeCurrent : SelectedDesfireAppKeyEncryptionTypeCurrent;
                    var authKeyNumber = 0;

                    var keys = await AcquireKeysAsync(Need(authSlot, authKeyType, SecureKeyUsage.Authenticate, appId, authKeyNumber));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    var authKey = keys.Failed ? null : keys.Hex(authSlot);

                    try
                    {
                        var keySettings = BuildSelectedKeySettings(appId);

                        if (KeyIsUsable(keys, authSlot, authKeyType))
                        {
                            var result = await device.AuthToMifareDesfireApplication(
                                authKey,
                                authKeyType,
                                authKeyNumber,
                                appId);

                            if (IsValidAppNumberCurrent != false && IsValidDesfireAppKeyVersionTarget != false && result == ERROR.NoError)
                            {
                                StatusText += string.Format("{0}: Successfully Authenticated to AppID {1}\n", DateTime.Now, appId);
                                await TryUpdateKeyVersionAsync(device, authKeyNumber);

                                var updateResult = await device.ChangeMifareDesfireApplicationKeySettings(
                                    authKey,
                                    authKeyNumber,
                                    authKeyType,
                                    appId,
                                    keySettings);

                                if (await SetOperationResultAsync(
                                        updateResult,
                                        "{0}: Successfully Updated Key Settings of AppID {1}\n",
                                        new object[] { DateTime.Now, appId },
                                        "{0}: Unable to Update Key Settings of AppID {1}: {2}\n",
                                        new object[] { DateTime.Now, appId, updateResult.ToString() }))
                                {
                                    return;
                                }

                                return;
                            }
                            else
                            {
                                await SetOperationResultAsync(
                                    result,
                                    "{0}: Successfully Updated Key Settings of AppID {1}\n",
                                    new object[] { DateTime.Now, appId },
                                    "{0}: Unable to Update Key Settings of AppID {1}: {2}\n",
                                    new object[] { DateTime.Now, appId, result.ToString() });
                                return;
                            }
                        }
                    }
                    catch (ArgumentException ex)
                    {
                        StatusText += string.Format("{0}: {1}\n", DateTime.Now, ex.Message);
                        CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
                        await UpdateReaderStatusCommand.ExecuteAsync(false);
                        return;
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        ///
        /// </summary>
        public IAsyncRelayCommand DeleteSignleCardApplicationCommand => new AsyncRelayCommand(OnNewDeleteSignleCardApplicationCommand);
        private async Task OnNewDeleteSignleCardApplicationCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    string authSlot;
                    DESFireKeyType authKeyType;
                    var authApplicationId = 0;

                    // Decided once: the key that is asked for and the method the reader is told must belong together.
                    var authMethod = SelectedDesfireDeleteAuthMethod;

                    if (authMethod == DesfireDeleteAuthMethod.ApplicationMasterKey0)
                    {
                        authSlot = SecureKeySlots.DesfireAppCurrent;
                        authKeyType = SelectedDesfireAppKeyEncryptionTypeCurrent;
                        authApplicationId = AppNumberNewAsInt;
                    }
                    else
                    {
                        authSlot = SecureKeySlots.DesfirePiccCurrent;
                        authKeyType = SelectedDesfireMasterKeyEncryptionTypeCurrent;
                    }

                    var keys = await AcquireKeysAsync(Need(authSlot, authKeyType, SecureKeyUsage.Authenticate, authApplicationId, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, authSlot, authKeyType)
                        && IsValidAppNumberNew != false)
                    {
                        var result = await device.DeleteMifareDesfireApplication(
                            keys.Hex(authSlot),
                            authKeyType,
                            (uint)AppNumberNewAsInt,
                            authMethod);

                        await SetOperationResultAsync(
                            result,
                            "{0}: Successfully deleted AppID {1}\n",
                            new object[] { DateTime.Now, AppNumberNewAsInt },
                            "{0}: Unable to delete AppID {1}: {2}\n",
                            new object[] { DateTime.Now, AppNumberNewAsInt, result.ToString() });
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
        }

        /// <summary>
        /// 
        /// </summary>
        public IAsyncRelayCommand DeleteFileCommand => new AsyncRelayCommand(OnNewDeleteFileCommand);
        private async Task OnNewDeleteFileCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // Deleting a file authenticates with key 0 of the application, in both readers. A key from a provider is
                    // asked for for that key, and so it is also the key number of the authentication before the delete.
                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, 0));
                    var authKeyNumber = keys.IsBound(SecureKeySlots.DesfireAppCurrent) ? 0 : selectedDesfireAppKeyNumberCurrentAsInt;

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        var result = await device.AuthToMifareDesfireApplication(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                authKeyNumber, AppNumberCurrentAsInt);

                        if (IsValidAppNumberCurrent != false && result == ERROR.NoError)
                        {

                            StatusText += string.Format("{0}: Successfully Authenticated to App {1}\n", DateTime.Now, AppNumberCurrentAsInt);

                            result = await device.DeleteMifareDesfireFile(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                AppNumberCurrentAsInt, FileNumberCurrentAsInt);

                            if (await SetOperationResultAsync(
                                    result,
                                    "{0}: Successfully Deleted File {1}\n",
                                    new object[] { DateTime.Now, FileNumberCurrentAsInt },
                                    "{0}: Unable to Remove FileID {1}: {2}\n",
                                    new object[] { DateTime.Now, FileNumberCurrentAsInt, result.ToString() }))
                            {
                                return;
                            }
                            return;
                        }
                        else if (keys.IsBound(SecureKeySlots.DesfireAppCurrent))
                        {
                            // A key from a provider was asked for for this application. It did not authenticate here, and it
                            // is not tried on another one.
                            StatusText += string.Format("{0}: Unable to Authenticate to App {1}\n", DateTime.Now, AppNumberCurrentAsInt);
                            CurrentTaskErrorLevel = result == ERROR.NoError ? ERROR.ProtocolConstraint : result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }
                        else
                        {
                            StatusText += string.Format("{0}: Unable to Authenticate to App {1}; Try to Continue Anyway...\n", DateTime.Now, AppNumberCurrentAsInt);

                            result = await device.DeleteMifareDesfireFile(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                AppNumberNewAsInt, FileNumberCurrentAsInt);

                            if (await SetOperationResultAsync(
                                    result,
                                    "{0}: Successfully Deleted File {1}\n",
                                    new object[] { DateTime.Now, FileNumberCurrentAsInt },
                                    "{0}: Unable to Remove AppID {1}: {2}\n",
                                    new object[] { DateTime.Now, AppNumberNewAsInt, result.ToString() }))
                            {
                                return;
                            }
                            return;
                        }
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// public ICommand FormatDesfireCardCommand { get { return new RelayCommand<ReaderDevice>((_device) => OnNewFormatDesfireCardCommand(_device)); }}
        /// </summary>
        public IAsyncRelayCommand FormatDesfireCardCommand => new AsyncRelayCommand(OnNewFormatDesfireCardCommand);
        private async Task OnNewFormatDesfireCardCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // Formatting authenticates and formats with the master key, so that is the key to validate.
                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, 0, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent))
                    {
                        var result = await device.AuthToMifareDesfireApplication(
                                keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                0);

                        if (IsValidAppNumberCurrent != false && result == ERROR.NoError)
                        {
                            StatusText += string.Format("{0}: Successfully Authenticated to PICC Master App 0\n", DateTime.Now);

                            result = await device.GetMiFareDESFireChipAppIDs(
                                keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                SelectedDesfireMasterKeyEncryptionTypeCurrent);

                            if (result == ERROR.NoError)
                            {
                                if (device?.DesfireChip?.AppIDs != null)
                                {
                                    foreach (var appID in device.DesfireChip.AppIDs)
                                    {
                                        StatusText += string.Format("{0}: FoundAppID {1}\n", DateTime.Now, appID);
                                    }
                                }

                                result = await device.FormatDesfireCard(keys.Hex(SecureKeySlots.DesfirePiccCurrent), SelectedDesfireMasterKeyEncryptionTypeCurrent);

                                if (await SetOperationResultAsync(
                                        result,
                                        "{0}: Successfully Formatted Card\n",
                                        new object[] { DateTime.Now },
                                        "{0}: Unable to Format Card: {1}\n",
                                        new object[] { DateTime.Now, result.ToString() }))
                                {
                                    return;
                                }
                                return;
                            }

                            else
                            {
                                StatusText += string.Format("{0}: Unable to get Directory Listing, Try to Continue anyway...\n", DateTime.Now);

                                result = await device.FormatDesfireCard(keys.Hex(SecureKeySlots.DesfirePiccCurrent), SelectedDesfireMasterKeyEncryptionTypeCurrent);

                                if (await SetOperationResultAsync(
                                        result,
                                        "{0}: Successfully Formatted Card\n",
                                        new object[] { DateTime.Now },
                                        "{0}: Unable to Format Card: {1}\n",
                                        new object[] { DateTime.Now, result.ToString() }))
                                {
                                    return;
                                }
                                return;
                            }
                        }
                        else
                        {
                            StatusText += string.Format("{0}: Unable to Format Card: {1}\n", DateTime.Now, result.ToString());
                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// Authenticates to the application and finishes the task with the outcome. The Check: App Config,
        /// Check: App Key Count and Check: File Settings tasks authenticate with the key number that is chosen and
        /// refuse an invalid application id before the reader is asked; the other tasks take the key number from the
        /// change-key policy of the application. Only one button of the dialog works at a time.
        /// </summary>
        public IAsyncRelayCommand AuthenticateToCardApplicationCommand => new AsyncRelayCommand(() => RunFromUiAsync(OnNewAuthenticateToCardApplicationCommand));
        // The number of the key this command authenticates with, for the provider. The command works it out again where it
        // uses it; this copy must not throw, because the command does not throw for a key it never uses.
        private int KeyNumberToTellAProvider(bool isCheckTask)
        {
            if (isCheckTask)
            {
                return selectedDesfireAppKeyNumberCurrentAsInt;
            }

            try
            {
                return GetAuthKeyNumberForChangeAppKey(AppNumberCurrentAsInt, GetChangeKeyModeForApplication(AppNumberCurrentAsInt), selectedDesfireAppKeyNumberCurrentAsInt);
            }
            catch (ArgumentException)
            {
                return selectedDesfireAppKeyNumberCurrentAsInt;
            }
        }

        private async Task OnNewAuthenticateToCardApplicationCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            var isCheckTask = SelectedTaskType == TaskType_MifareDesfireTask.ReadAppSettings
                || SelectedTaskType == TaskType_MifareDesfireTask.CheckAppKeyCount
                || SelectedTaskType == TaskType_MifareDesfireTask.CheckFileSettings;
            if (isCheckTask && await RejectInvalidApplicationIdAsync())
            {
                // An id that cannot be read is application 0, and the PICC would authenticate: not a pass for this one.
                return;
            }

            if (SelectedTaskType == TaskType_MifareDesfireTask.AppExistCheck)
            {
                await UpdateReaderStatusCommand.ExecuteAsync(true);
                await DoesAppExistCommand(new MifareDesfireChipModel());
                await UpdateReaderStatusCommand.ExecuteAsync(false);
                return;
            }

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // The check tasks share this method and cannot use a key of the SAM: only the task that authenticates can.
                    var keys = await AcquireKeysAsync(
                        isCheckTask ? SamKeyPolicy.Refuse : SamPolicyOf(device),
                        Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, KeyNumberToTellAProvider(isCheckTask)));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (!keys.Failed && keys.IsSam(SecureKeySlots.DesfireAppCurrent))
                    {
                        await AuthenticateApplicationWithSamAsync(device, keys);
                        await FinalizeTaskAsync();
                        return;
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        // The check tasks authenticate with the key that is chosen, as their own check does; the others
                        // take it from the change-key policy of the application.
                        var authKeyNo = isCheckTask
                            ? selectedDesfireAppKeyNumberCurrentAsInt
                            : GetAuthKeyNumberForChangeAppKey(AppNumberCurrentAsInt, GetChangeKeyModeForApplication(AppNumberCurrentAsInt), selectedDesfireAppKeyNumberCurrentAsInt);
                        var result = await device.AuthToMifareDesfireApplication(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                authKeyNo,
                                AppNumberCurrentAsInt);

                        if (IsValidAppNumberCurrent != false && result == ERROR.NoError)
                        {
                            await TryUpdateKeyVersionAsync(device, selectedDesfireAppKeyNumberCurrentAsInt);
                            StatusText += string.Format("{0}: Successfully Authenticated to App {1}\n", DateTime.Now, AppNumberCurrentAsInt);
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            CurrentTaskErrorLevel = result;
                        }
                        else
                        {
                            StatusText += string.Format("{0}: Unable to Authenticate: {1}\n", DateTime.Now, result.ToString());
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            CurrentTaskErrorLevel = result;
                        }

                    }
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// Changes the PICC master key using the provided target key and version.
        /// </summary>
        public IAsyncRelayCommand ChangeMasterCardKeyCommand => new AsyncRelayCommand(OnNewChangeMasterCardKeyCommand);
        private async Task OnNewChangeMasterCardKeyCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // The key that authenticates is also the key being replaced and the key that authorizes the change; the new
                    // key is the second one. Both are obtained before the card is touched.
                    var keys = await AcquireKeysAsync(
                        SamPolicyOf(device),
                        Need(SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, 0, 0),
                        Need(SecureKeySlots.DesfirePiccNew, SelectedDesfireMasterKeyEncryptionTypeTarget, SecureKeyUsage.ChangeKeyNew, 0, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    // Keys of the SAM: the SAM and the card do all of it, and nothing here knows a key.
                    if (!keys.Failed && keys.IsSam(SecureKeySlots.DesfirePiccCurrent))
                    {
                        await ChangePiccMasterKeyWithSamAsync(device, keys);
                        return;
                    }

                    var formattedMasterKey = string.Empty;

                    if (KeyIsUsable(keys, SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent)
                        && CustomConverter.TryFormatMifareDesfireKey(keys.Hex(SecureKeySlots.DesfirePiccCurrent), SelectedDesfireMasterKeyEncryptionTypeCurrent, out formattedMasterKey) == KEY_ERROR.NO_ERROR)
                    {
                        var currentKeySettings = BuildSelectedKeySettings(0);

                        var result = await device.AuthToMifareDesfireApplication(
                            formattedMasterKey,
                            SelectedDesfireMasterKeyEncryptionTypeCurrent,
                            0);

                        if (result == ERROR.NoError)
                        {
                            await TryUpdateKeyVersionAsync(device, 0);
                            StatusText += string.Format("{0}: Successfully Authenticated to App 0\n", DateTime.Now);

                            if ((keys.IsBound(SecureKeySlots.DesfirePiccCurrent) || IsValidDesfireMasterKeyCurrent != false) &&
                                (keys.IsBound(SecureKeySlots.DesfirePiccNew) || IsValidDesfireMasterKeyTarget != false) &&
                                IsValidKeyVersionTarget != false)
                            {
                                result = await device.ChangeMifareDesfireKeyAsync(
                                    0,
                                    0,
                                    SelectedDesfireMasterKeyEncryptionTypeTarget,
                                    keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                    keys.Hex(SecureKeySlots.DesfirePiccNew),
                                    (byte)keyVersionTargetAsInt,
                                    keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                                    SelectedDesfireMasterKeyEncryptionTypeCurrent,
                                    currentKeySettings);

                                if (result == ERROR.NoError)
                                {
                                    result = await VerifyChangedApplicationKeyAsync(
                                        device,
                                        0,
                                        0,
                                        keys.Hex(SecureKeySlots.DesfirePiccNew),
                                        SelectedDesfireMasterKeyEncryptionTypeTarget);
                                }

                                if (result == ERROR.NoError)
                                {
                                    StatusText += string.Format("{0}: Keychange Successfull\n", DateTime.Now);
                                    CurrentTaskErrorLevel = result;
                                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                                    return;
                                }
                                else
                                {
                                    StatusText += string.Format("{0}: Unable to Change Key: {1}\n", DateTime.Now, result.ToString());
                                    CurrentTaskErrorLevel = result;
                                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                                    return;
                                }
                            }
                            else
                            {
                                StatusText += string.Format("{0}: Key Error: Wrong Format\n", DateTime.Now);
                                CurrentTaskErrorLevel = ERROR.AuthFailure;
                                await UpdateReaderStatusCommand.ExecuteAsync(false);
                                return;
                            }
                        }
                        else
                        {
                            StatusText += string.Format("{0}: {1}: {2}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxUnableToAuthenticate"), result.ToString());
                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                    return;
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        ///
        /// </summary>
        public IAsyncRelayCommand AuthenticateToCardMasterApplicationCommand => new AsyncRelayCommand(OnNewAuthenticateToCardMasterApplicationCommand);
        private async Task OnNewAuthenticateToCardMasterApplicationCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(SamPolicyOf(device), Need(SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, 0, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (!keys.Failed && keys.IsSam(SecureKeySlots.DesfirePiccCurrent))
                    {
                        await AuthenticatePiccWithSamAsync(device, keys);
                        return;
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfirePiccCurrent, SelectedDesfireMasterKeyEncryptionTypeCurrent))
                    {
                        var result = await device.AuthToMifareDesfireApplication(
                            keys.Hex(SecureKeySlots.DesfirePiccCurrent),
                            SelectedDesfireMasterKeyEncryptionTypeCurrent,
                            0);

                        if (result == ERROR.NoError)
                        {
                            await TryUpdateKeyVersionAsync(device, 0);
                            StatusText += string.Format("{0}: Successfully Authenticated to App 0\n", DateTime.Now);
                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }
                        else
                        {
                            StatusText += string.Format("{0}: {1}: {2}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxUnableToAuthenticate"), result.ToString());
                            CurrentTaskErrorLevel = result;
                            await UpdateReaderStatusCommand.ExecuteAsync(false);
                            return;
                        }

                    }
                }
            }

            await FinalizeTaskAsync();
            return;

        }

        #endregion Commands

        #region Methods

        /// <summary>
        /// Query the active reader for the current key version and update the bound property.
        /// </summary>
        /// <param name="device">The reader device to query.</param>
        /// <param name="keyNumber">The key slot number whose version should be read.</param>
        private async Task TryUpdateKeyVersionAsync(ReaderDevice device, int keyNumber)
        {
            try
            {
                var keyVersion = await device.MifareDesfire_GetKeyVersionAsync((byte)keyNumber);
                KeyVersionCurrent = keyVersion.ToString("X2", CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                StatusText += string.Format("{0}: Unable to read key version: {1}\n", DateTime.Now, e.Message);
            }
        }

        private async Task OnNewChangeFileSettingsCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            accessRights.changeAccess = SelectedDesfireFileAccessRightChange;
            accessRights.readAccess = SelectedDesfireFileAccessRightRead;
            accessRights.writeAccess = SelectedDesfireFileAccessRightWrite;
            accessRights.readAndWriteAccess = SelectedDesfireFileAccessRightReadWrite;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);
                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, AppNumberCurrentAsInt, selectedDesfireAppKeyNumberCurrentAsInt));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        var result = await device.ChangeMifareDesfireFileSettings(
                            keys.Hex(SecureKeySlots.DesfireAppCurrent),
                            SelectedDesfireAppKeyEncryptionTypeCurrent,
                            selectedDesfireAppKeyNumberCurrentAsInt,
                            accessRights,
                            SelectedDesfireFileCryptoMode,
                            AppNumberCurrentAsInt,
                            FileNumberCurrentAsInt);

                        if (await SetOperationResultAsync(
                                result,
                                "{0}: Successfully Changed File Settings for FileNo: {1} in AppID: {2}\n",
                                new object[] { DateTime.Now, FileNumberCurrentAsInt, AppNumberCurrentAsInt },
                                "{0}: Unable to Change File Settings for FileNo: {1} in AppID: {2}: {3}\n",
                                new object[] { DateTime.Now, FileNumberCurrentAsInt, AppNumberCurrentAsInt, result.ToString() }))
                            return;
                    }
                }
                else
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    await UpdateReaderStatusCommand.ExecuteAsync(false);
                }
            }
        }

        /// <summary>
        /// Relay command that exposes <see cref="ReadAppSettingsCommand"/> for button binding.
        /// </summary>
        public IAsyncRelayCommand ReadAppSettingsRelayCommand => new AsyncRelayCommand(() => RunFromUiAsync(ReadAppSettingsCommand));

        /// <summary>
        /// Relay command that exposes <see cref="CheckAppKeyCountCommand"/> for button binding.
        /// </summary>
        public IAsyncRelayCommand CheckAppKeyCountRelayCommand => new AsyncRelayCommand(() => RunFromUiAsync(CheckAppKeyCountCommand));

        /// <summary>
        /// Relay command that exposes <see cref="CheckFileSettingsCommand"/> for button binding.
        /// </summary>
        public IAsyncRelayCommand CheckFileSettingsRelayCommand => new AsyncRelayCommand(() => RunFromUiAsync(CheckFileSettingsCommand));

        /// <summary>
        /// Authenticates to an application, reads the settings of one file, and compares the settings that are selected
        /// (<see cref="IsFileTypeCompared"/> and the other <c>Is...Compared</c> properties): all of them have to match, or
        /// at least one of them, as <see cref="FileSettingsCompareMode"/> says. The task is strictly read-only and makes
        /// one attempt: it never retries, and it only asks for the settings when the authentication it did first
        /// succeeded, because the reader providers swallow an authentication failure inside the settings call and would
        /// otherwise return unauthenticated settings. A configuration that cannot be checked, and a check with nothing
        /// selected, are refused before the reader is touched.
        /// </summary>
        /// <returns>
        /// A task that completes when the check has finished. The result is left in <see cref="CurrentTaskErrorLevel"/>:
        /// <see cref="ERROR.NoError"/> when the selected settings match as the mode demands, <see cref="ERROR.IsNotTrue"/>
        /// when they do not, <see cref="ERROR.ProtocolConstraint"/> for a configuration that is invalid or not supported
        /// or has nothing selected, <see cref="ERROR.TransportError"/> when there is no reader or what was read cannot be
        /// compared for the verdict, or the error of the failed authentication or read. The settings side by side are
        /// left in <see cref="LastFileSettingsComparison"/>.
        /// </returns>
        public async Task CheckFileSettingsCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;
            LastFileSettingsComparison = null;

            // What is compared is taken with the rest of the dialog state, before anything is awaited.
            var selection = BuildFileSettingsSelection();

            var configurationProblem = GetFileSettingsCheckConfigurationProblem(selection);
            if (configurationProblem != null)
            {
                CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
                StatusText = LocalizedStatusLine(configurationProblem, DateTime.Now);
                await FinalizeTaskAsync();
                return;
            }

            // What the check depends on is taken now, before the reader is asked: the dialog stays editable while the
            // card answers, and a value changed meanwhile must neither change what is compared nor send the read to
            // another key, application or file than the one that was authenticated to.
            var keyType = SelectedDesfireAppKeyEncryptionTypeCurrent;
            var keyNumber = selectedDesfireAppKeyNumberCurrentAsInt;
            var expectation = BuildFileSettingsExpectation(selection);

            // The embedded key is read here, in the same synchronous stretch as the rest; a key from a provider is awaited.
            var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, keyType, SecureKeyUsage.Authenticate, expectation.ApplicationId, keyNumber));

            if (keys.Failed)
            {
                ReportKeyUnavailable(keys);
                await FinalizeTaskAsync();
                return;
            }

            var key = keys.Hex(SecureKeySlots.DesfireAppCurrent);

            using (var device = ReaderDevice.Instance)
            {
                if (device == null)
                {
                    CurrentTaskErrorLevel = ERROR.TransportError;
                    StatusText = LocalizedStatusLine("textBoxStatusFileSettingsNoReader", DateTime.Now);
                    await FinalizeTaskAsync();
                    return;
                }

                await UpdateReaderStatusCommand.ExecuteAsync(true);

                StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                var result = await device.AuthToMifareDesfireApplication(
                    key,
                    keyType,
                    keyNumber,
                    expectation.ApplicationId);

                if (result == ERROR.NoError)
                {
                    // A provider keeps the settings of its last read. Forget them, so that a read that fails without
                    // saying so cannot be reported as the settings of this file.
                    device.DesfireFileSettings = null;

                    result = await device.GetMifareDesfireFileSettings(
                        key,
                        keyType,
                        keyNumber,
                        expectation.ApplicationId,
                        expectation.FileNumber);
                }

                DesfireFileSettingsCheckResult check;
                if (result == ERROR.NoError && device.DesfireFileSettings != null)
                {
                    check = DesfireFileSettingsChecker.Compare(expectation, device.DesfireFileSettings);
                }
                else
                {
                    // A read that succeeded without settings is as unusable as one that failed.
                    var failure = result == ERROR.NoError ? ERROR.TransportError : result;
                    check = new DesfireFileSettingsCheckResult(failure, null);
                }

                LastFileSettingsComparison = check.Comparison;
                CurrentTaskErrorLevel = check.ErrorLevel;

                if (check.Comparison != null)
                {
                    StatusText += DescribeFileSettingsComparison(check.Comparison, expectation);
                }
                else
                {
                    StatusText += LocalizedStatusLine(
                        "textBoxStatusFileSettingsUnreadable",
                        DateTime.Now,
                        expectation.ApplicationId,
                        expectation.FileNumber,
                        CurrentTaskErrorLevel);
                }
            }

            await FinalizeTaskAsync();
        }

        /// <summary>The highest key number an application can have (an application holds up to 14 keys).</summary>
        private const int MaxDesfireApplicationKeyNumber = 13;

        /// <summary>
        /// Tells what keeps the file-settings check from running with the current configuration. Only the settings that
        /// are compared are looked at: one that is not compared may be left in any state. A flag of a field is tri-state:
        /// a task that was just created in the dialog holds valid defaults (file number 0, size 16) whose flags are still
        /// <see langword="null"/>, "not yet validated", so only an explicit <see langword="false"/> marks a field as invalid.
        /// </summary>
        /// <param name="selection">Which settings are compared.</param>
        /// <returns>The resource key of the status text that names the problem, or <see langword="null"/> when there is none.</returns>
        private string GetFileSettingsCheckConfigurationProblem(DesfireFileSettingsSelection selection)
        {
            if (selection.Kinds == DesfireFileSettingKinds.None)
            {
                return "textBoxStatusFileSettingsNothingSelected";
            }

            if (selection.Includes(DesfireFileSettingKinds.FileType) && !DesfireFileSettingsChecker.IsSupportedFileType(SelectedDesfireFileType))
            {
                return "textBoxStatusFileSettingsUnsupportedFileType";
            }

            // The list of key numbers of the dialog is shared by all tasks and offers more than an application has.
            // (The text of textBoxStatusFileSettingsInvalidKeyNumber names the same limit.)
            if (selectedDesfireAppKeyNumberCurrentAsInt < 0 || selectedDesfireAppKeyNumberCurrentAsInt > MaxDesfireApplicationKeyNumber)
            {
                return "textBoxStatusFileSettingsInvalidKeyNumber";
            }

            // The list of communication modes is shared too; "unknown" is what a provider answers for a mode it cannot read.
            if (selection.Includes(DesfireFileSettingKinds.CommunicationMode) && SelectedDesfireFileCryptoMode == EncryptionMode.CM_UNKNOWN)
            {
                return "textBoxStatusFileSettingsUnknownCommunicationMode";
            }

            return HasValidFileSettingsInput(selection) ? null : "textBoxStatusFileSettingsInvalidInput";
        }

        /// <summary>Determines whether the application, file, key and, when it is compared, the size are valid.</summary>
        /// <param name="selection">Which settings are compared.</param>
        /// <returns><see langword="true"/> when the check can run.</returns>
        private bool HasValidFileSettingsInput(DesfireFileSettingsSelection selection)
        {
            var sizeIsValid = !selection.Includes(DesfireFileSettingKinds.FileSize)
                              || (IsValidFileSizeCurrent != false && FileSizeCurrentAsInt > 0);

            return IsValidAppNumberCurrent != false &&
                   AppNumberCurrentAsInt > 0 &&
                   IsValidFileNumberCurrent != false &&
                   sizeIsValid &&
                   (IsKeyBound(SecureKeySlots.DesfireAppCurrent)
                    || CustomConverter.FormatMifareDesfireKeyStringWithSpacesEachByte(
                        DesfireAppKeyCurrent,
                        SelectedDesfireAppKeyEncryptionTypeCurrent) == KEY_ERROR.NO_ERROR);
        }

        /// <summary>
        /// Collects the settings the task expects the file to have.
        /// </summary>
        /// <param name="selection">Which of them are compared, and how.</param>
        /// <returns>The expected settings.</returns>
        private DesfireFileSettingsExpectation BuildFileSettingsExpectation(DesfireFileSettingsSelection selection)
        {
            return new DesfireFileSettingsExpectation(
                AppNumberCurrentAsInt,
                FileNumberCurrentAsInt,
                SelectedDesfireFileType,
                FileSizeCurrentAsInt,
                SelectedDesfireFileCryptoMode,
                SelectedDesfireFileAccessRightRead,
                SelectedDesfireFileAccessRightWrite,
                SelectedDesfireFileAccessRightReadWrite,
                SelectedDesfireFileAccessRightChange,
                selection);
        }

        private static readonly (DesfireFileSettingKinds Kind, string ResourceKey)[] FileSettingNames =
        {
            (DesfireFileSettingKinds.FileType, "textBoxStatusFileSettingNameFileType"),
            (DesfireFileSettingKinds.FileSize, "textBoxStatusFileSettingNameSize"),
            (DesfireFileSettingKinds.CommunicationMode, "textBoxStatusFileSettingNameCommunicationMode"),
            (DesfireFileSettingKinds.Read, "textBoxStatusFileSettingNameRead"),
            (DesfireFileSettingKinds.Write, "textBoxStatusFileSettingNameWrite"),
            (DesfireFileSettingKinds.ReadWrite, "textBoxStatusFileSettingNameReadWrite"),
            (DesfireFileSettingKinds.Change, "textBoxStatusFileSettingNameChange"),
        };

        /// <summary>
        /// Describes the outcome of the file-settings comparison for the status text: the result with the mode, and for a
        /// result that does not match, which compared settings differed.
        /// </summary>
        /// <param name="comparison">The settings side by side.</param>
        /// <param name="expectation">What was expected.</param>
        /// <returns>One or two lines of the status text.</returns>
        private static string DescribeFileSettingsComparison(DesfireFileSettingsComparison comparison, DesfireFileSettingsExpectation expectation)
        {
            var mode = ResourceLoader.GetResource(comparison.CompareModeAny ? "textBoxStatusCompareModeAny" : "textBoxStatusCompareModeAll");
            var text = LocalizedStatusLine(
                "textBoxStatusFileSettingsCompared",
                DateTime.Now,
                expectation.ApplicationId,
                expectation.FileNumber,
                DescribeCompareResult(comparison.Matches),
                mode);

            if (comparison.Matches)
            {
                return text;
            }

            // A setting is named when it was compared, was read and did not match.
            var differing = FileSettingNames
                .Where(name => (comparison.SelectedSettings & ~comparison.MatchedSettings & ~comparison.UnreadSettings & (int)name.Kind) != 0)
                .Select(name => ResourceLoader.GetResource(name.ResourceKey))
                .ToList();

            return differing.Count == 0
                ? text
                : text + LocalizedStatusLine("textBoxStatusFileSettingsDiffering", DateTime.Now, string.Join(", ", differing));
        }

        /// <summary>
        /// Reads the actual max-key count from the card application and compares it to the expected value.
        /// </summary>
        /// <returns>
        /// A task that completes when the check has finished. The result is left in <see cref="CurrentTaskErrorLevel"/>:
        /// <see cref="ERROR.NoError"/> for a match, <see cref="ERROR.IsNotTrue"/> for a mismatch,
        /// <see cref="ERROR.ProtocolConstraint"/> when the application id is not valid, or the error of the failed read.
        /// </returns>
        public async Task CheckAppKeyCountCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            if (await RejectInvalidApplicationIdAsync())
            {
                return;
            }

            // What the verdict depends on is taken now, before the reader is asked: the dialog stays editable while the
            // card answers, and a value changed meanwhile must not change what this press compares or reports.
            var applicationId = AppNumberCurrentAsInt;
            var expected = selectedDesfireAppMaxNumberOfKeysAsInt;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, applicationId, selectedDesfireAppKeyNumberCurrentAsInt));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        var result = await device.GetMifareDesfireAppSettings(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                selectedDesfireAppKeyNumberCurrentAsInt,
                                applicationId);

                        if (result.Code == ERROR.NoError)
                        {
                            var actual = (int)device.MaxNumberOfAppKeys;
                            bool passes = DesfireValueComparison.MatchesNumber(actual, expected, NumericRelation.Equal);

                            StatusText += LocalizedStatusLine(
                                "textBoxStatusAppKeyCountCompared",
                                DateTime.Now,
                                applicationId,
                                actual,
                                expected,
                                DescribeCompareResult(passes));

                            CurrentTaskErrorLevel = passes ? ERROR.NoError : ERROR.IsNotTrue;
                        }
                        else
                        {
                            StatusText += LocalizedStatusLine("textBoxStatusAppSettingsUnreadable", DateTime.Now, applicationId, result.Message ?? result.Code.ToString());
                            CurrentTaskErrorLevel = result.Code;
                        }
                    }
                }
            }

            await FinalizeTaskAsync();
        }

        /// <summary>
        /// Reads the key settings of an application and compares them with the settings ticked in the task, in the
        /// chosen mode. Nothing is read when the task is not configured to compare anything.
        /// </summary>
        /// <returns>
        /// A task that completes when the check has finished. The result is left in <see cref="CurrentTaskErrorLevel"/>:
        /// <see cref="ERROR.NoError"/> for a match, <see cref="ERROR.IsNotTrue"/> for a mismatch,
        /// <see cref="ERROR.ProtocolConstraint"/> when the application id is not valid, or when "all" or "any" is chosen
        /// and no setting is ticked, or the error of the failed read.
        /// </returns>
        public async Task ReadAppSettingsCommand()
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            if (await RejectInvalidApplicationIdAsync())
            {
                return;
            }

            // What the verdict depends on is taken now, before the reader is asked: the dialog stays editable while the
            // card answers, and a radio button or a check box changed meanwhile must not change what this press compares
            // or reports.
            var mode = AppSettingsCompareMode;
            var applicationId = AppNumberCurrentAsInt;
            var expected = BuildExpectedAppKeySettings(mode, applicationId);
            if (mode != DesfireAppSettingsCompareMode.Exact && !DesfireValueComparison.HasSelectedFlags(expected))
            {
                // "All" and "any" of nothing would match every card, or none; say so instead of guessing.
                CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
                StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusNoKeySettingFlagSelected"));
                await FinalizeTaskAsync();
                return;
            }

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    await UpdateReaderStatusCommand.ExecuteAsync(true);

                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, applicationId, selectedDesfireAppKeyNumberCurrentAsInt));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        var result = await device.GetMifareDesfireAppSettings(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent,
                                selectedDesfireAppKeyNumberCurrentAsInt,
                                applicationId);

                        if (result.Code == ERROR.NoError)
                        {
                            var actual = (byte)device.DesfireAppKeySetting;
                            bool passes = DesfireValueComparison.MatchesKeySettings(actual, expected, mode);

                            StatusText += LocalizedStatusLine(
                                "textBoxStatusAppSettingsCompared",
                                DateTime.Now,
                                applicationId,
                                actual,
                                expected,
                                DescribeCompareMode(mode),
                                DescribeCompareResult(passes));

                            CurrentTaskErrorLevel = passes ? ERROR.NoError : ERROR.IsNotTrue;
                        }
                        else
                        {
                            StatusText += LocalizedStatusLine("textBoxStatusAppSettingsUnreadable", DateTime.Now, applicationId, result.Message ?? result.Code.ToString());
                            CurrentTaskErrorLevel = result.Code;
                        }

                    }
                }
            }

            await FinalizeTaskAsync();
            return;
        }

        /// <summary>
        /// Builds the key-settings byte the task expects, with the helpers the other key-settings tasks use: the four
        /// ticked flags and, for the exact comparison only, the chosen change-key policy (the PICC, application 0, has
        /// none, so it is "master key" there). The other comparisons look at the flags alone, so a policy that was chosen
        /// earlier and is no longer shown must not appear in the byte that is reported.
        /// </summary>
        /// <param name="mode">The comparison the byte is for.</param>
        /// <param name="applicationId">The application that is compared; application 0 has no policy.</param>
        /// <returns>The expected byte.</returns>
        private byte BuildExpectedAppKeySettings(DesfireAppSettingsCompareMode mode, int applicationId)
        {
            var expected = (byte)BuildSelectedKeySettings(applicationId);

            return mode == DesfireAppSettingsCompareMode.Exact
                ? expected
                : (byte)(expected & DesfireValueComparison.KeySettingFlagsMask);
        }

        /// <summary>
        /// Stops a check whose application id is marked invalid. Reading it as application 0, which an id that cannot be
        /// parsed becomes, would compare the wrong application and could report a match.
        /// </summary>
        /// <returns><see langword="true"/> when the id is invalid and the task has been finished with an error.</returns>
        private async Task<bool> RejectInvalidApplicationIdAsync()
        {
            if (IsValidAppNumberCurrent != false)
            {
                return false;
            }

            CurrentTaskErrorLevel = ERROR.ProtocolConstraint;
            StatusText = LocalizedStatusLine("textBoxStatusInvalidApplicationId", DateTime.Now);
            await FinalizeTaskAsync();

            return true;
        }

        private static string DescribeCompareMode(DesfireAppSettingsCompareMode mode)
        {
            switch (mode)
            {
                case DesfireAppSettingsCompareMode.AnySelected:
                    return ResourceLoader.GetResource("textBoxStatusCompareModeAny");
                case DesfireAppSettingsCompareMode.Exact:
                    return ResourceLoader.GetResource("textBoxStatusCompareModeExact");
                default:
                    return ResourceLoader.GetResource("textBoxStatusCompareModeAll");
            }
        }

        private static string DescribeCompareResult(bool passes) =>
            ResourceLoader.GetResource(passes ? "textBoxStatusComparePass" : "textBoxStatusCompareFail");

        /// <summary>
        /// Formats a line of the status text from a localized template.
        /// </summary>
        /// <param name="resourceKey">The resource that holds the template with its numbered placeholders.</param>
        /// <param name="arguments">The values for the placeholders; the first is the time stamp.</param>
        /// <returns>The line, ended by a line break.</returns>
        private static string LocalizedStatusLine(string resourceKey, params object[] arguments) =>
            string.Format(CultureInfo.CurrentCulture, ResourceLoader.GetResource(resourceKey), arguments) + "\n";

        /// <summary>
        ///
        /// </summary>
        public async Task<ERROR> DoesAppExistCommand(MifareDesfireChipModel desfireChip)
        {
            CurrentTaskErrorLevel = ERROR.Empty;

            using (var device = ReaderDevice.Instance)
            {
                if (device != null)
                {
                    StatusText = string.Format("{0}: {1}\n", DateTime.Now, ResourceLoader.GetResource("textBoxStatusTextBoxDllLoaded"));

                    // The directory is read at card level: the reader selects application 0 and authenticates with key 0
                    // there, with whatever key the slot holds. That is where the key is used, so that is what a provider
                    // is told.
                    var keys = await AcquireKeysAsync(Need(SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent, SecureKeyUsage.Authenticate, 0, 0));

                    if (keys.Failed)
                    {
                        ReportKeyUnavailable(keys);
                    }

                    if (KeyIsUsable(keys, SecureKeySlots.DesfireAppCurrent, SelectedDesfireAppKeyEncryptionTypeCurrent))
                    {
                        var result = await device.GetMiFareDESFireChipAppIDs(
                                keys.Hex(SecureKeySlots.DesfireAppCurrent),
                                SelectedDesfireAppKeyEncryptionTypeCurrent);

                        // A listing that failed (a reader that is gone) may have made no model.
                        if (device.DesfireChip != null)
                        {
                            desfireChip.FreeMemory = device.DesfireChip.FreeMemory;
                        }

                        //desfireChip.UID = device.GenericChip.Select(x => x.UID).UID;

                        // Check if specified App "AppNumberNewAsInt" exists
                        if (IsValidAppNumberCurrent != false && AppNumberNewAsInt > 0 && result == ERROR.NoError && Array.Exists<uint>(device.DesfireChip.AppIDs, x => x == (uint)AppNumberNewAsInt))
                        {
                            StatusText += string.Format("{0}: Success. App with ID:{1} exists\n", DateTime.Now, AppNumberNewAsInt);

                            CurrentTaskErrorLevel = ERROR.NoError;
                        }

                        // Check if ANY App exists
                        else if (IsValidAppNumberCurrent != false && AppNumberNewAsInt == 0 && result == ERROR.NoError && Array.Exists<uint>(device.DesfireChip.AppIDs, x => x > 0))
                        {
                            StatusText += string.Format("{0}: Success. Existing Apps Detected\n", DateTime.Now);

                            CurrentTaskErrorLevel = ERROR.NoError;
                        }

                        // Ooops: Iam not allowed to get the info or Key "DesfireAppKeyCurrent" with "SelectedDesfireAppKeyEncryptionTypeCurrent" is incorrect
                        else if (IsValidAppNumberCurrent != false && result == ERROR.AuthFailure)
                        {
                            StatusText += string.Format("{0}: Failed. Directory Listing is not allowed and PICC MK is Incorrect.\n", DateTime.Now);

                            CurrentTaskErrorLevel = ERROR.AuthFailure;
                        }

                        else if (IsValidAppNumberCurrent != false && result == ERROR.PermissionDenied)
                        {
                            StatusText += string.Format("{0}: Failed. DESFire directory listing was denied or the reader context was invalid.\n", DateTime.Now);
                            CurrentTaskErrorLevel = ERROR.PermissionDenied;
                        }

                        else if (IsValidAppNumberCurrent != false && result == ERROR.TransportError)
                        {
                            StatusText += string.Format("{0}: Failed. Reader transport was unavailable while listing DESFire applications.\n", DateTime.Now);
                            CurrentTaskErrorLevel = ERROR.TransportError;
                        }

                        // There are no Apps
                        else
                        {
                            StatusText += string.Format("{0}: No Apps Found: {1}\n", DateTime.Now, result.ToString());

                            CurrentTaskErrorLevel = ERROR.IsNotTrue;
                        }

                    }
                }
            }

            await FinalizeTaskAsync();
            return CurrentTaskErrorLevel;
        }

        #endregion

        #region IUserDialogViewModel Implementation

        /// <summary>
        /// 
        /// </summary>
        public IAsyncRelayCommand UpdateReaderStatusCommand => new AsyncRelayCommand<bool>(UpdateStatus);
        private Task UpdateStatus(bool isBusy)
        {
            if (OnUpdateStatus != null)
            {
                OnUpdateStatus(isBusy);
            }

            return Task.CompletedTask;
        }

        [XmlIgnore]
        public bool IsModal { get; private set; }

        public virtual void RequestClose()
        {
            if (OnCloseRequest != null)
            {
                OnCloseRequest(this);
            }
            else
            {
                Close();
            }
        }

        public event EventHandler DialogClosing;

        public ICommand OKCommand => new RelayCommand(Ok);
        private void Ok()
        {
            if (OnOk != null)
            {
                OnOk(this);
            }
            else
            {
                Close();
            }
        }

        public ICommand CancelCommand => new RelayCommand(Cancel);
        private void Cancel()
        {
            if (OnCancel != null)
            {
                OnCancel(this);
            }
            else
            {
                Close();
            }
        }

        [XmlIgnore]
        public Action<bool> OnUpdateStatus { get; set; }

        [XmlIgnore]
        public Action<MifareDesfireSetupViewModel> OnOk { get; set; }

        [XmlIgnore]
        public Action<MifareDesfireSetupViewModel> OnCancel { get; set; }

        [XmlIgnore]
        public Action<MifareDesfireSetupViewModel> OnCloseRequest { get; set; }

        public void Close()
        {
            DialogClosing?.Invoke(this, new EventArgs());
        }

        public void Show(IList<IDialogViewModel> collection)
        {
            collection.Add(this);
        }

        #endregion IUserDialogViewModel Implementation

        #region Localization

        public string LocalizationResourceSet { get; set; }

        [XmlIgnore]
        public string Caption
        {
            get => _Caption;
            set
            {
                _Caption = value;
                OnPropertyChanged(nameof(Caption));
            }
        }
        private string _Caption;

        #endregion Localization
    }
}
