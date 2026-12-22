using System;
using System.Windows.Threading;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.Services.SecureKeys;
using RFiDGear.Services.TaskExecution;
using RFiDGear.ViewModel.DialogFactories;

namespace RFiDGear.Services
{
    public interface ITaskServiceInitializer
    {
        TaskServiceInitialization Initialize(
            Action notifyChipTasksChanged,
            Action activateMainWindow,
            Action<bool> updateReaderBusy,
            EventHandler<TaskExecutionCompletedEventArgs> executionCompletedHandler,
            DispatcherTimer triggerReadChip,
            DispatcherTimer taskTimeout,
            ITaskListEditGate taskListEdit);
    }

    public class TaskServiceInitialization
    {
        public TaskServiceInitialization(TaskDialogFactory taskDialogFactory, ITaskExecutionService taskExecutionService)
            : this(taskDialogFactory, taskExecutionService, null)
        {
        }

        internal TaskServiceInitialization(TaskDialogFactory taskDialogFactory, ITaskExecutionService taskExecutionService, ExtensionTaskRegistry extensionTasks)
        {
            TaskDialogFactory = taskDialogFactory ?? throw new ArgumentNullException(nameof(taskDialogFactory));
            TaskExecutionService = taskExecutionService ?? throw new ArgumentNullException(nameof(taskExecutionService));
            ExtensionTasks = extensionTasks ?? ExtensionTaskRegistry.Empty;
        }

        public TaskDialogFactory TaskDialogFactory { get; }

        public ITaskExecutionService TaskExecutionService { get; }

        /// <summary>Gets the kinds of task that extensions add, found once at start-up.</summary>
        internal ExtensionTaskRegistry ExtensionTasks { get; }
    }

    public class TaskServiceInitializer : ITaskServiceInitializer
    {
        public TaskServiceInitialization Initialize(
            Action notifyChipTasksChanged,
            Action activateMainWindow,
            Action<bool> updateReaderBusy,
            EventHandler<TaskExecutionCompletedEventArgs> executionCompletedHandler,
            DispatcherTimer triggerReadChip,
            DispatcherTimer taskTimeout,
            ITaskListEditGate taskListEdit)
        {
            if (triggerReadChip == null)
            {
                throw new ArgumentNullException(nameof(triggerReadChip));
            }

            if (taskTimeout == null)
            {
                throw new ArgumentNullException(nameof(taskTimeout));
            }

            // The kinds of task that extensions add are found once, on this thread, before the dialogs that edit them.
            var extensionTasks = ExtensionTaskRegistry.FromApplicationExtensions();

            var taskDialogFactory = new TaskDialogFactory(
                notifyChipTasksChanged,
                activateMainWindow,
                updateReaderBusy,
                taskListEdit,
                extensionTasks);

            var triggerReadChipAdapter = new DispatcherTimerAdapter(triggerReadChip);
            var taskTimeoutAdapter = new DispatcherTimerAdapter(taskTimeout);
            // The providers are created once, here, on the user-interface thread. A command that no run started (a button of
            // a task dialog) asks them with the default context, and a person is there to be asked.
            var secureKeys = SecureKeyRegistry.FromApplicationExtensions();
            KeyResolutionScope.SetDefault(new KeyResolutionContext(secureKeys, null, string.Empty, null, interactive: true));

            var taskExecutionService = new TaskExecutionService(new ReaderDeviceProvider(), triggerReadChipAdapter, taskTimeoutAdapter, null, secureKeys, extensionTasks);

            if (executionCompletedHandler != null)
            {
                taskExecutionService.ExecutionCompleted += executionCompletedHandler;
            }

            return new TaskServiceInitialization(taskDialogFactory, taskExecutionService, extensionTasks);
        }
    }
}
