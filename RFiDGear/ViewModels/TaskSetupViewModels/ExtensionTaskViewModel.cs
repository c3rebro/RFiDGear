#nullable enable
using CommunityToolkit.Mvvm.ComponentModel;

using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Models;
using RFiDGear.Services.ExtensionTasks;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Xml.Serialization;

namespace RFiDGear.ViewModel.TaskSetupViewModels
{
    /// <summary>
    /// The one task of a project that stands for every kind of task that an extension adds (<c>IExtensionTask</c> in the contract): it
    /// holds the id of the kind and the settings of the task as the text that the extension made (the <em>payload</em>), next to what
    /// every task has (its index, the condition under which it runs, its description and its result). The project file therefore
    /// has one more kind of element and no more, however many kinds of task extensions bring, and a project that holds a task of a kind
    /// that is not installed still loads: the id and the payload are kept as they are and written back unchanged, and the task does
    /// not run (it ends <c>ProtocolConstraint</c> with the detail <c>ExtensionMissing</c>). The view model knows no extension and never
    /// reads the payload.
    /// </summary>
    public sealed class ExtensionTaskViewModel : ObservableObject, IGenericTask
    {
        private string kindId = string.Empty;
        private string payload = string.Empty;
        private string? selectedTaskDescription;
        private string? selectedTaskIndex;
        private int selectedTaskIndexAsInt;
        private string? selectedExecuteConditionTaskIndex;
        private int selectedExecuteConditionTaskIndexAsInt;
        private ERROR selectedExecuteConditionErrorLevel;
        private bool? isValidSelectedTaskIndex;
        private bool? isValidSelectedExecuteConditionTaskIndex;
        private bool? isTaskCompletedSuccessfully;
        private ObservableCollection<object>? availableTasks;

        /// <summary>Gets or sets the id of the kind of task, as the extension exports it (<c>nfc.read-ndef</c>); empty for a task that has none yet.</summary>
        public string KindId
        {
            get => kindId;
            set
            {
                kindId = value ?? string.Empty;
                OnPropertyChanged(nameof(KindId));
                OnPropertyChanged(nameof(SelectedTaskType));
            }
        }

        /// <summary>
        /// Gets or sets the settings of the task: a text that only the extension reads and writes. The project keeps it as it is, also
        /// when the extension is not installed. A text that cannot be saved in a project (a control character that XML forbids, a lone
        /// surrogate, more than a million characters) is refused, because it would make every later save of the project fail; a
        /// <see langword="null"/> is the empty text. <b>Line breaks are kept as a line feed</b>: an XML file does not keep a carriage
        /// return in a text (a reader turns <c>CR LF</c> and <c>CR</c> into <c>LF</c>), so the text is changed when it is set, and
        /// the text that was saved is the text that is loaded. <b>A text of nothing but white space</b> (space, tab, line feed) is
        /// <b>the empty text</b>: the reader of a project file does not keep the white space of an element that has nothing else, so
        /// such a text would come back empty and change the revision of the project.
        /// </summary>
        /// <exception cref="ArgumentException">The text cannot be saved in a project.</exception>
        public string Payload
        {
            get => payload;
            set
            {
                var text = value ?? string.Empty;

                if (!ExtensionTaskPayload.IsStorable(text))
                {
                    throw new ArgumentException("The settings of a task cannot be saved in a project.", nameof(value));
                }

                text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                payload = text.All(c => c is ' ' or '\t' or '\n') ? string.Empty : text;
                OnPropertyChanged(nameof(Payload));
            }
        }

        /// <summary>Gets or sets what the user wrote to explain the task; shown in the list of tasks.</summary>
        public string? SelectedTaskDescription
        {
            get => selectedTaskDescription;
            set
            {
                selectedTaskDescription = value;
                OnPropertyChanged(nameof(SelectedTaskDescription));
            }
        }

        /// <summary>Gets the name of the kind of task for the list of tasks and for results: <c>ext:</c> and the kind id.</summary>
        [XmlIgnore]
        public string SelectedTaskType => "ext:" + KindId;

        /// <summary>Gets or sets the collection that the indexes of this task are checked against; set while the task is edited.</summary>
        [XmlIgnore]
        public ObservableCollection<object>? AvailableTasks
        {
            get => availableTasks;
            set
            {
                availableTasks = value;
                RevalidateSelectedTaskIndex();
                RevalidateSelectedExecuteConditionTaskIndex();
            }
        }

        /// <inheritdoc />
        public string? CurrentTaskIndex
        {
            get => selectedTaskIndex;
            set
            {
                selectedTaskIndex = value;
                selectedTaskIndexAsInt = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ? index : 0;
                RevalidateSelectedTaskIndex();
                OnPropertyChanged(nameof(CurrentTaskIndex));
            }
        }

        /// <inheritdoc />
        public string? SelectedExecuteConditionTaskIndex
        {
            get => selectedExecuteConditionTaskIndex;
            set
            {
                selectedExecuteConditionTaskIndex = value;
                selectedExecuteConditionTaskIndexAsInt = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ? index : 0;
                RevalidateSelectedExecuteConditionTaskIndex();
                OnPropertyChanged(nameof(SelectedExecuteConditionTaskIndex));
            }
        }

        /// <inheritdoc />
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

        /// <summary>Gets the index of the condition task as a number; 0 when it is not a number.</summary>
        [XmlIgnore]
        public int SelectedExecuteConditionTaskIndexAsInt => selectedExecuteConditionTaskIndexAsInt;

        /// <inheritdoc />
        [XmlIgnore]
        public int SelectedTaskIndexAsInt => selectedTaskIndexAsInt;

        /// <summary>Gets or sets whether the index of the task is a number that no other task uses.</summary>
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

        /// <summary>Gets or sets whether the condition of the task points at a task that is there.</summary>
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

        /// <inheritdoc />
        [XmlIgnore]
        public ERROR CurrentTaskErrorLevel { get; set; }

        /// <inheritdoc />
        [XmlIgnore]
        public TaskExecutionState ExecutionState { get; set; } = TaskExecutionState.NotStarted;

        /// <inheritdoc />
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

        /// <inheritdoc />
        [XmlIgnore]
        public ObservableCollection<TaskAttemptResult> AttemptResults { get; } = new ObservableCollection<TaskAttemptResult>();

        /// <summary>Gets or sets the variables of the run (start-up arguments, a client of the bridge, an extension); set by the loop for the time the task runs and not saved.</summary>
        [XmlIgnore]
        public IReadOnlyDictionary<string, string>? Args { get; set; }

        private void RevalidateSelectedTaskIndex() =>
            IsValidSelectedTaskIndex = TaskIndexValidation.TryValidateTaskIndex(CurrentTaskIndex, AvailableTasks, this, out _);

        private void RevalidateSelectedExecuteConditionTaskIndex() =>
            IsValidSelectedExecuteConditionTaskIndex = TaskIndexValidation.TryValidateExecuteConditionIndex(SelectedExecuteConditionTaskIndex, SelectedExecuteConditionErrorLevel, AvailableTasks, out _);
    }
}
