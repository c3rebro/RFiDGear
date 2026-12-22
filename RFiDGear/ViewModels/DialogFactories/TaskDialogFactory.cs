using System;
using System.Collections.ObjectModel;
using System.Linq;

using RFiDGear.Models;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.ViewModel.TaskSetupViewModels;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using RFiDGear.Infrastructure.Tasks.Interfaces;

namespace RFiDGear.ViewModel.DialogFactories
{
    public class TaskDialogFactory
    {
        private readonly Action notifyChipTasksChanged;
        private readonly Action activateMainWindow;
        private readonly Action<bool> updateReaderBusy;
        private readonly ITaskListEditGate taskListEditGate;
        private readonly ExtensionTaskRegistry extensionTasks;

        /// <summary>
        /// Creates the factory of the add/edit task dialogs.
        /// </summary>
        /// <param name="notifyChipTasksChanged">Called after a dialog changed the task list.</param>
        /// <param name="activateMainWindow">Called when a dialog closes.</param>
        /// <param name="updateReaderBusy">Called with the reader state while a dialog talks to the reader.</param>
        /// <param name="taskListEditGate">
        /// Admits the change of the task list that confirming a dialog makes, so it cannot happen under a running task loop.
        /// </param>
        public TaskDialogFactory(Action notifyChipTasksChanged, Action activateMainWindow, Action<bool> updateReaderBusy, ITaskListEditGate taskListEditGate)
        {
            this.notifyChipTasksChanged = notifyChipTasksChanged ?? throw new ArgumentNullException(nameof(notifyChipTasksChanged));
            this.activateMainWindow = activateMainWindow ?? throw new ArgumentNullException(nameof(activateMainWindow));
            this.updateReaderBusy = updateReaderBusy ?? (_ => { });
            this.taskListEditGate = taskListEditGate ?? throw new ArgumentNullException(nameof(taskListEditGate));
        }

        /// <summary>
        /// Creates the factory with the kinds of task that extensions add, for the dialog in which such a task is edited.
        /// </summary>
        /// <param name="notifyChipTasksChanged">Called after a dialog changed the task list.</param>
        /// <param name="activateMainWindow">Called when a dialog closes.</param>
        /// <param name="updateReaderBusy">Called with the reader state while a dialog talks to the reader.</param>
        /// <param name="taskListEditGate">Admits the change of the task list that confirming a dialog makes.</param>
        /// <param name="extensionTasks">The kinds of task that extensions add; <see langword="null"/> for none.</param>
        internal TaskDialogFactory(Action notifyChipTasksChanged, Action activateMainWindow, Action<bool> updateReaderBusy, ITaskListEditGate taskListEditGate, ExtensionTaskRegistry extensionTasks)
            : this(notifyChipTasksChanged, activateMainWindow, updateReaderBusy, taskListEditGate)
        {
            this.extensionTasks = extensionTasks;
        }

        /// <summary>
        /// Creates the dialog in which a task of an extension is added or changed. Confirming it checks the settings (the editor of the
        /// extension, or the text, and the check of the kind), then the indexes as for every other task, and then replaces the task that was
        /// changed by the copy that the dialog edited, or adds the new one, in the order of the indexes; a dialog that was cancelled changes
        /// nothing. A task of a kind that is not installed can be changed too: its settings are kept as text.
        /// </summary>
        /// <param name="edited">The task that is changed, or <see langword="null"/> for a new task.</param>
        /// <param name="kindId">The kind of a new task.</param>
        /// <param name="defaultPayload">The settings of a new task.</param>
        /// <param name="chipTasks">The task list the confirmed task goes to.</param>
        /// <param name="dialogs">The dialog collection that receives validation messages.</param>
        /// <returns>The dialog view model to show.</returns>
        internal ExtensionTaskDialogViewModel CreateExtensionTaskDialog(
            ExtensionTaskViewModel edited,
            string kindId,
            string defaultPayload,
            ChipTaskHandlerModel chipTasks,
            ObservableCollection<IDialogViewModel> dialogs)
        {
            return new ExtensionTaskDialogViewModel(extensionTasks ?? ExtensionTaskRegistry.Empty, edited, kindId, defaultPayload, chipTasks.TaskCollection)
            {
                Caption = ResourceLoader.GetResource("windowCaptionAddEditExtensionTask"),

                OnOk = async (sender) =>
                {
                    if (!await sender.PrepareAsync())
                    {
                        return;
                    }

                    // The check of the kind may have taken a while, and the dialog is not modal: if it was cancelled or closed meanwhile,
                    // the project is not changed.
                    if (sender.IsClosed)
                    {
                        return;
                    }

                    var copy = sender.Draft;

                    // The list changes only while no run, load or other edit is in progress. Otherwise the user is told, and the dialog
                    // stays open so the confirmation can be repeated.
                    var listChanged = taskListEditGate.TryEdit(() =>
                    {
                        if (sender.IsClosed)
                        {
                            return false;
                        }

                        var at = edited == null ? -1 : chipTasks.TaskCollection.IndexOf(edited);

                        if (edited != null && at < 0)
                        {
                            // The task that this dialog changes is not in the project any more (it was removed, or another project was
                            // loaded, while the dialog was open): putting the copy in would bring back what was removed.
                            sender.ShowProblem(ResourceLoader.GetResource("textBoxStatusExtensionTaskOriginalGone"));

                            return false;
                        }

                        // The indexes are checked against the project without the task that is changed: its old number is free after
                        // the change, and a condition that names it would point at nothing.
                        var others = new ObservableCollection<object>(chipTasks.TaskCollection.Where(task => !ReferenceEquals(task, edited)));

                        if (!TryValidateTaskIndicesWithDialog(copy.CurrentTaskIndex, copy.SelectedExecuteConditionTaskIndex, copy.SelectedExecuteConditionErrorLevel, others, edited, dialogs))
                        {
                            return false;
                        }

                        if (at >= 0)
                        {
                            chipTasks.TaskCollection.RemoveAt(at);
                        }

                        chipTasks.TaskCollection.Add(copy);

                        chipTasks.TaskCollection = new ObservableCollection<object>(chipTasks.TaskCollection.OrderBy(x => (x as IGenericTask).SelectedTaskIndexAsInt));
                        copy.AvailableTasks = chipTasks.TaskCollection;

                        notifyChipTasksChanged();

                        return true;
                    });

                    if (!listChanged)
                    {
                        return;
                    }

                    sender.Close();

                    activateMainWindow();
                },

                OnCancel = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                },

                OnCloseRequest = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                }
            };
        }

        public IUserDialogViewModel CreateGenericChipTaskDialog(object selectedSetupViewModel, ChipTaskHandlerModel chipTasks, ObservableCollection<IDialogViewModel> dialogs)
        {
            var viewModel = new GenericChipTaskViewModel(selectedSetupViewModel, chipTasks.TaskCollection, dialogs)
            {
                Caption = ResourceLoader.GetResource("windowCaptionAddEditGenericChipTask"),

                OnOk = async (sender) =>
                {
                    if (sender.SelectedTaskType == TaskType_GenericChipTask.ChangeDefault)
                    {
                        await sender.SaveSettings.ExecuteAsync(null);
                    }

                    if (sender.SelectedTaskType == TaskType_GenericChipTask.ChipIsOfType ||
                        sender.SelectedTaskType == TaskType_GenericChipTask.CheckUID ||
                        sender.SelectedTaskType == TaskType_GenericChipTask.ChipIsMultiChip)
                    {
                        // The list changes only while no run, load or other edit is in progress. Otherwise the user
                        // is told, and the dialog stays open so the confirmation can be repeated.
                        var listChanged = taskListEditGate.TryEdit(() =>
                        {
                            if (!TryValidateTaskIndicesWithDialog(sender.CurrentTaskIndex, sender.SelectedExecuteConditionTaskIndex, sender.SelectedExecuteConditionErrorLevel, chipTasks.TaskCollection, selectedSetupViewModel, dialogs))
                            {
                                return false;
                            }

                            if (chipTasks.TaskCollection.OfType<GenericChipTaskViewModel>().Any(x => x.SelectedTaskIndexAsInt == sender.SelectedTaskIndexAsInt))
                            {
                                chipTasks.TaskCollection.RemoveAt(chipTasks.TaskCollection.IndexOf(selectedSetupViewModel));
                            }

                            chipTasks.TaskCollection.Add(sender);

                            chipTasks.TaskCollection = new ObservableCollection<object>(chipTasks.TaskCollection.OrderBy(x => (x as IGenericTask).SelectedTaskIndexAsInt));

                            notifyChipTasksChanged();

                            return true;
                        });

                        if (!listChanged)
                        {
                            return;
                        }
                    }
                    sender.Close();

                    activateMainWindow();
                },

                OnCancel = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                },

                OnAuth = (sender) =>
                {
                },

                OnCloseRequest = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                }
            };
            viewModel.AvailableTasks = chipTasks.TaskCollection;
            return viewModel;
        }

        public IUserDialogViewModel CreateClassicTaskDialog(object selectedSetupViewModel, ChipTaskHandlerModel chipTasks, ObservableCollection<IDialogViewModel> dialogs)
        {
            var viewModel = new MifareClassicSetupViewModel(selectedSetupViewModel, dialogs)
            {
                Caption = ResourceLoader.GetResource("windowCaptionAddEditMifareClassicTask"),
                IsClassicAuthInfoEnabled = true,

                OnOk = (sender) =>
                {
                    if (sender.SelectedTaskType == TaskType_MifareClassicTask.ChangeDefault)
                    {
                        sender.SaveSettings.ExecuteAsync(null);
                    }

                    if (sender.SelectedTaskType == TaskType_MifareClassicTask.WriteData ||
                        sender.SelectedTaskType == TaskType_MifareClassicTask.ReadData ||
                        sender.SelectedTaskType == TaskType_MifareClassicTask.EmptyCheck)
                    {
                        // The list changes only while no run, load or other edit is in progress. Otherwise the user
                        // is told, and the dialog stays open so the confirmation can be repeated.
                        var listChanged = taskListEditGate.TryEdit(() =>
                        {
                            if (!TryValidateTaskIndicesWithDialog(sender.CurrentTaskIndex, sender.SelectedExecuteConditionTaskIndex, sender.SelectedExecuteConditionErrorLevel, chipTasks.TaskCollection, selectedSetupViewModel, dialogs))
                            {
                                return false;
                            }

                            if (chipTasks.TaskCollection.OfType<MifareClassicSetupViewModel>().Where(x => (x as MifareClassicSetupViewModel).SelectedTaskIndexAsInt == sender.SelectedTaskIndexAsInt).Any())
                            {
                                chipTasks.TaskCollection.RemoveAt(chipTasks.TaskCollection.IndexOf(selectedSetupViewModel));
                            }

                            chipTasks.TaskCollection.Add(sender);

                            chipTasks.TaskCollection = new ObservableCollection<object>(chipTasks.TaskCollection.OrderBy(x => (x as IGenericTask).SelectedTaskIndexAsInt));

                            notifyChipTasksChanged();

                            return true;
                        });

                        if (!listChanged)
                        {
                            return;
                        }
                    }
                    sender.Close();

                    activateMainWindow();
                },

                OnUpdateStatus = (sender) =>
                {
                    updateReaderBusy(sender);
                },

                OnCancel = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                },

                OnAuth = (sender) =>
                {
                },

                OnCloseRequest = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                }
            };
            viewModel.AvailableTasks = chipTasks.TaskCollection;
            return viewModel;
        }

        /// <summary>
        /// Creates the dialog in which a DESFire task is added or edited. Confirming the dialog with OK adds the
        /// task to the task list and closes the dialog for every task type except <c>None</c>. A task type that is
        /// missing from the OK handler would make OK do nothing.
        /// </summary>
        /// <param name="selectedSetupViewModel">The task being edited, or <see langword="null"/> for a new task.</param>
        /// <param name="chipTasks">The task list the confirmed task is added to.</param>
        /// <param name="dialogs">The dialog collection that receives validation messages.</param>
        /// <returns>The dialog view model to show.</returns>
        public IUserDialogViewModel CreateDesfireTaskDialog(object selectedSetupViewModel, ChipTaskHandlerModel chipTasks, ObservableCollection<IDialogViewModel> dialogs)
        {
            var viewModel = new MifareDesfireSetupViewModel(selectedSetupViewModel, dialogs)
            {
                Caption = ResourceLoader.GetResource("windowCaptionAddEditMifareDesfireTask"),

                OnOk = (sender) =>
                {
                    if (sender.SelectedTaskType == TaskType_MifareDesfireTask.FormatDesfireCard ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeyChangeover ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.PICCMasterKeySettingsChangeover ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeySettingsChangeover ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.ReadAppSettings ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.CheckAppKeyCount ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.AppExistCheck ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.AuthenticateApplication ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.ApplicationKeyChangeover ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.DeleteApplication ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.CreateApplication ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.DeleteFile ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.CreateFile ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.CheckFileSettings ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.ReadData ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.WriteData ||
                        sender.SelectedTaskType == TaskType_MifareDesfireTask.ChangeFileSettings)
                    {
                        // The list changes only while no run, load or other edit is in progress. Otherwise the user
                        // is told, and the dialog stays open so the confirmation can be repeated.
                        var listChanged = taskListEditGate.TryEdit(() =>
                        {
                            if (!TryValidateTaskIndicesWithDialog(sender.CurrentTaskIndex, sender.SelectedExecuteConditionTaskIndex, sender.SelectedExecuteConditionErrorLevel, chipTasks.TaskCollection, selectedSetupViewModel, dialogs))
                            {
                                return false;
                            }

                            if (chipTasks.TaskCollection.OfType<MifareDesfireSetupViewModel>().Any(x => (x as MifareDesfireSetupViewModel).SelectedTaskIndexAsInt == sender.SelectedTaskIndexAsInt))
                            {
                                chipTasks.TaskCollection.RemoveAt(chipTasks.TaskCollection.IndexOf(selectedSetupViewModel));
                            }

                            chipTasks.TaskCollection.Add(sender);

                            chipTasks.TaskCollection = new ObservableCollection<object>(chipTasks.TaskCollection.OrderBy(x => (x as IGenericTask).SelectedTaskIndexAsInt));

                            notifyChipTasksChanged();

                            return true;
                        });

                        if (!listChanged)
                        {
                            return;
                        }

                        sender.Close();

                        activateMainWindow();
                    }
                },

                OnUpdateStatus = (sender) =>
                {
                    updateReaderBusy(sender);
                },

                OnCancel = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                },

                OnCloseRequest = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                }
            };
            viewModel.AvailableTasks = chipTasks.TaskCollection;
            return viewModel;
        }

        public IUserDialogViewModel CreateUltralightTaskDialog(object selectedSetupViewModel, ChipTaskHandlerModel chipTasks, ObservableCollection<IDialogViewModel> dialogs)
        {

            var viewModel = new MifareUltralightSetupViewModel(selectedSetupViewModel, dialogs)
            {
                Caption = ResourceLoader.GetResource("windowCaptionAddEditMifareUltralightTask"),

                OnOk = (sender) =>
                {
                    if (sender.SelectedTaskType == TaskType_MifareUltralightTask.ChangeDefault)
                    {
                        sender.Settings.SaveSettings();
                    }

                    if (sender.SelectedTaskType == TaskType_MifareUltralightTask.ReadData ||
                        sender.SelectedTaskType == TaskType_MifareUltralightTask.WriteData)
                    {
                        // The list changes only while no run, load or other edit is in progress. Otherwise the user
                        // is told, and the dialog stays open so the confirmation can be repeated.
                        var listChanged = taskListEditGate.TryEdit(() =>
                        {
                            if (!TryValidateTaskIndicesWithDialog(sender.CurrentTaskIndex, sender.SelectedExecuteConditionTaskIndex, sender.SelectedExecuteConditionErrorLevel, chipTasks.TaskCollection, selectedSetupViewModel, dialogs))
                            {
                                return false;
                            }

                            if ((chipTasks.TaskCollection.OfType<MifareUltralightSetupViewModel>().Where(x => (x as MifareUltralightSetupViewModel).SelectedTaskIndexAsInt == sender.SelectedTaskIndexAsInt).Any()))
                            {
                                chipTasks.TaskCollection.RemoveAt(chipTasks.TaskCollection.IndexOf(selectedSetupViewModel));
                            }

                            chipTasks.TaskCollection.Add(sender);

                            chipTasks.TaskCollection = new ObservableCollection<object>(chipTasks.TaskCollection.OrderBy(x => (x as IGenericTask).SelectedTaskIndexAsInt));

                            notifyChipTasksChanged();

                            return true;
                        });

                        if (!listChanged)
                        {
                            return;
                        }

                        sender.Close();

                        activateMainWindow();
                    }
                },

                OnCancel = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                },

                OnCloseRequest = (sender) =>
                {
                    sender.Close();

                    activateMainWindow();
                }
            };
            viewModel.AvailableTasks = chipTasks.TaskCollection;
            return viewModel;
        }

        /// <summary>
        /// Validates task indices and shows a dialog when the input is invalid.
        /// </summary>
        /// <param name="taskIndex">The task index assigned to the current task.</param>
        /// <param name="executeConditionTaskIndex">The task index referenced by the execute condition.</param>
        /// <param name="executeConditionErrorLevel">The execute condition error level.</param>
        /// <param name="taskCollection">The collection of existing tasks.</param>
        /// <param name="selectedSetupViewModel">The task being edited, if any.</param>
        /// <param name="dialogs">The dialog collection to update with validation messages.</param>
        /// <returns><see langword="true"/> when validation succeeds; otherwise <see langword="false"/>.</returns>
        private static bool TryValidateTaskIndicesWithDialog(string taskIndex, string executeConditionTaskIndex, ERROR executeConditionErrorLevel, ObservableCollection<object> taskCollection, object selectedSetupViewModel, ObservableCollection<IDialogViewModel> dialogs)
        {
            if (!TaskIndexValidation.TryValidateTaskIndex(taskIndex, taskCollection, selectedSetupViewModel, out var errorMessage) ||
                !TaskIndexValidation.TryValidateExecuteConditionIndex(executeConditionTaskIndex, executeConditionErrorLevel, taskCollection, out errorMessage))
            {
                dialogs?.Add(new CustomDialogViewModel
                {
                    Caption = ResourceLoader.GetResource("messageBoxDefaultCaption"),
                    Message = errorMessage,
                    OnOk = sender => sender.Close()
                });
                return false;
            }

            return true;
        }
    }
}
