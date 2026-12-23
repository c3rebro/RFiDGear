/*
 * Created by SharpDevelop.
 * Date: 10/10/2017
 * Time: 20:31
 *
 */

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Input;
using System.Data;
using System.Xml.Serialization;
using System.Collections.ObjectModel;
using System.Linq;
using Serilog;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.Models;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;

namespace RFiDGear.ViewModel
{
    /// <summary>
    /// Description of SetupDialogBoxViewModel.
    /// </summary>
    /// <summary>One entry of the list of readers for the SAM: the name that is saved, and what the person reads.</summary>
    public sealed class SamReaderItem
    {
        /// <summary>Creates the entry.</summary>
        /// <param name="name">The name of the reader; empty for none.</param>
        /// <param name="displayName">What the person reads.</param>
        public SamReaderItem(string name, string displayName)
        {
            Name = name;
            DisplayName = displayName;
        }

        /// <summary>Gets the name of the reader; empty for none.</summary>
        public string Name { get; }

        /// <summary>Gets what the person reads.</summary>
        public string DisplayName { get; }
    }

    public class SetupViewModel : ObservableObject, IUserDialogViewModel
    {
        private ReaderDevice device;
        private bool _ownsDevice;
        private readonly SettingsReaderWriter settingsReaderWriter;
        private ObservableCollection<IDialogViewModel> _dialogs;
        private readonly Func<LibLogicalAccessProvider> pcscProviderFactory;
        private readonly Func<ElatecNetProvider> elatecProviderFactory;

        public SetupViewModel()
            : this(null, new SettingsReaderWriter())
        {
        }

        public SetupViewModel(ReaderDevice _device, SettingsReaderWriter settings, ObservableCollection<IDialogViewModel> dialogs = null)
            : this(_device, settings, dialogs, null)
        {
        }

        /// <summary>Creates the dialog; the tests say how the PC/SC provider of the dialog is made.</summary>
        /// <param name="_device">The provider of the application, or <see langword="null"/>.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="dialogs">The dialogs.</param>
        /// <param name="pcscProviderFactory">Makes the provider that the dialog owns when it was given none; <see langword="null"/> for the real one.</param>
        /// <param name="elatecProviderFactory">Makes the Elatec provider that the dialog owns; <see langword="null"/> for the real one.</param>
        internal SetupViewModel(ReaderDevice _device, SettingsReaderWriter settings, ObservableCollection<IDialogViewModel> dialogs, Func<LibLogicalAccessProvider> pcscProviderFactory, Func<ElatecNetProvider> elatecProviderFactory = null)
        {
            settingsReaderWriter = settings ?? throw new ArgumentNullException(nameof(settings));
            this.pcscProviderFactory = pcscProviderFactory ?? (() => new LibLogicalAccessProvider());
            this.elatecProviderFactory = elatecProviderFactory ?? (() => new ElatecNetProvider());

            IsRdpSession = RdpSessionDetector.IsRemoteDesktopSession && !RdpSessionDetector.CanEstablishPcscContext();

            device = _device;
            SelectedReaderName = settingsReaderWriter.DefaultSpecification.DefaultReaderName;
            SelectedSamReaderName = settingsReaderWriter.DefaultSpecification.SamReaderName;
            // If running under RDP and PCSC was the configured provider, fall back to None silently
            var configuredProvider = settingsReaderWriter.DefaultSpecification.DefaultReaderProvider;
            SelectedReader = (IsRdpSession && configuredProvider == ReaderTypes.PCSC) ? ReaderTypes.None : configuredProvider;
            DefaultReader = string.IsNullOrWhiteSpace(settingsReaderWriter.DefaultSpecification.DefaultReaderName)
                ? Enum.GetName(typeof(ReaderTypes), SelectedReader)
                : settingsReaderWriter.DefaultSpecification.DefaultReaderName;
            ComPort = settingsReaderWriter.DefaultSpecification.LastUsedComPort;
            LoadOnStart = settingsReaderWriter.DefaultSpecification.AutoLoadProjectOnStart;
            CheckOnStart = settingsReaderWriter.DefaultSpecification.AutoCheckForUpdates;
            EnableExternalControl = settingsReaderWriter.DefaultSpecification.EnableExternalControl;
            SelectedBaudRate = settingsReaderWriter.DefaultSpecification.LastUsedBaudRate;

            // Load Classic keys into local editable collection
            _classicKeysCollection = new ObservableCollection<string>(
                settingsReaderWriter.DefaultSpecification.MifareClassicDefaultQuickCheckKeys
                    ?? new List<string>());
            _classicKeysRawText = string.Join(", ", _classicKeysCollection);

            RefreshAvailableReaders();
            _dialogs = dialogs;
        }

        #region Commands
        /// <summary>
        /// 
        /// </summary>
        public IAsyncRelayCommand SaveSettings => new AsyncRelayCommand(OnNewSaveSettingsCommand);
        private async Task OnNewSaveSettingsCommand()
        {
            if (IsValidClassicKeysText == false)
            {
                _dialogs?.Add(new CustomDialogViewModel
                {
                    Caption = ResourceLoader.GetResource("messageBoxInvalidClassicKeysCaption"),
                    Message = ResourceLoader.GetResource("messageBoxInvalidClassicKeysMessage"),
                    OnOk = sender => sender.Close()
                });
                return;
            }
            SyncSettingsBeforeSave();
            await settingsReaderWriter.SaveSettings();
        }

        private void SyncSettingsBeforeSave()
        {
            var classicKeys = new List<string>();
            foreach (var entry in (_classicKeysRawText ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = entry.Trim();
                if (CustomConverter.IsInHexFormat(trimmed) && trimmed.Length == 12)
                {
                    classicKeys.Add(trimmed);
                }
            }
            settingsReaderWriter.DefaultSpecification.MifareClassicDefaultQuickCheckKeys = classicKeys;
        }

        public ICommand ReaderSeletedCommand => new RelayCommand(ReaderSelected);
        private void ReaderSelected()
        {
            ConnectToReaderCommand.Execute(null);
        }

        public IAsyncRelayCommand ConnectToReaderCommand => new AsyncRelayCommand(ConnectToReader);
        /// <summary>
        /// Connects to the selected reader and shows what it found. The reader is marked busy while this runs, and always
        /// released again: a reader that cannot be opened (its COM port is held by another program or another RFiDGear
        /// window) ends in a message in <see cref="ReaderStatus"/> and in the log, not in a dialog that stays busy.
        /// </summary>
        /// <returns>A task that completes when the reader has been released.</returns>
        private async Task ConnectToReader()
        {
            await UpdateReaderStatusCommand.ExecuteAsync(true);

            try
            {
                var portRefused = false;

                switch (SelectedReader)
                {
                    case ReaderTypes.PCSC:
                        if (device != null)
                        {
                            if (!(device is LibLogicalAccessProvider))
                            {
                                DisposeDevice();
                                device = new LibLogicalAccessProvider(SelectedReader, SelectedReaderName, SelectedSamReaderName);
                                _ownsDevice = true;
                            }
                            else
                            {
                                var provider = (LibLogicalAccessProvider)device;

                                // The provider of the application keeps the SAM reader that was saved until OK is pressed: a choice
                                // that is cancelled must not leave it changed (and the card unprotected from the SAM reader). A
                                // provider of the dialog learns both readers at once, so that it chooses its unit knowing both.
                                if (_ownsDevice)
                                {
                                    provider.UpdateReaders(SelectedReaderName, SelectedSamReaderName);
                                }
                                else
                                {
                                    provider.UpdateSelectedReader(SelectedReaderName);
                                }
                            }
                        }
                        else
                        {
                            device = new LibLogicalAccessProvider(SelectedReader, SelectedReaderName, SelectedSamReaderName);
                            _ownsDevice = true;
                        }

                        await device.ReadChipPublic();
                        break;

                    case ReaderTypes.Elatec:
                        if (device != null)
                        {
                            if (!(device is ElatecNetProvider))
                            {
                                DisposeDevice();
                                device = elatecProviderFactory();
                                _ownsDevice = true;
                            }

                            if (device != null && !device.IsConnected)
                            {
                                await device.ConnectAsync();
                                portRefused = !device.IsConnected && device.LastConnectError != null;
                            }
                        }
                        else
                        {
                            device = elatecProviderFactory();
                            _ownsDevice = true;
                        }

                        // A reader that has just refused to open is not asked again for its chip: the second attempt would
                        // fail the same way and add an error to the log.
                        if (!portRefused)
                        {
                            await device.ReadChipPublic();
                        }

                        break;

                    case ReaderTypes.None:

                        break;
                }

                if (portRefused)
                {
                    // Decided first: the chip an earlier read left on the shared reader is not what is connected now.
                    ReaderStatus = NotAccessibleStatus(device.LastConnectError);
                }
                else if (device?.GenericChip?.UID != null)
                {
                    DefaultReader = string.IsNullOrWhiteSpace(SelectedReaderName)
                        ? Enum.GetName(typeof(ReaderTypes), SelectedReader)
                        : SelectedReaderName;

                    ReaderStatus = string.Format(ResourceLoader.GetResource("labelReaderSetupReaderConnectStatus")
                                                 + '\n'
                                                 + "UID: {0} "
                                                 + '\n'
                                                 + "Type: {1}",
                                                 device.GenericChip.UID, 
                                                 ResourceLoader.GetResource(string.Format("ENUM.CARD_TYPE.{0}", Enum.GetName(typeof(CARD_TYPE), device.GenericChip.CardType))));

                }
                else if (device != null && !device.IsConnected && device.LastConnectError != null)
                {
                    ReaderStatus = NotAccessibleStatus(device.LastConnectError);
                }
                else
                {
                    ReaderStatus = "no Reader / Card detected";
                }
            }
            catch (Exception e)
            {
                Log.ForContext<SetupViewModel>().Warning(e, "Connecting to the reader failed.");
                ReaderStatus = NotAccessibleStatus(e.GetType().Name);
            }
            finally
            {
                await UpdateReaderStatusCommand.ExecuteAsync(false);
            }
        }

        private static string NotAccessibleStatus(string reason)
        {
            return ResourceLoader.GetResource("labelReaderSetupReaderNotAccessible") + '\n' + reason;
        }

        /// <summary>
        /// 
        /// </summary>
        public IRelayCommand BeginUpdateCheckCommand => new RelayCommand<bool>(BeginUpdateCheck);
        private void BeginUpdateCheck(bool isBusy)
        {
            if (OnBeginUpdateCheck != null)
            {
                OnBeginUpdateCheck(isBusy);
            }
            else
            {
                return;
            }
        }

        /// <summary>
        /// 
        /// </summary>
        public IAsyncRelayCommand UpdateReaderStatusCommand => new AsyncRelayCommand<bool>(UpdateReaderStatus);
        private Task UpdateReaderStatus(bool isBusy)
        {
            if (OnUpdateReaderStatus != null)
            {
                OnUpdateReaderStatus(isBusy);
            }
            else
            {
                return Task.CompletedTask;
            }

            return Task.CompletedTask;
        }

        public ICommand ApplyAndExitCommand => new RelayCommand(Ok);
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

        #endregion Commands

        public ReaderTypes SelectedReader
        {
            get => selectedReader;
            set
            {
                // Block PC/SC selection when running under RDP — SCardSvr is not usable there.
                if (IsRdpSession && value == ReaderTypes.PCSC)
                {
                    value = ReaderTypes.None;
                }

                selectedReader = value;

                if (device == null)
                {
                    switch (selectedReader)
                    {
                        case ReaderTypes.Elatec:
                            device = elatecProviderFactory();
                            _ownsDevice = true;
                            break;
                        case ReaderTypes.PCSC:
                            device = pcscProviderFactory();
                            _ownsDevice = true;
                            break;

                        default:
                            device = null;
                            break;
                    }
                }

                RefreshAvailableReaders();
                OnPropertyChanged(nameof(SelectedReader));
                OnPropertyChanged(nameof(IsPcscReaderSelected));
            }
        }
        private ReaderTypes selectedReader;

        /// <summary>
        /// <see langword="true"/> when the app is running inside an RDP/Terminal Services session.
        /// PC/SC reader access is unavailable in this case.
        /// </summary>
        public bool IsRdpSession { get; }

        /// <summary>
        /// Warning message shown in the reader settings panel when <see cref="IsRdpSession"/> is <see langword="true"/>.
        /// </summary>
        public string RdpWarningText => IsRdpSession
            ? ResourceLoader.GetResource("labelRdpPcscWarning")
            : string.Empty;

        public ObservableCollection<string> AvailableReaders { get; } = new ObservableCollection<string>();

        public string SelectedReaderName
        {
            get => selectedReaderName;
            set
            {
                selectedReaderName = value;
                OnPropertyChanged(nameof(SelectedReaderName));
                OnPropertyChanged(nameof(SamReaderIsCardReader));
                OnPropertyChanged(nameof(SamReaderWarningText));
            }
        }
        private string selectedReaderName;

        /// <summary>
        /// Gets the readers that can be chosen for the SAM: "none" first, then every PC/SC reader, and the configured one when it is
        /// not there (a reader that is not plugged in is still what the setting says).
        /// </summary>
        public ObservableCollection<SamReaderItem> AvailableSamReaders { get; } = new ObservableCollection<SamReaderItem>();

        /// <summary>
        /// Gets or sets the name of the reader that holds the MIFARE SAM AV3; empty for none. A task whose key slot names a key of the SAM
        /// needs it, and the card is never read in it.
        /// </summary>
        public string SelectedSamReaderName
        {
            get => selectedSamReaderName;
            set
            {
                // The box says "nothing" while its items are replaced; that is no choice of the person and must not erase the saved one.
                if (refillingSamReaders)
                {
                    return;
                }

                selectedSamReaderName = value ?? string.Empty;
                OnPropertyChanged(nameof(SelectedSamReaderName));
                OnPropertyChanged(nameof(SamReaderIsCardReader));
                OnPropertyChanged(nameof(SamReaderWarningText));
            }
        }
        private string selectedSamReaderName = string.Empty;
        private bool refillingSamReaders;

        /// <summary>Gets whether the reader of the SAM is the reader of the card: one of them is wrong.</summary>
        public bool SamReaderIsCardReader => PcscReaderChoice.IsSamReader(SelectedReaderName, SelectedSamReaderName);

        /// <summary>Gets what to say when the reader of the SAM is the reader of the card; empty otherwise.</summary>
        public string SamReaderWarningText => SamReaderIsCardReader ? ResourceLoader.GetResource("labelSamReaderIsCardReader") : string.Empty;

        /// <summary>
        ///
        /// </summary>
        public string SelectedBaudRate
        {
            get => selectedBaudRate;
            set
            {
                selectedBaudRate = value;
                int.TryParse(value, out selectedBaudRateAsInt);
            }
        }
        private string selectedBaudRate;

        /// <summary>
        /// Selected Baud Rate as Integer Value
        /// </summary>
        public int SelectedBaudRateAsInt => selectedBaudRateAsInt;
        private int selectedBaudRateAsInt;

        /// <summary>
        /// ComPort for Readers that use VCP or Serial
        /// </summary>
        public string ComPort
        {
            get => comPort;
            set
            {
                comPort = value;
                if(!int.TryParse(comPort, out comPortAsInt))
                {
                    if(comPort == "USB")
                    {
                        comPortAsInt = 0;
                    }
                }
                
            }
        }
        private string comPort;
        private int comPortAsInt;

        /// <summary>
        /// BaudRate for Readers that use VCP or Serial
        /// </summary>
        public string[] BaudRates => new string[] { "1200", "2400", "4800", "9600", "115000" };

        public bool IsPcscReaderSelected => SelectedReader == ReaderTypes.PCSC;

        public string ReaderStatus
        {
            get => readerStatus;
            set
            {
                readerStatus = value;
                OnPropertyChanged(nameof(ReaderStatus));
            }
        }
        private string readerStatus;

        public string DefaultReader
        {
            get => defaultReader;
            set
            {
                defaultReader = value;
                OnPropertyChanged(nameof(DefaultReader));
            }
        }
        private string defaultReader;

        private void RefreshAvailableReaders()
        {
            RefreshAvailableCardReaders();
            RefreshAvailableSamReaders();
        }

        private void RefreshAvailableSamReaders()
        {
            refillingSamReaders = true;

            try
            {
                AvailableSamReaders.Clear();
                AvailableSamReaders.Add(new SamReaderItem(string.Empty, ResourceLoader.GetResource("textSamReaderNone")));

                if (SelectedReader == ReaderTypes.PCSC)
                {
                    foreach (var reader in AvailableReaders)
                    {
                        AvailableSamReaders.Add(new SamReaderItem(reader, reader));
                    }

                    if (!string.IsNullOrWhiteSpace(SelectedSamReaderName) && AvailableSamReaders.All(item => item.Name != SelectedSamReaderName))
                    {
                        AvailableSamReaders.Add(new SamReaderItem(SelectedSamReaderName, SelectedSamReaderName));
                    }
                }
            }
            finally
            {
                refillingSamReaders = false;
            }
        }

        private void RefreshAvailableCardReaders()
        {
            AvailableReaders.Clear();

            if (SelectedReader != ReaderTypes.PCSC)
            {
                SelectedReaderName = string.Empty;
                return;
            }

            foreach (var reader in LibLogicalAccessProvider.GetAvailableReaderNames(SelectedReader))
            {
                AvailableReaders.Add(reader);
            }

            if (AvailableReaders.Count == 0)
            {
                SelectedReaderName = string.Empty;
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedReaderName) || !AvailableReaders.Contains(SelectedReaderName))
            {
                SelectedReaderName = AvailableReaders.First();
            }
        }

        /// <summary>
        ///
        /// </summary>
        public bool LoadOnStart
        {
            get => loadOnStart;
            set => loadOnStart = value;
        }
        private bool loadOnStart;

        /// <summary>
        ///
        /// </summary>
        public bool CheckOnStart
        {
            get => checkOnStart;
            set
            {
                checkOnStart = value;
                BeginUpdateCheckCommand.Execute(value);
            }
        }
        private bool checkOnStart;

        /// <summary>
        /// Gets a value indicating whether this edition updates itself. The Store edition is updated by the Store, so the option
        /// to check for updates is not offered there.
        /// </summary>
        public bool IsSelfUpdateAllowed => Infrastructure.Editions.EditionPolicy.Current.AllowSelfUpdate;

        /// <summary>
        /// Gets or sets whether RFiDGear opens the pipe for the external control bridge. The main window writes it to the
        /// settings and asks for a restart when it changed.
        /// </summary>
        public bool EnableExternalControl
        {
            get => enableExternalControl;
            set => enableExternalControl = value;
        }
        private bool enableExternalControl;

        #region Default Keys

        public bool PromptForKeysBeforeQuickCheck
        {
            get => settingsReaderWriter.DefaultSpecification.PromptForKeysBeforeQuickCheck;
            set
            {
                settingsReaderWriter.DefaultSpecification.PromptForKeysBeforeQuickCheck = value;
                OnPropertyChanged(nameof(PromptForKeysBeforeQuickCheck));
            }
        }

        public string PiccMasterKeyValue
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey)?.Key ?? string.Empty;
            set
            {
                SetDesfireKeyValue(KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey, value);
                IsValidPiccMasterKeyValue = string.IsNullOrEmpty(value) ? (bool?)null
                    : CustomConverter.IsInHexFormat(value) && value.Length == 32;
            }
        }

        public bool? IsValidPiccMasterKeyValue
        {
            get => _isValidPiccMasterKeyValue;
            set { _isValidPiccMasterKeyValue = value; OnPropertyChanged(nameof(IsValidPiccMasterKeyValue)); }
        }
        private bool? _isValidPiccMasterKeyValue;

        public DESFireKeyType PiccMasterKeyEncType
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey)?.EncryptionType ?? DESFireKeyType.DF_KEY_DES;
            set => SetDesfireKeyEncType(KeyType_MifareDesFireKeyType.DefaultDesfireCardCardMasterKey, value);
        }

        public string AppMasterKeyValue
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey)?.Key ?? string.Empty;
            set
            {
                SetDesfireKeyValue(KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey, value);
                IsValidAppMasterKeyValue = string.IsNullOrEmpty(value) ? (bool?)null
                    : CustomConverter.IsInHexFormat(value) && value.Length == 32;
            }
        }

        public bool? IsValidAppMasterKeyValue
        {
            get => _isValidAppMasterKeyValue;
            set { _isValidAppMasterKeyValue = value; OnPropertyChanged(nameof(IsValidAppMasterKeyValue)); }
        }
        private bool? _isValidAppMasterKeyValue;

        public DESFireKeyType AppMasterKeyEncType
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey)?.EncryptionType ?? DESFireKeyType.DF_KEY_AES;
            set => SetDesfireKeyEncType(KeyType_MifareDesFireKeyType.DefaultDesfireCardApplicationMasterKey, value);
        }

        public string ReadKeyValue
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardReadKey)?.Key ?? string.Empty;
            set
            {
                SetDesfireKeyValue(KeyType_MifareDesFireKeyType.DefaultDesfireCardReadKey, value);
                IsValidReadKeyValue = string.IsNullOrEmpty(value) ? (bool?)null
                    : CustomConverter.IsInHexFormat(value) && value.Length == 32;
            }
        }

        public bool? IsValidReadKeyValue
        {
            get => _isValidReadKeyValue;
            set { _isValidReadKeyValue = value; OnPropertyChanged(nameof(IsValidReadKeyValue)); }
        }
        private bool? _isValidReadKeyValue;

        public DESFireKeyType ReadKeyEncType
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardReadKey)?.EncryptionType ?? DESFireKeyType.DF_KEY_AES;
            set => SetDesfireKeyEncType(KeyType_MifareDesFireKeyType.DefaultDesfireCardReadKey, value);
        }

        public string WriteKeyValue
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardWriteKey)?.Key ?? string.Empty;
            set
            {
                SetDesfireKeyValue(KeyType_MifareDesFireKeyType.DefaultDesfireCardWriteKey, value);
                IsValidWriteKeyValue = string.IsNullOrEmpty(value) ? (bool?)null
                    : CustomConverter.IsInHexFormat(value) && value.Length == 32;
            }
        }

        public bool? IsValidWriteKeyValue
        {
            get => _isValidWriteKeyValue;
            set { _isValidWriteKeyValue = value; OnPropertyChanged(nameof(IsValidWriteKeyValue)); }
        }
        private bool? _isValidWriteKeyValue;

        public DESFireKeyType WriteKeyEncType
        {
            get => GetDesfireKey(KeyType_MifareDesFireKeyType.DefaultDesfireCardWriteKey)?.EncryptionType ?? DESFireKeyType.DF_KEY_AES;
            set => SetDesfireKeyEncType(KeyType_MifareDesFireKeyType.DefaultDesfireCardWriteKey, value);
        }

        public IEnumerable<DESFireKeyType> AvailableEncryptionTypes { get; } =
            (DESFireKeyType[])Enum.GetValues(typeof(DESFireKeyType));

        public string ClassicKeysText
        {
            get => _classicKeysRawText;
            set
            {
                _classicKeysRawText = value ?? string.Empty;
                var allValid = true;
                var hasAny = false;
                if (value != null)
                {
                    foreach (var entry in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var trimmed = entry.Trim();
                        if (trimmed.Length == 0)
                        {
                            continue;
                        }
                        hasAny = true;
                        if (!CustomConverter.IsInHexFormat(trimmed) || trimmed.Length != 12)
                        {
                            allValid = false;
                        }
                    }
                }
                IsValidClassicKeysText = hasAny ? allValid : (bool?)null;
                OnPropertyChanged(nameof(ClassicKeysText));
            }
        }
        private string _classicKeysRawText;

        public bool? IsValidClassicKeysText
        {
            get => _isValidClassicKeysText;
            set { _isValidClassicKeysText = value; OnPropertyChanged(nameof(IsValidClassicKeysText)); }
        }
        private bool? _isValidClassicKeysText;
        private readonly ObservableCollection<string> _classicKeysCollection;

        private MifareDesfireDefaultKeys? GetDesfireKey(KeyType_MifareDesFireKeyType keyType)
        {
            var list = settingsReaderWriter.DefaultSpecification.MifareDesfireDefaultSecuritySettings;
            var idx = list?.FindIndex(k => k.KeyType == keyType) ?? -1;
            return idx >= 0 ? list[idx] : (MifareDesfireDefaultKeys?)null;
        }

        private void SetDesfireKeyValue(KeyType_MifareDesFireKeyType keyType, string value)
        {
            var list = settingsReaderWriter.DefaultSpecification.MifareDesfireDefaultSecuritySettings;
            var idx = list.FindIndex(k => k.KeyType == keyType);
            var existing = idx >= 0 ? list[idx] : new MifareDesfireDefaultKeys(keyType, DESFireKeyType.DF_KEY_AES, string.Empty);
            var updated = new MifareDesfireDefaultKeys(keyType, existing.EncryptionType, value);
            if (idx >= 0)
            {
                list[idx] = updated;
            }
            else
            {
                list.Add(updated);
            }
        }

        private void SetDesfireKeyEncType(KeyType_MifareDesFireKeyType keyType, DESFireKeyType encType)
        {
            var list = settingsReaderWriter.DefaultSpecification.MifareDesfireDefaultSecuritySettings;
            var idx = list.FindIndex(k => k.KeyType == keyType);
            var existing = idx >= 0 ? list[idx] : new MifareDesfireDefaultKeys(keyType, encType, string.Empty);
            var updated = new MifareDesfireDefaultKeys(keyType, encType, existing.Key);
            if (idx >= 0)
            {
                list[idx] = updated;
            }
            else
            {
                list.Add(updated);
            }
        }

        #endregion Default Keys

        #region IUserDialogViewModel Implementation

        [XmlIgnore]
        public Action<bool> OnBeginUpdateCheck { get; set; }

        [XmlIgnore]
        public Action<bool> OnUpdateReaderStatus { get; set; }

        [XmlIgnore]
        public Action<SetupViewModel> OnOk { get; set; }

        [XmlIgnore]
        public Action<SetupViewModel> OnCancel { get; set; }

        [XmlIgnore]
        public Action<SetupViewModel> OnConnect { get; set; }

        [XmlIgnore]
        public Action<SetupViewModel> OnCloseRequest { get; set; }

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

        public void Close()
        {
            if (_ownsDevice)
            {
                DisposeDevice();
                device = null;
                _ownsDevice = false;
            }
            DialogClosing?.Invoke(this, new EventArgs());
        }

        /// <summary>
        /// Gets rid of the provider of the dialog before it is replaced or when the dialog closes. One that the dialog made itself also lets
        /// go of its reader: <c>Dispose</c> of the Elatec provider does nothing, so the COM port that the dialog opened would stay open in
        /// an object nobody uses any more, and the provider that the application makes for it is refused the port ("port busy") for as long
        /// as the process lives. The provider of the application (not owned) is left open: it is the one in use.
        /// </summary>
        private void DisposeDevice()
        {
            if (_ownsDevice)
            {
                device?.ReleaseReader();
            }

            device?.Dispose();
        }

        public void Show(IList<IDialogViewModel> collection)
        {
            collection.Add(this);
        }

#endregion IUserDialogViewModel Implementation

#region Localization

        /// <summary>
        /// Act as a proxy between RessourceLoader and View directly.
        /// </summary>
        public string LocalizationResourceSet { get; set; }

        private string _Caption;

        public string Caption
        {
            get => _Caption;
            set
            {
                _Caption = value;
                OnPropertyChanged(nameof(Caption));
            }
        }

#endregion Localization
    }
}
