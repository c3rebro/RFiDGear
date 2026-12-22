#nullable enable
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace RFiDGear.ViewModel.TaskSetupViewModels
{
    /// <summary>
    /// The dialog in which a task of an extension is added or changed: the index, the description and the execute condition that every
    /// task has, and the settings of the task, edited by the editor that the extension brings (<see cref="IExtensionTaskEditorSource"/>)
    /// or, when it brings none or its kind is not installed, as text. It edits <em>a copy</em>: the task of the project is replaced by
    /// the copy only when the dialog is confirmed and everything checks out (<see cref="PrepareAsync"/>), so cancelling changes nothing.
    /// </summary>
    public sealed class ExtensionTaskDialogViewModel : ObservableObject, IUserDialogViewModel
    {
        private readonly ExtensionTaskRegistry _registry;
        private readonly IExtensionTaskEditor? _editor;
        private string _payloadText;
        private string _statusText = string.Empty;
        private string? _caption;

        /// <summary>Creates the dialog for a task that is new or is changed.</summary>
        /// <param name="registry">The kinds of task that extensions add.</param>
        /// <param name="edited">The task of the project that is changed, or <see langword="null"/> for a new task.</param>
        /// <param name="kindId">The kind of a new task; ignored when <paramref name="edited"/> is given.</param>
        /// <param name="defaultPayload">The settings of a new task; ignored when <paramref name="edited"/> is given.</param>
        /// <param name="tasks">The tasks of the project, to check the indexes against.</param>
        internal ExtensionTaskDialogViewModel(
            ExtensionTaskRegistry registry,
            ExtensionTaskViewModel? edited,
            string? kindId,
            string? defaultPayload,
            IEnumerable<object> tasks)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            Original = edited;

            var others = new ObservableCollection<object>(tasks.Where(task => !ReferenceEquals(task, edited)));

            Draft = edited == null
                ? new ExtensionTaskViewModel
                {
                    KindId = kindId ?? string.Empty,
                    Payload = defaultPayload ?? string.Empty,
                    CurrentTaskIndex = NextFreeIndex(others),
                    SelectedExecuteConditionErrorLevel = ERROR.Empty,
                    SelectedExecuteConditionTaskIndex = "0"
                }
                : new ExtensionTaskViewModel
                {
                    KindId = edited.KindId,
                    Payload = edited.Payload,
                    SelectedTaskDescription = edited.SelectedTaskDescription,
                    CurrentTaskIndex = edited.CurrentTaskIndex,
                    SelectedExecuteConditionErrorLevel = edited.SelectedExecuteConditionErrorLevel,
                    SelectedExecuteConditionTaskIndex = edited.SelectedExecuteConditionTaskIndex
                };

            Draft.AvailableTasks = others;

            _payloadText = Draft.Payload;
            _editor = _registry.CreateEditor(Draft.KindId, Draft.Payload);
            EditorView = _editor?.View;
        }

        /// <summary>Gets the task of the project that this dialog changes, or <see langword="null"/> for a new one.</summary>
        internal ExtensionTaskViewModel? Original { get; }

        /// <summary>Gets the copy of the task that the dialog edits (the index, the condition, the description and, once confirmed, the settings).</summary>
        public ExtensionTaskViewModel Draft { get; }

        /// <summary>Gets the name of the kind as the extension gives it, or its id when the kind is not installed.</summary>
        public string KindDisplayName => _registry.DisplayNameOf(Draft.KindId) ?? Draft.KindId;

        /// <summary>Gets a value indicating whether the extension of the kind is installed.</summary>
        public bool IsKindInstalled => _registry.IsAvailable(Draft.KindId);

        /// <summary>Gets a value indicating whether the kind is not installed (the settings are shown as they are and not checked).</summary>
        public bool IsKindMissing => !IsKindInstalled;

        /// <summary>Gets the control of the editor that the extension brings, or <see langword="null"/> when the settings are edited as text.</summary>
        public FrameworkElement? EditorView { get; }

        /// <summary>Gets a value indicating whether the extension's own editor is shown.</summary>
        public bool HasEditor => EditorView != null;

        /// <summary>Gets a value indicating whether the settings are edited as text (no editor of the extension).</summary>
        public bool HasNoEditor => EditorView == null;

        /// <summary>Gets or sets the settings as text, for a kind without an editor and for one that is not installed.</summary>
        public string PayloadText
        {
            get => _payloadText;
            set
            {
                _payloadText = value ?? string.Empty;
                OnPropertyChanged(nameof(PayloadText));
            }
        }

        /// <summary>Gets what the last confirmation found wrong, or an empty text.</summary>
        public string StatusText
        {
            get => _statusText;
            private set
            {
                _statusText = value;
                OnPropertyChanged(nameof(StatusText));
            }
        }

        /// <summary>Gets or sets the caption of the window.</summary>
        public string? Caption
        {
            get => _caption;
            set
            {
                _caption = value;
                OnPropertyChanged(nameof(Caption));
            }
        }

        /// <summary>Gets or sets a value that the localization converter of the window is bound to; any value will do.</summary>
        public string LocalizationResourceSet { get; set; } = string.Empty;

        /// <summary>Gets or sets what happens when the user confirms the dialog; the factory sets it, and it asks <see cref="PrepareAsync"/> first.</summary>
        public Func<ExtensionTaskDialogViewModel, Task>? OnOk { get; set; }

        /// <summary>Gets or sets what happens when the user cancels the dialog.</summary>
        public Action<ExtensionTaskDialogViewModel>? OnCancel { get; set; }

        /// <summary>Gets or sets what happens when the window is closed by the system.</summary>
        public Action<ExtensionTaskDialogViewModel>? OnCloseRequest { get; set; }

        /// <summary>Gets the command of the OK button.</summary>
        public IAsyncRelayCommand OKCommand => new AsyncRelayCommand(OkAsync);

        /// <summary>Gets the command of the Cancel button.</summary>
        public ICommand CancelCommand => new RelayCommand(Cancel);

        /// <inheritdoc />
        public bool IsModal { get; private set; }

        /// <inheritdoc />
        public event EventHandler? DialogClosing;

        /// <inheritdoc />
        public void RequestClose()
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

        /// <summary>
        /// Gets a value indicating whether the dialog was closed (confirmed, cancelled or closed by the system). A confirmation that was
        /// waiting for the check of the kind when that happened must not go on to change the project.
        /// </summary>
        internal bool IsClosed { get; private set; }

        /// <summary>Closes the dialog.</summary>
        public void Close()
        {
            IsClosed = true;
            DialogClosing?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Shows what is wrong in the dialog, which stays open.</summary>
        /// <param name="problem">The text for the user.</param>
        internal void ShowProblem(string problem) => StatusText = problem;

        /// <summary>
        /// Takes the settings from the editor (or the text) into the copy of the task and checks them: they have to be something a project
        /// can keep, and, for a kind that is installed, something that the kind accepts (<c>Validate</c>, which touches no card). What is
        /// wrong is written to <see cref="StatusText"/> and the dialog stays open. The indexes are not looked at here: the factory does
        /// that, with the same message as for every other task.
        /// </summary>
        /// <returns><see langword="true"/> when the copy can replace the task of the project.</returns>
        internal async Task<bool> PrepareAsync()
        {
            StatusText = string.Empty;

            string text;

            try
            {
                text = _editor != null ? _editor.GetPayload() ?? string.Empty : PayloadText;
            }
            catch (Exception e)
            {
                // Only the type: what an editor throws is not ours to show.
                Serilog.Log.ForContext<ExtensionTaskDialogViewModel>().Warning("The editor of the task kind {KindId} failed with {ExceptionType}.", Draft.KindId, e.GetType().FullName);
                StatusText = ResourceLoader.GetResource("textBoxStatusExtensionTaskEditorFailed");

                return false;
            }

            try
            {
                Draft.Payload = text;
            }
            catch (ArgumentException)
            {
                StatusText = ResourceLoader.GetResource("textBoxStatusExtensionTaskPayloadInvalid");

                return false;
            }

            if (!IsKindInstalled)
            {
                // The settings of a kind that this PC does not have are kept as they are; there is nobody to ask.
                return true;
            }

            var validation = await _registry.ValidateAsync(Draft.KindId, Draft.Payload).ConfigureAwait(true);

            if (!validation.IsValid)
            {
                StatusText = string.IsNullOrWhiteSpace(validation.Problem)
                    ? ResourceLoader.GetResource("textBoxStatusExtensionTaskSettingsInvalid")
                    : validation.Problem!;

                return false;
            }

            return true;
        }

        private async Task OkAsync()
        {
            if (OnOk != null)
            {
                await OnOk(this).ConfigureAwait(true);
            }
            else
            {
                Close();
            }
        }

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

        private static string NextFreeIndex(IEnumerable<object> tasks)
        {
            var highest = -1L;

            foreach (var task in tasks.OfType<IGenericTask>())
            {
                if (int.TryParse(task.CurrentTaskIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index > highest)
                {
                    highest = index;
                }
            }

            return highest + 1 > int.MaxValue ? "0" : (highest + 1).ToString(CultureInfo.InvariantCulture);
        }
    }
}
