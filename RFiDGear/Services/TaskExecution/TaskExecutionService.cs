using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows.Threading;

using RFiDGear.Models;
using RFiDGear.ViewModel.TaskSetupViewModels;
using RFiDGear.ViewModel;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using Serilog;
using RFiDGear.Infrastructure.Tasks.Interfaces;
using RFiDGear.Services.AutoMode;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.Services.SecureKeys;
using VerificationDetails = RFiDGear.Contracts.VerificationDetails;

namespace RFiDGear.Services.TaskExecution
{
    /// <summary>
    /// Provides the application with a reader device instance.
    /// </summary>
    public interface IReaderDeviceProvider
    {
        ReaderDevice GetInstance();
    }

    /// <summary>
    /// Supplies the singleton <see cref="ReaderDevice"/> to execution flows.
    /// </summary>
    public class ReaderDeviceProvider : IReaderDeviceProvider
    {
        public ReaderDevice GetInstance() => ReaderDevice.Instance;
    }

    /// <summary>
    /// Adapter abstraction around <see cref="DispatcherTimer"/> used by the task executor.
    /// </summary>
    public interface IDispatcherTimerAdapter : IDisposable
    {
        bool IsEnabled { get; set; }
        object Tag { get; set; }
        void Start();
        void Stop();
    }

    /// <summary>
    /// Wraps a <see cref="DispatcherTimer"/> to simplify testing and lifetime control.
    /// </summary>
    public class DispatcherTimerAdapter : IDispatcherTimerAdapter
    {
        private readonly DispatcherTimer dispatcherTimer;

        public DispatcherTimerAdapter(DispatcherTimer dispatcherTimer)
        {
            this.dispatcherTimer = dispatcherTimer;
        }

        public bool IsEnabled
        {
            get => dispatcherTimer.IsEnabled;
            set => dispatcherTimer.IsEnabled = value;
        }

        public object Tag
        {
            get => dispatcherTimer.Tag;
            set => dispatcherTimer.Tag = value;
        }

        public void Start() => dispatcherTimer.Start();

        public void Stop() => dispatcherTimer.Stop();

        public void Dispose()
        {
            dispatcherTimer.Stop();
        }
    }

    /// <summary>
    /// Aggregates timeout settings for each stage of task execution.
    /// </summary>
    public class TaskExecutionTimeouts
    {
        public TimeSpan? DeviceDiscoveryTimeout { get; set; }
        public TimeSpan? ChipHydrationTimeout { get; set; }
        public TimeSpan? SelectionSyncTimeout { get; set; }
        public TimeSpan? TaskLoopTimeout { get; set; }

        public static TaskExecutionTimeouts Default => new TaskExecutionTimeouts
        {
            DeviceDiscoveryTimeout = null,
            ChipHydrationTimeout = null,
            SelectionSyncTimeout = null,
            TaskLoopTimeout = null
        };
    }

    /// <summary>
    /// Describes a single executable task and its identifier.
    /// </summary>
    public class TaskDescriptor
    {
        public TaskDescriptor(int index, IGenericTask task, Func<CancellationToken, Task> executor = null)
        {
            Index = index;
            Task = task;
            Id = task?.CurrentTaskIndex ?? index.ToString(CultureInfo.CurrentCulture);
            ExecuteAsync = executor;
        }

        public int Index { get; }
        public string Id { get; }
        public IGenericTask Task { get; }
        public Func<CancellationToken, Task> ExecuteAsync { get; }
    }

    /// <summary>
    /// Captures the result of locating a reader device.
    /// </summary>
    public class DeviceDiscoveryResult
    {
        public DeviceDiscoveryResult(ReaderDevice device)
        {
            Device = device;
        }

        public ReaderDevice Device { get; }
    }

    /// <summary>
    /// Holds the hydrated chip model produced during execution.
    /// </summary>
    public class ChipHydrationResult
    {
        public ChipHydrationResult(GenericChipModel chip)
            : this(chip, chip)
        {
        }

        /// <summary>Initializes a result whose chip the read did not necessarily find.</summary>
        /// <param name="chip">The chip the tasks work on: what the device holds after the read.</param>
        /// <param name="foundChip">The chip the read itself found, or an empty chip when it found no card or failed.</param>
        public ChipHydrationResult(GenericChipModel chip, GenericChipModel foundChip)
        {
            Chip = chip;
            FoundChip = foundChip;
        }

        public GenericChipModel Chip { get; }

        /// <summary>
        /// Gets the chip that the run's read itself found: <see cref="Chip"/> when the read found a card, an empty chip
        /// when it found none or failed. They differ because a failed read, and the read of a PC/SC reader without a
        /// card, leave the chip of the read before on the device, and that chip is not a card this run saw.
        /// </summary>
        public GenericChipModel FoundChip { get; }
    }

    /// <summary>
    /// Represents the outcome of synchronizing the hydrated chip with UI selection.
    /// </summary>
    public class SelectionSyncResult
    {
        public SelectionSyncResult(GenericChipModel hydratedChip, bool selectionChanged)
        {
            HydratedChip = hydratedChip;
            SelectionChanged = selectionChanged;
        }

        public GenericChipModel HydratedChip { get; }
        public bool SelectionChanged { get; }
    }

    /// <summary>
    /// Defines structured logging hooks for task execution stages.
    /// </summary>
    public interface ITaskExecutionLogger
    {
        void LogInformation(string stage, object details = null);
        void LogError(string stage, Exception exception, object details = null);
    }

    /// <summary>
    /// Serilog-backed logger used when no external task execution logger is provided.
    /// </summary>
    public class NullTaskExecutionLogger : ITaskExecutionLogger
    {
        private readonly ILogger logger = Log.ForContext<NullTaskExecutionLogger>();

        public void LogInformation(string stage, object details = null)
        {
            logger.Information("{SerializedTaskLog}", Serialize(stage, "Information", details));
        }

        public void LogError(string stage, Exception exception, object details = null)
        {
            logger.Error("{SerializedTaskLog}", Serialize(stage, "Error", details, exception));
        }

        private static string Serialize(string stage, string level, object details, Exception exception = null)
        {
            var payload = new
            {
                Stage = stage,
                Level = level,
                Exception = exception == null ? null : new
                {
                    Message = TaskExecutionLogSanitizer.Sanitize(exception.Message),
                    ExceptionType = exception.GetType().Name,
                    StackTrace = TaskExecutionLogSanitizer.Sanitize(exception.StackTrace)
                },
                Details = details,
                Timestamp = DateTimeOffset.UtcNow
            };

            return JsonSerializer.Serialize(payload);
        }
    }

    /// <summary>
    /// Encapsulates the inputs and callbacks required for a single task execution pass.
    /// </summary>
    public class TaskExecutionRequest
    {
        public ChipTaskHandlerModel TaskHandler { get; set; }
        public ObservableCollection<RFiDChipParentLayerViewModel> TreeViewParentNodes { get; set; }
        public Dictionary<string, string> VariablesFromArgs { get; set; }
        public ObservableCollection<IDialogViewModel> Dialogs { get; set; }
        public ReportReaderWriter ReportReaderWriter { get; set; }
        public string ReportOutputPath { get; set; }
        public string ReportTemplateFile { get; set; }
        public object SelectedSetupViewModel { get; set; }
        public bool RunSelectedOnly { get; set; }
        public Action<object> UpdateSelectedSetupViewModel { get; set; }
        public Action<bool> UpdateReaderBusy { get; set; }
        public Action NotifyTreeViewChanged { get; set; }
        public Action NotifyTasksChanged { get; set; }
        public TaskExecutionTimeouts Timeouts { get; set; } = TaskExecutionTimeouts.Default;
        public IReadOnlyList<TaskDescriptor> TaskDescriptors { get; set; }
        public IDictionary<ERROR, string> ErrorRouting { get; set; } = new Dictionary<ERROR, string>();
        public IDictionary<string, string> AlternateExecutionKeys { get; set; }
        public Action<IGenericTask, IDictionary<string, string>> ConfigureTaskStrategy { get; set; }

        /// <summary>
        /// Optional caller-owned sink that receives one observation per task decision, in the order the
        /// loop reached the tasks. It is append-only and meant for one run: use a fresh list each time.
        /// The terminal evaluation never reads it, so a pre-populated sink cannot change the result.
        /// Unlike <see cref="TaskExecutionResult"/>, it survives cancellation and faults, where
        /// <see cref="ITaskExecutionService.ExecuteOnceAsync"/> throws and returns no result.
        /// Internal because the observation type is.
        /// </summary>
        internal List<TaskExecutionObservation> Observations { get; set; }

        /// <summary>
        /// Optional correlation identifier to use for this run's structured log events.
        /// When non-empty, <see cref="TaskExecutionService"/> uses this value instead of generating a new GUID,
        /// so the extension host result and the service logs share one identity.
        /// </summary>
        public string RunId { get; set; }

        /// <summary>
        /// When <c>true</c>, a program task whose text is <c>%EXIT</c> ends the run instead of closing the application: the
        /// task counts as successful, the tasks after it are not started and are not held against the run (they are
        /// reported as not reached), and the application stays open. A run started for an extension sets it, because the
        /// page that started the run has to stay open to show the result. The main window leaves it off, and then the task
        /// closes the application, as it always did.
        /// </summary>
        public bool KeepApplicationOpen { get; set; }

        /// <summary>
        /// Optional. Called once per run, with the chip the run's <em>own</em> read found, after that read and before the
        /// first task starts. The run reads the card again after anything the caller read before it, and the card can be
        /// another one by then; automatic mode uses this to remember the card the tasks really work on, and the result of
        /// the run names it. The chip is what that read <em>found</em>: when the read found no card, or failed, it is an
        /// empty chip (no UID), never the chip of an earlier read that a PC/SC reader or a failed read leaves on the
        /// device. It is not called by a run that has no reader read of its own (one driven by task descriptors).
        /// </summary>
        public Action<GenericChipModel> ChipHydrated { get; set; }

        /// <summary>
        /// Optional. The UID of the card this run is meant for. The run's own read has to find exactly this card: it is compared
        /// right after that read and before anything else is sent to the card (the listing of the applications of a DESFire card
        /// may authenticate with a default key), and a read that finds another card, or none, ends the run with an
        /// <see cref="ApprovedCardChangedException"/> before any task starts. <see langword="null"/> (the default) checks nothing.
        /// </summary>
        public string ExpectedCardUid { get; set; }
    }

    /// <summary>
    /// Summarizes the state that should be preserved when execution completes.
    /// </summary>
    public class TaskExecutionResult
    {
        public ReportReaderWriter ReportReaderWriter { get; set; }
        public string ReportOutputPath { get; set; }
        public string ReportTemplateFile { get; set; }
        public object SelectedSetupViewModel { get; set; }
        public bool RunSelectedOnly { get; set; }

        /// <summary>
        /// Gets the correlation identifier shared by all structured log events of this execution pass.
        /// </summary>
        public string RunId { get; internal set; }

        /// <summary>
        /// Terminal classification of the run. <c>null</c> when execution did not reach the task loop
        /// (e.g. device discovery failed before any task ran).
        /// </summary>
        public TaskLoopTerminalStatus? TerminalStatus { get; set; }

        /// <summary>
        /// <c>true</c> when the per-task watchdog gave up the run: it flagged the running task as failed and stopped the
        /// loop from starting further tasks (see <see cref="ITaskExecutionService.HandleTaskTimeout"/>). Such a run
        /// ends like an ordinary failure, but the card state is unknown, so automatic mode stops after it.
        /// </summary>
        public bool Abandoned { get; internal set; }
    }

    /// <summary>
    /// Event arguments emitted when the task execution pipeline ends.
    /// </summary>
    public class TaskExecutionCompletedEventArgs : EventArgs
    {
        public TaskExecutionCompletedEventArgs(TaskExecutionResult result)
        {
            Result = result;
        }

        public TaskExecutionResult Result { get; }
    }

    /// <summary>
    /// Coordinates the sequence of discovery, hydration, synchronization, and task execution.
    /// </summary>
    public interface ITaskExecutionService
    {
        event EventHandler<TaskExecutionCompletedEventArgs> ExecutionCompleted;
        int CurrentTaskIndex { get; }

        /// <summary>
        /// Runs the full task pipeline once using the supplied request context.
        /// </summary>
        Task<TaskExecutionResult> ExecuteOnceAsync(TaskExecutionRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// Handles timer-driven timeouts by marking the active task as failed.
        /// </summary>
        void HandleTaskTimeout();
    }

    /// <summary>
    /// Default implementation of <see cref="ITaskExecutionService"/> that bridges readers, hydration, and task loops.
    /// </summary>
    public class TaskExecutionService : ITaskExecutionService
    {
        private readonly IReaderDeviceProvider readerDeviceProvider;
        private readonly IDispatcherTimerAdapter triggerReadChip;
        private readonly IDispatcherTimerAdapter taskTimeout;
        private readonly ITaskExecutionLogger logger;
        private readonly SecureKeyRegistry secureKeys;
        private readonly ExtensionTaskRegistry extensionTasks;
        private TaskExecutionRequest activeRequest;
        private int endedByProjectAt = -1;

        // Set by the per-task watchdog: the run is given up. The loop checks it instead of reading a sentinel from
        // CurrentTaskIndex, so incrementing, error routing and indexing never see a made-up position.
        private volatile bool abandoned;
        private static readonly HashSet<ERROR> RoutedErrorLevels = new HashSet<ERROR>
        {
            ERROR.AuthFailure,
            ERROR.PermissionDenied,
            ERROR.ProtocolConstraint
        };

        public TaskExecutionService(
            IReaderDeviceProvider readerDeviceProvider,
            IDispatcherTimerAdapter triggerReadChip,
            IDispatcherTimerAdapter taskTimeout,
            ITaskExecutionLogger logger = null)
            : this(readerDeviceProvider, triggerReadChip, taskTimeout, logger, SecureKeyRegistry.Empty)
        {
        }

        /// <summary>
        /// Creates the service with the secure key providers its tasks may use. Without them (the public constructor), a task
        /// with a key slot bound to a provider fails with <see cref="ERROR.KeyUnavailable"/>.
        /// </summary>
        /// <param name="readerDeviceProvider">Gives the reader.</param>
        /// <param name="triggerReadChip">The timer that reads the card.</param>
        /// <param name="taskTimeout">The watchdog of a task.</param>
        /// <param name="logger">The logger; may be <c>null</c>.</param>
        /// <param name="secureKeys">The secure key providers; may be <c>null</c> for none.</param>
        /// <param name="extensionTasks">The kinds of task that extensions add; may be <c>null</c> for none (a task of such a kind then ends <c>ProtocolConstraint</c>, as when the extension is not installed).</param>
        internal TaskExecutionService(
            IReaderDeviceProvider readerDeviceProvider,
            IDispatcherTimerAdapter triggerReadChip,
            IDispatcherTimerAdapter taskTimeout,
            ITaskExecutionLogger logger,
            SecureKeyRegistry secureKeys,
            ExtensionTaskRegistry extensionTasks = null)
        {
            this.readerDeviceProvider = readerDeviceProvider;
            this.triggerReadChip = triggerReadChip;
            this.taskTimeout = taskTimeout;
            this.logger = logger ?? new NullTaskExecutionLogger();
            this.secureKeys = secureKeys ?? SecureKeyRegistry.Empty;
            this.extensionTasks = extensionTasks ?? ExtensionTaskRegistry.Empty;
        }

        /// <summary>
        /// Opens a session on the card of the run for a task of an extension (it takes the UID of that card and answers a session, or why
        /// there is none). Set by the application once its extension host exists; <see langword="null"/> (the default) means that a task
        /// of an extension that asks for a session is told that the reader cannot give one.
        /// </summary>
        internal Func<string, CancellationToken, Task<RFiDGear.Contracts.CardSessionOpenResult>> RunCardSessions { get; set; }

        public event EventHandler<TaskExecutionCompletedEventArgs> ExecutionCompleted;

        public int CurrentTaskIndex { get; private set; }

        /// <inheritdoc />
        public async Task<TaskExecutionResult> ExecuteOnceAsync(TaskExecutionRequest request, CancellationToken cancellationToken = default)
        {
            activeRequest = request;
            CurrentTaskIndex = 0;
            abandoned = false;

            var result = new TaskExecutionResult
            {
                ReportOutputPath = request.ReportOutputPath,
                ReportReaderWriter = request.ReportReaderWriter,
                ReportTemplateFile = request.ReportTemplateFile,
                RunSelectedOnly = request.RunSelectedOnly,
                SelectedSetupViewModel = request.SelectedSetupViewModel
            };

            // A new run starts without the colour that the run before left on the top node of a chip.
            ClearProgrammingResults(request);

            var descriptors = BuildTaskDescriptors(request);
            // Use the caller-supplied RunId so the extension host and structured logs share one identity.
            var runId = !string.IsNullOrEmpty(request.RunId) ? request.RunId : Guid.NewGuid().ToString("N");
            result.RunId = runId;

            // A report belongs to a run: it starts from the template, not from the report that the writer built for the card before. The run
            // of the selected task only goes on with the report as it is, and so do the report tasks of one run.
            if (!request.RunSelectedOnly)
            {
                request.ReportReaderWriter?.StartNewReport();
            }

#if DEBUG
            taskTimeout.IsEnabled = false;
#else
            taskTimeout.IsEnabled = true;
            taskTimeout.Start();
#endif
            triggerReadChip.Tag = triggerReadChip.IsEnabled;
            triggerReadChip.IsEnabled = false;

            using var timerScope = new TimerScope(taskTimeout);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (descriptors.Count > 0 && descriptors.All(d => d.ExecuteAsync != null))
                {
                    result.TerminalStatus = await ExecuteStageWithTimeout(
                        "TaskLoop",
                        () => RunTaskLoopAsync(request, result, descriptors, null, null, runId, null, cancellationToken),
                        request.Timeouts?.TaskLoopTimeout,
                        cancellationToken,
                        runId,
                        successEventName: status => "TaskLoop." + status);
                }
                else
                {
                    var deviceResult = await ExecuteStageWithTimeout(
                        "DeviceDiscovery",
                        () => Task.FromResult(new DeviceDiscoveryResult(readerDeviceProvider.GetInstance())),
                        request.Timeouts?.DeviceDiscoveryTimeout,
                        cancellationToken,
                        runId);

                    if (deviceResult.Device == null)
                    {
                        throw new InvalidOperationException("No reader device available for execution.");
                    }

                    using (var device = deviceResult.Device)
                    {
                        var hydrationResult = await ExecuteStageWithTimeout(
                            "ChipHydration",
                            () => HydrateChipAsync(device, request.ExpectedCardUid, cancellationToken),
                            request.Timeouts?.ChipHydrationTimeout,
                            cancellationToken,
                        runId);

                        request.ChipHydrated?.Invoke(hydrationResult.FoundChip);

                        // The card this run's own read found, for the providers that derive a key from it.
                        var cardUid = RFiDGear.Infrastructure.ExtensionHost.ReaderSnapshotBuilder.PrimaryUidOf(hydrationResult.FoundChip);

                        _ = await ExecuteStageWithTimeout(
                            "SelectionSync",
                            () => Task.FromResult(SynchronizeSelection(request, hydrationResult.Chip)),
                            request.Timeouts?.SelectionSyncTimeout,
                            cancellationToken,
                        runId);

                        result.TerminalStatus = await ExecuteStageWithTimeout(
                            "TaskLoop",
                            () => RunTaskLoopAsync(request, result, descriptors, hydrationResult.Chip, device, runId, cardUid, cancellationToken),
                            request.Timeouts?.TaskLoopTimeout,
                            cancellationToken,
                            runId,
                            successEventName: status => "TaskLoop." + status);
                    }
                }
            }
            catch (Exception e)
            {
                logger.LogError("ExecuteOnceAsync", e, new { RunId = runId, CurrentTaskIndex });
                throw;
            }
            finally
            {
                ResetSelectionState(request, result, cancellationToken);
                triggerReadChip.IsEnabled = triggerReadChip.Tag is bool value && value;
            }

            result.SelectedSetupViewModel = request.SelectedSetupViewModel;
            result.Abandoned = abandoned;
            ExecutionCompleted?.Invoke(this, new TaskExecutionCompletedEventArgs(result));
            return result;
        }

        /// <inheritdoc />
        public void HandleTaskTimeout()
        {
#if DEBUG
            taskTimeout.Start();
            taskTimeout.Stop();
            taskTimeout.IsEnabled = false;

            SetTaskFailed(CurrentTaskIndex);
#else
            AbandonRun();
#endif
        }

        /// <summary>
        /// Gives up the run in progress: the task the watchdog was timing is marked failed and the loop stops at its
        /// next check. The task index is left alone, so a task that returns afterwards neither wraps it nor finds
        /// it moved by error routing.
        /// </summary>
        internal void AbandonRun()
        {
            taskTimeout.IsEnabled = false;
            taskTimeout.Stop();

            if (taskTimeout.Tag is int taskIndex)
            {
                SetTaskFailed(taskIndex);
            }

            abandoned = true;
        }

        private void SetTaskFailed(int taskIndex)
        {
            // A run given as descriptors has no task handler.
            if (taskIndex >= 0 &&
                activeRequest?.TaskHandler?.TaskCollection != null &&
                activeRequest.TaskHandler.TaskCollection.Count > taskIndex &&
                activeRequest.TaskHandler.TaskCollection[taskIndex] is IGenericTask task)
            {
                task.IsTaskCompletedSuccessfully = false;
            }
        }

        // The one line that says a run was given up; the loop leaves at two places, and both write it. The position is
        // the task the watchdog was timing, or null when no task was timed yet.
        private void LogAbandoned(string runId, int? taskPosition)
        {
            logger.LogInformation("TaskLoop.Abandoned", new { RunId = runId, TaskPosition = taskPosition, Timestamp = DateTimeOffset.UtcNow });
        }

        private IReadOnlyList<TaskDescriptor> BuildTaskDescriptors(TaskExecutionRequest request)
        {
            if (request.TaskDescriptors != null && request.TaskDescriptors.Count > 0)
            {
                return request.TaskDescriptors;
            }

            var descriptors = new List<TaskDescriptor>();

            if (request?.TaskHandler?.TaskCollection != null)
            {
                for (var index = 0; index < request.TaskHandler.TaskCollection.Count; index++)
                {
                    var task = request.TaskHandler.TaskCollection[index] as IGenericTask;
                    descriptors.Add(new TaskDescriptor(index, task));
                }
            }

            return descriptors;
        }

        private async Task<T> ExecuteStageWithTimeout<T>(string stageName, Func<Task<T>> stageAction, TimeSpan? timeout, CancellationToken cancellationToken, string runId, Func<T, string> successEventName = null)
        {
            logger.LogInformation(stageName + ".Start", new { RunId = runId, CurrentTaskIndex });

            using var linkedCts = timeout.HasValue && timeout.Value != Timeout.InfiniteTimeSpan
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;

            if (linkedCts != null)
            {
                linkedCts.CancelAfter(timeout.Value);
                cancellationToken = linkedCts.Token;
            }

            try
            {
                var stageTask = stageAction();

                if (timeout.HasValue && timeout.Value != Timeout.InfiniteTimeSpan)
                {
                    var completedTask = await Task.WhenAny(stageTask, Task.Delay(timeout.Value, cancellationToken));
                    if (completedTask != stageTask)
                    {
                        throw new TimeoutException($"Stage {stageName} exceeded timeout of {timeout.Value}.");
                    }
                }

                var result = await stageTask;
                var successEvent = successEventName?.Invoke(result) ?? (stageName + ".Success");
                logger.LogInformation(successEvent, new { RunId = runId, Stage = stageName, CurrentTaskIndex, Timestamp = DateTimeOffset.UtcNow });
                return result;
            }
            catch (Exception ex)
            {
                logger.LogError(stageName + ".Failure", ex, new
                {
                    RunId = runId,
                    Stage = stageName,
                    CurrentTaskIndex,
                    ExceptionType = ex.GetType().Name,
                    Message = TaskExecutionLogSanitizer.Sanitize(ex.Message),
                    Timestamp = DateTimeOffset.UtcNow
                });
                throw;
            }
        }

        private Task ExecuteStageWithTimeout(string stageName, Func<Task> stageAction, TimeSpan? timeout, CancellationToken cancellationToken, string runId)
        {
            return ExecuteStageWithTimeout<object>(stageName, async () =>
            {
                await stageAction();
                return null;
            }, timeout, cancellationToken, runId);
        }

        private async Task<ChipHydrationResult> HydrateChipAsync(ReaderDevice device, string expectedCardUid, CancellationToken cancellationToken)
        {
            if (device == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new ChipHydrationResult(new GenericChipModel());
            }

            // Always ReadChipPublic first: it reconnects the reader if the session
            // has lapsed since the last read (required by the Elatec SDK before any
            // DESFire command — connect then search-tag).
            var readResult = await device.ReadChipPublic();
            var genericChip = device.GenericChip ?? new GenericChipModel();

            // What the read itself found. The result is not looked at above, and the chip on the device may be the one of
            // the read before: a PC/SC reader answers a read without a card with an error and leaves it, and so does a
            // read that failed. The same interpretation as the reader scan and the polls of automatic mode decides, so a
            // UID that is reported for this run is one that this run's read saw.
            var found = RFiDGear.Infrastructure.ExtensionHost.ReaderSnapshotBuilder.FromRead(
                null, true, device.IsPcscReader, device.IsConnected, readResult, genericChip);
            var readFoundACard = found.State == RFiDGear.Contracts.ReaderScanState.Ready && found.Credentials.Count > 0;

            // Before anything else is sent to the card: the listing of the applications below can authenticate with a default key.
            RequireTheExpectedCard(expectedCardUid, readFoundACard ? RFiDGear.Infrastructure.ExtensionHost.ReaderSnapshotBuilder.PrimaryUidOf(genericChip) : null);

            // Only for a card that this run's own read found: a read that failed leaves the chip of an earlier card, which must not be
            // listed (the listing can authenticate with a default key).
            if (readFoundACard && IsDesfireCard(genericChip))
            {
                await device.GetMiFareDESFireChipAppIDs();
                genericChip = device.GenericChip ?? genericChip;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ChipHydrationResult(genericChip, readFoundACard ? genericChip : new GenericChipModel());
        }

        // The rule that decides whether the applications of a card are listed and whether a common task gets the DESFire data. The name of
        // the type is compared without regard to the culture (the "I" of DESFire is no "i" in Turkish).
        private static bool IsDesfireCard(GenericChipModel chip) =>
            !string.IsNullOrEmpty(chip?.UID) && chip.CardType.ToString().Contains("desfire", StringComparison.OrdinalIgnoreCase);

        // A run that was given the card it is meant for does not go on with another card, or with none.
        private static void RequireTheExpectedCard(string expectedCardUid, string uidOfTheRead)
        {
            if (expectedCardUid != null && !string.Equals(uidOfTheRead, expectedCardUid, StringComparison.Ordinal))
            {
                throw new ApprovedCardChangedException();
            }
        }

        private SelectionSyncResult SynchronizeSelection(TaskExecutionRequest request, GenericChipModel hydratedChip)
        {
            if (request.TreeViewParentNodes == null)
            {
                return new SelectionSyncResult(hydratedChip, false);
            }

            var selectionChanged = false;

            if (request.TreeViewParentNodes.Any(x => x.IsSelected))
            {
                request.TreeViewParentNodes.First(x => x.IsSelected).IsSelected = false;
                selectionChanged = true;
            }

            if (!string.IsNullOrWhiteSpace(hydratedChip.UID) && request.TreeViewParentNodes.Any(x => x.UID == hydratedChip.UID))
            {
                request.TreeViewParentNodes.First(x => x.UID == hydratedChip.UID).IsSelected = true;
                request.TreeViewParentNodes.First(x => x.IsSelected).IsBeingProgrammed = true;
                selectionChanged = true;
            }

            return new SelectionSyncResult(hydratedChip, selectionChanged);
        }

        private async Task<TaskLoopTerminalStatus> RunTaskLoopAsync(TaskExecutionRequest request, TaskExecutionResult result, IReadOnlyList<TaskDescriptor> descriptors, GenericChipModel genericChip, ReaderDevice device, string runId, string cardUid, CancellationToken cancellationToken)
        {
            endedByProjectAt = -1;

            if (request.TaskHandler?.TaskCollection != null)
            {
                foreach (var item in request.TaskHandler.TaskCollection)
                {
                    if (item is IGenericTask t)
                    {
                        t.ExecutionState = TaskExecutionState.NotStarted;
                    }

                    (item as ITaskOutcomeDetails)?.ClearOutcomeDetails();
                }
            }

            // The tasks of the run may be given as descriptors without a task list; what an earlier run found must not be
            // logged with this one in either case.
            if (descriptors != null)
            {
                foreach (var descriptor in descriptors)
                {
                    (descriptor?.Task as ITaskOutcomeDetails)?.ClearOutcomeDetails();
                }
            }

            var loggedTaskPositions = new HashSet<int>();
            var observations = new List<TaskExecutionObservation>();
            TaskLoopRunResult taskLoopResult = null;
            var terminalStatus = TaskLoopTerminalStatus.Failure;
            int? abandonedAt = null;

            try
            {
                while (!abandoned && descriptors != null && descriptors.Count > 0 && CurrentTaskIndex < descriptors.Count)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(50, cancellationToken);

                    // The watchdog of the task before may have fired while the loop waited. Nothing awaits between this
                    // look and the start of the next task, so the watchdog cannot fire in between: a task that starts
                    // here starts before the run is given up, never after.
                    if (abandoned)
                    {
                        // The index has moved on to the task that will not start; the watchdog timed the one before it,
                        // and its tag says which.
                        int? timedPosition = taskTimeout.Tag is int tag ? tag : (int?)null;

                        // AbandonRun marked that task failed in its model, though it had finished. If it ran, its recorded
                        // outcome says the same now (corrected in place: it is no second attempt) and the evaluator counts
                        // it as given up, as at the end of a task.
                        if (timedPosition is int position &&
                            position < descriptors.Count &&
                            observations.Any(observation => observation.TaskPosition == position && observation.Decision == "Executed"))
                        {
                            var timedDescriptor = descriptors[position];
                            var timedModel = timedDescriptor.Task ?? request.TaskHandler?.TaskCollection?[position] as IGenericTask;
                            ReviseObservation(observations, request, CreateTaskObservation(position, timedDescriptor, timedModel, "Executed", false, includeDetails: false));
                            abandonedAt = position;
                        }

                        LogAbandoned(runId, timedPosition);
                        break;
                    }

                    if (request.RunSelectedOnly && request.TaskHandler.TaskCollection != null)
                    {
                        CurrentTaskIndex = request.TaskHandler.TaskCollection.IndexOf(request.SelectedSetupViewModel);
                    }

                    taskTimeout.Stop();
                    taskTimeout.Start();
                    taskTimeout.IsEnabled = true;
                    taskTimeout.Tag = CurrentTaskIndex;

                    var taskPosition = CurrentTaskIndex;
                    var descriptor = descriptors[taskPosition];
                    var taskModel = descriptor.Task ?? request.TaskHandler?.TaskCollection?[taskPosition] as IGenericTask;

                    request.ConfigureTaskStrategy?.Invoke(
                        taskModel,
                        request.AlternateExecutionKeys ?? request.VariablesFromArgs ?? new Dictionary<string, string>());

                    var executedTask = false;
                    if (request.TaskHandler?.TaskCollection != null && request.TaskHandler.TaskCollection.Count > taskPosition)
                    {
                        request.SelectedSetupViewModel = request.TaskHandler.TaskCollection[taskPosition];
                    }
                    else if (descriptor.Task != null)
                    {
                        request.SelectedSetupViewModel = descriptor.Task;
                    }

                    request.UpdateSelectedSetupViewModel?.Invoke(request.SelectedSetupViewModel);

                    // The keys a task asks for are asked with this: the run, the task, and the card the run found. It
                    // flows into the awaited command and nowhere else, and it holds no key. The watchdog does not run
                    // while a provider is being asked; the registry has a time limit of its own.
                    var taskIndexText = taskModel?.CurrentTaskIndex ?? taskPosition.ToString(CultureInfo.InvariantCulture);
                    using var keyScope = KeyResolutionScope.Open(new KeyResolutionContext(
                        secureKeys,
                        runId,
                        taskIndexText,
                        cardUid,
                        interactive: false,
                        resolutionStarted: () => taskTimeout.Stop(),
                        resolutionFinished: () =>
                        {
                            taskTimeout.Stop();
                            taskTimeout.Start();
                            taskTimeout.IsEnabled = true;
                        },
                        cancellationToken: cancellationToken));

                    try
                    {
                        if (descriptor.ExecuteAsync != null)
                        {
                            await descriptor.ExecuteAsync(cancellationToken);
                            executedTask = true;
                            if (!request.RunSelectedOnly)
                            {
                                CurrentTaskIndex++;
                            }
                        }
                        else if (request.TaskHandler?.TaskCollection != null && request.TaskHandler.TaskCollection.Count > taskPosition)
                        {
                            var taskOfThePosition = request.TaskHandler.TaskCollection[taskPosition];

                            switch (taskOfThePosition)
                            {
                                case CommonTaskViewModel commonTask:
                                    // A common task names the card of this run (%UID, %CHIPTYPE): when the run's own read found no card, the chip
                                    // that the reader still holds is the one of an earlier card, and the task gets none.
                                    executedTask = await HandleCommonTaskAsync(
                                        commonTask, request, result, descriptors, cardUid == null ? new GenericChipModel() : genericChip, device);
                                    break;
                                case GenericChipTaskViewModel genericTask:
                                    executedTask = await HandleGenericChipTaskAsync(genericTask, request, descriptors, device, cardUid);
                                    break;
                                case MifareClassicSetupViewModel classicTask:
                                    executedTask = await HandleClassicTaskAsync(classicTask, request, descriptors);
                                    break;
                                case MifareDesfireSetupViewModel desfireTask:
                                    executedTask = await HandleDesfireTaskAsync(desfireTask, request, descriptors);
                                    break;
                                case MifareUltralightSetupViewModel ultralightTask:
                                    executedTask = await HandleUltralightTaskAsync(ultralightTask, request, descriptors);
                                    break;
                                case ExtensionTaskViewModel extensionTask:
                                    executedTask = await HandleExtensionTaskAsync(extensionTask, request, descriptors, runId, cardUid == null ? new GenericChipModel() : genericChip, cardUid, cancellationToken);
                                    break;
                                default:
                                    // A kind this loop does not know. An arm that does nothing would leave the loop on this position
                                    // for ever (#216: the index does not move and the watchdog is restarted on every pass), so the run
                                    // ends with an error, which the catch below records as a failed task. Only the name of the type
                                    // goes into the text.
                                    throw new NotSupportedException("No handler runs a task of kind " + taskOfThePosition.GetType().Name + ".");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (loggedTaskPositions.Add(taskPosition))
                        {
                            RecordObservation(observations, request, CreateTaskObservation(taskPosition, descriptor, taskModel, "Executed", false, includeDetails: !abandoned));
                            LogTaskOutcome(runId, descriptor, taskModel, "Executed", "Failed", null, ex);
                        }

                        throw;
                    }

                    // A task of the list that is done is not done again when a jump back passes it: the handlers only step
                    // over it, as they do on the second visit of every task. A visit that did not run the task, at a
                    // position that already has its outcome, is that. It is bookkeeping and no skip, so the outcome
                    // stands, however the handler knows that its task is done (by its state or by its error level).
                    var steppedOver = !executedTask && observations.Any(observation => observation.TaskPosition == taskPosition);

                    if (executedTask)
                    {
                        RecordTaskAttempt(taskModel);
                        var routed = ApplyErrorRouting(taskModel, request, descriptors);

                        if (loggedTaskPositions.Add(taskPosition))
                        {
                            // A task the watchdog gave up on failed, whatever it reports when it finally returns.
                            var success = abandoned ? false : GetTaskSuccess(taskModel);
                            RecordObservation(observations, request, CreateTaskObservation(taskPosition, descriptor, taskModel, "Executed", success, includeDetails: !abandoned));

                            LogTaskOutcome(
                                runId,
                                descriptor,
                                taskModel,
                                "Executed",
                                success == true ? "Successful" : success == false ? "Failed" : "Unknown");
                        }

                        // A jump back runs tasks again: their earlier outcome no longer stands for the position, so the
                        // next attempt is logged and recorded in its place.
                        if (routed && CurrentTaskIndex <= taskPosition)
                        {
                            loggedTaskPositions.RemoveWhere(position => position >= CurrentTaskIndex);
                        }
                    }
                    else if (!executedTask && !steppedOver && CurrentTaskIndex != taskPosition && loggedTaskPositions.Add(taskPosition))
                    {
                        var skipReason = GetSkipReason(taskModel);
                        RecordObservation(observations, request, CreateTaskObservation(taskPosition, descriptor, taskModel, "Skipped", null, skipReason));
                        LogTaskOutcome(
                            runId,
                            descriptor,
                            taskModel,
                            "Skipped",
                            "Skipped",
                            skipReason);
                    }

                    if (abandoned)
                    {
                        abandonedAt = taskPosition;
                        LogAbandoned(runId, taskPosition);
                        break;
                    }

                    if (request.RunSelectedOnly)
                    {
                        break;
                    }

                    request.NotifyTreeViewChanged?.Invoke();
                }
            }
            finally
            {
                request.NotifyTreeViewChanged?.Invoke();
                taskTimeout.Stop();
                // A run that the project ended with %EXIT got to the end of what the project wanted: the tasks after the
                // exit are not held against it.
                taskLoopResult = TaskLoopTerminalEvaluator.Evaluate(
                    endedByProjectAt >= 0 ? endedByProjectAt + 1 : descriptors?.Count ?? 0,
                    observations,
                    request?.ErrorRouting,
                    selectedTaskOnly: request?.RunSelectedOnly ?? false,
                    abandonedAt: abandonedAt);

                // A run the watchdog gave up did not complete, whatever the tasks before it answered. The evaluator is told
                // which task was given up (it has given no answer), so its counts agree with the status; the status itself
                // is not left to it.
                terminalStatus = abandoned ? TaskLoopTerminalStatus.Failure : taskLoopResult.TerminalStatus;

                // The status is judged on the tasks up to the exit, but the summary accounts for the whole project: the tasks
                // after the exit were not started either.
                var tasksAfterProjectExit = endedByProjectAt >= 0 ? (descriptors?.Count ?? 0) - endedByProjectAt - 1 : 0;
                logger.LogInformation("TaskLoop.Summary", new
                {
                    RunId = runId,
                    TotalTasks = descriptors?.Count ?? 0,
                    EndedByProjectAt = endedByProjectAt >= 0 ? endedByProjectAt : (int?)null,
                    taskLoopResult.Executed,
                    taskLoopResult.Skipped,
                    taskLoopResult.Failed,
                    taskLoopResult.Successful,
                    taskLoopResult.Unknown,
                    taskLoopResult.AcceptedFailures,
                    taskLoopResult.UnhandledFailures,
                    taskLoopResult.InvalidSkips,
                    NotReached = taskLoopResult.NotReached + tasksAfterProjectExit,
                    TerminalStatus = terminalStatus.ToString(),
                    Timestamp = DateTimeOffset.UtcNow
                });
            }

            return terminalStatus;
        }

        /// <summary>
        /// Adds an observation to the loop's own list, which feeds the terminal evaluation, and mirrors it
        /// into the caller's optional sink. Keeping the two separate means a caller's sink can never
        /// influence the evaluated result. The evaluated list keeps one observation per position, the latest
        /// (a task runs again after a backward jump of error routing); the caller's sink receives every attempt.
        /// </summary>
        private static void RecordObservation(
            List<TaskExecutionObservation> evaluated,
            TaskExecutionRequest request,
            TaskExecutionObservation observation)
        {
            var earlier = evaluated.FindIndex(item => item.TaskPosition == observation.TaskPosition);
            if (earlier >= 0)
            {
                evaluated[earlier] = observation;
            }
            else
            {
                evaluated.Add(observation);
            }

            request.Observations?.Add(observation);
        }

        /// <summary>
        /// Corrects the outcome of the latest attempt of a task, in the loop's own list and in the caller's: no attempt is
        /// added, so a task that ran once still has one entry in each.
        /// </summary>
        private static void ReviseObservation(
            List<TaskExecutionObservation> evaluated,
            TaskExecutionRequest request,
            TaskExecutionObservation observation)
        {
            var earlier = evaluated.FindIndex(item => item.TaskPosition == observation.TaskPosition);
            if (earlier >= 0)
            {
                evaluated[earlier] = observation;
            }
            else
            {
                evaluated.Add(observation);
            }

            var sink = request.Observations;
            if (sink == null)
            {
                return;
            }

            var latest = sink.FindLastIndex(item => item.TaskPosition == observation.TaskPosition);
            if (latest >= 0)
            {
                sink[latest] = observation;
            }
            else
            {
                sink.Add(observation);
            }
        }

        private static TaskExecutionObservation CreateTaskObservation(
            int taskPosition,
            TaskDescriptor descriptor,
            IGenericTask taskModel,
            string decision,
            bool? wasSuccessful,
            string skipReason = null,
            bool includeDetails = true)
        {
            return new TaskExecutionObservation(
                taskPosition,
                descriptor?.Id ?? taskModel?.CurrentTaskIndex,
                taskModel,
                decision,
                wasSuccessful,
                taskModel?.CurrentTaskErrorLevel ?? ERROR.Empty,
                skipReason,
                includeDetails && string.Equals(decision, TaskLoopTerminalEvaluator.ExecutedDecision, StringComparison.Ordinal)
                    ? ReadVerificationDetails(taskModel)
                    : null);
        }

        // What a task that compares values says it compared. Read when the task has just ended, so the next attempt (which forgets
        // it) cannot take it away; whatever goes wrong here never touches the run.
        private static VerificationDetails ReadVerificationDetails(IGenericTask taskModel)
        {
            if (taskModel is not ITaskVerificationSource source)
            {
                return null;
            }

            try
            {
                return source.GetVerificationDetails();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void LogTaskOutcome(
            string runId,
            TaskDescriptor descriptor,
            IGenericTask taskModel,
            string decision,
            string outcome,
            string skipReason = null,
            Exception exception = null)
        {
            logger.LogInformation("Task.Outcome", new
            {
                RunId = runId,
                TaskPosition = descriptor?.Index ?? CurrentTaskIndex,
                TaskId = TaskExecutionLogSanitizer.Sanitize(descriptor?.Id ?? taskModel?.CurrentTaskIndex),
                TaskType = GetTaskTypeName(taskModel),
                Description = GetTaskDescription(taskModel),
                Decision = decision,
                SkipReason = skipReason,
                Outcome = outcome,
                ErrorCode = taskModel?.CurrentTaskErrorLevel.ToString(),
                IsSuccessful = GetTaskSuccess(taskModel),
                ExceptionType = exception?.GetType().Name,
                ExceptionMessage = TaskExecutionLogSanitizer.Sanitize(exception?.Message),
                IO = GetSafeIoMetadata(taskModel, string.Equals(decision, "Executed", StringComparison.Ordinal)),
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        private static bool? GetTaskSuccess(IGenericTask taskModel)
        {
            if (taskModel == null)
            {
                return null;
            }

            if (taskModel.IsTaskCompletedSuccessfully.HasValue)
            {
                return taskModel.IsTaskCompletedSuccessfully.Value;
            }

            if (taskModel.CurrentTaskErrorLevel == ERROR.NoError)
            {
                return true;
            }

            return taskModel.CurrentTaskErrorLevel == ERROR.Empty ? null : false;
        }

        private static string GetSkipReason(IGenericTask taskModel)
        {
            if (taskModel == null)
            {
                return Contracts.TaskSkipReasons.TaskModelUnavailable;
            }

            return taskModel.SelectedExecuteConditionErrorLevel != ERROR.Empty
                ? Contracts.TaskSkipReasons.ExecuteConditionNotMet
                : Contracts.TaskSkipReasons.NotExecuted;
        }

        private static string GetTaskTypeName(IGenericTask taskModel)
        {
            if (taskModel == null)
            {
                return "Unknown";
            }

            try
            {
                var value = taskModel.GetType().GetProperty("SelectedTaskType")?.GetValue(taskModel);
                return TaskExecutionLogSanitizer.Sanitize(value?.ToString() ?? taskModel.GetType().Name);
            }
            catch
            {
                return taskModel.GetType().Name;
            }
        }

        private static string GetTaskDescription(IGenericTask taskModel)
        {
            if (taskModel == null)
            {
                return null;
            }

            try
            {
                var value = taskModel.GetType().GetProperty("SelectedTaskDescription")?.GetValue(taskModel) as string;
                return TaskExecutionLogSanitizer.Sanitize(value);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Collects the key-free, non-payload metadata that is logged with a task outcome.
        /// </summary>
        /// <param name="taskModel">The task whose configured values are described.</param>
        /// <param name="taskExecuted">
        /// <see langword="true"/> when the task was dispatched in this run (decision "Executed"). It gates the details a
        /// task reports about its own attempt: a skipped task has none from this run.
        /// </param>
        /// <returns>The metadata, or <see langword="null"/> when there is nothing to report.</returns>
        internal static object GetSafeIoMetadata(IGenericTask taskModel, bool taskExecuted)
        {
            if (taskModel == null)
            {
                return null;
            }

            var metadata = new Dictionary<string, object>();
            AddSafeIntegerMetadata(metadata, taskModel, "FileNumberCurrentAsInt", "FileNumber");
            AddSafeIntegerMetadata(metadata, taskModel, "FileSizeCurrentAsInt", "FileSizeBytes");

            if (taskExecuted && taskModel is ITaskOutcomeDetails details)
            {
                try
                {
                    var values = SafeScalars(details.GetOutcomeDetails());
                    if (values.Count > 0)
                    {
                        metadata[details.OutcomeDetailsSection] = values;
                    }
                }
                catch (Exception)
                {
                    // Diagnostic metadata must never affect task execution.
                }
            }

            try
            {
                var outputPath = taskModel.GetType().GetProperty("DesfireReadDataFilePath")?.GetValue(taskModel) as string;
                if (outputPath != null)
                {
                    metadata["OutputConfigured"] = !string.IsNullOrWhiteSpace(outputPath);
                }
            }
            catch
            {
                // Diagnostic metadata must never affect task execution.
            }

            return metadata.Count == 0 ? null : metadata;
        }

        /// <summary>
        /// Keeps the numbers and flags of what a task reports. A value of any other kind is dropped, so that text from a
        /// card, a key or an object that serializes into more than it should cannot reach the log through this door.
        /// </summary>
        /// <param name="values">What the task reported.</param>
        /// <returns>The reported values that are numbers or flags.</returns>
        private static Dictionary<string, object> SafeScalars(IReadOnlyDictionary<string, object> values)
        {
            var safe = new Dictionary<string, object>();
            if (values == null)
            {
                return safe;
            }

            foreach (var pair in values)
            {
                if (pair.Value is bool or byte or sbyte or short or ushort or int or uint or long or ulong)
                {
                    safe[pair.Key] = pair.Value;
                }
            }

            return safe;
        }

        private static void AddSafeIntegerMetadata(
            IDictionary<string, object> metadata,
            object source,
            string propertyName,
            string outputName)
        {
            try
            {
                var value = source.GetType().GetProperty(propertyName)?.GetValue(source);
                if (value is int integerValue)
                {
                    metadata[outputName] = integerValue;
                }
            }
            catch
            {
                // Diagnostic metadata must never affect task execution.
            }
        }

        private static void ClearProgrammingResults(TaskExecutionRequest request)
        {
            if (request.TreeViewParentNodes == null)
            {
                return;
            }

            foreach (var node in request.TreeViewParentNodes)
            {
                node.IsProgrammingCompletedSuccessfully = null;
            }
        }

        private void ResetSelectionState(TaskExecutionRequest request, TaskExecutionResult result, CancellationToken cancellationToken)
        {
            // The node that the run marked as being programmed is the node of the card, and it gets the end of the run: the selection of
            // the tree is bound two-way and may be somewhere else by now.
            var programmedNode = request.TreeViewParentNodes?.FirstOrDefault(y => y.IsBeingProgrammed == true);
            if (programmedNode != null)
            {
                programmedNode.IsBeingProgrammed = null;

                // The top node shows how the run ended: green when it succeeded (a failure that a task of the project handles on purpose
                // is no failure of the run), red when it failed or ended on an error before the end of the task list. A run that was
                // cancelled has no verdict.
                programmedNode.IsProgrammingCompletedSuccessfully = cancellationToken.IsCancellationRequested
                    ? null
                    : result.TerminalStatus is TaskLoopTerminalStatus.Success or TaskLoopTerminalStatus.CompletedWithIntentionalFailures;
            }

            if (request.TreeViewParentNodes?.Any(y => y.IsSelected) == true)
            {
                result.RunSelectedOnly = false;
            }
        }

        private static bool TryResolveTaskIndex(IReadOnlyList<TaskDescriptor> descriptors, string descriptorId, out int targetIndex)
        {
            var descriptor = descriptors?.FirstOrDefault(x => x.Id == descriptorId);
            if (descriptor != null)
            {
                targetIndex = descriptor.Index;
                return true;
            }

            targetIndex = -1;
            return false;
        }

        private sealed class TimerScope : IDisposable
        {
            private readonly IDispatcherTimerAdapter timerAdapter;

            public TimerScope(IDispatcherTimerAdapter timerAdapter)
            {
                this.timerAdapter = timerAdapter;
            }

            public void Dispose()
            {
                timerAdapter?.Stop();
                if (timerAdapter != null)
                {
                    timerAdapter.IsEnabled = false;
                }
            }
        }

        private void RecordTaskAttempt(IGenericTask taskModel)
        {
            if (taskModel == null || taskModel.AttemptResults == null)
            {
                return;
            }

            taskModel.AttemptResults.Add(new TaskAttemptResult
            {
                AttemptedAt = DateTimeOffset.Now,
                ErrorLevel = taskModel.CurrentTaskErrorLevel,
                WasSuccessful = taskModel.IsTaskCompletedSuccessfully,
                Message = taskModel.CurrentTaskErrorLevel.ToString()
            });
        }

        /// <summary>
        /// Moves the loop to the recovery task of the error the task ended with, if the request routes that error.
        /// </summary>
        /// <returns><see langword="true"/> when the task index was set.</returns>
        private bool ApplyErrorRouting(IGenericTask taskModel, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors)
        {
            if (abandoned || taskModel == null || request?.ErrorRouting == null || descriptors == null)
            {
                return false;
            }

            if (!RoutedErrorLevels.Contains(taskModel.CurrentTaskErrorLevel))
            {
                return false;
            }

            if (request.ErrorRouting.TryGetValue(taskModel.CurrentTaskErrorLevel, out var descriptorId) &&
                TryResolveTaskIndex(descriptors, descriptorId, out var targetIndex))
            {
                CurrentTaskIndex = targetIndex;
                return true;
            }

            return false;
        }

        // Starts the program of a program task. A project that asks for the application to close (the task %EXIT) closes it
        // when the main window runs the project. A run that has to keep the application open ends at that task instead.
        private void StartProgram(CommonTaskViewModel program, TaskExecutionRequest request, TaskExecutionResult result, IReadOnlyList<TaskDescriptor> descriptors)
        {
            if (!request.KeepApplicationOpen || !program.IsExitRequest)
            {
                program.ExecuteProgramCommand.Execute(null);
                return;
            }

            program.CompleteExitRequest();
            endedByProjectAt = CurrentTaskIndex;
            logger.LogInformation("TaskLoop.ProjectExit", new
            {
                RunId = result?.RunId,
                TaskPosition = CurrentTaskIndex,
                TasksAfter = descriptors.Count - CurrentTaskIndex - 1,
                Timestamp = DateTimeOffset.UtcNow
            });

            // The loop ends when the index is past the last task; the next task is not started.
            CurrentTaskIndex = descriptors.Count;
        }

        private async Task<bool> HandleCommonTaskAsync(CommonTaskViewModel commonTask, TaskExecutionRequest request, TaskExecutionResult result, IReadOnlyList<TaskDescriptor> descriptors, GenericChipModel genericChip, ReaderDevice device)
        {
            (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).GenericChip = genericChip;

            // The DESFire data that the reader holds (the list of applications, the free memory) is the data of the last DESFire card that was
            // listed. A common task gets it only when the card of this run is a DESFire card: after a Classic or an Ultralight card the data
            // of the DESFire card before would name the wrong card in a program task or a report.
            (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).DesfireChip =
                IsDesfireCard(genericChip) ? device.DesfireChip : null;
            (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).AvailableTasks = request.TaskHandler.TaskCollection;
            (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).Args = request.VariablesFromArgs;
            var executed = false;

            switch (commonTask.SelectedTaskType)
            {
                case TaskType_CommonTask.CreateReport:
                {
                    taskTimeout.Stop();
                    var taskModel = request.TaskHandler.TaskCollection[CurrentTaskIndex] as IGenericTask;

                    if (taskModel.ExecutionState == TaskExecutionState.NotStarted)
                    {
                        taskModel.ExecutionState = TaskExecutionState.Running;
                        taskTimeout.Start();
                        taskTimeout.Stop();

                        DirectoryInfo reportTargetPathDirInfo = null;

                        if (request.VariablesFromArgs != null &&
                            request.VariablesFromArgs.TryGetValue("REPORTTARGETPATH", out var targetReportDir))
                        {
                            var directoryName = Path.GetDirectoryName(targetReportDir);
                            if (!string.IsNullOrEmpty(directoryName))
                            {
                                reportTargetPathDirInfo = new DirectoryInfo(directoryName);
                            }
                        }

                        if (taskModel.SelectedExecuteConditionErrorLevel == ERROR.Empty)
                        {
                            if (string.IsNullOrEmpty(result.ReportOutputPath))
                            {
                                var dlg = new SaveFileDialogViewModel
                                {
                                    Title = ResourceLoader.GetResource("windowCaptionSaveReport"),
                                    Filter = ResourceLoader.GetResource("filterStringSaveReport"),
                                    ParentWindow = null,
                                    InitialDirectory = reportTargetPathDirInfo != null ?
                                    (reportTargetPathDirInfo.Exists ? reportTargetPathDirInfo.FullName : null) : null
                                };

                                if (dlg.Show(request.Dialogs) && dlg.FileName != null)
                                {
                                    result.ReportOutputPath = dlg.FileName;
                                }
                            }

                            if (result.ReportReaderWriter == null)
                            {
                                result.ReportReaderWriter = new ReportReaderWriter();
                            }

                            result.ReportReaderWriter.ReportOutputPath = result.ReportOutputPath;
                            if (!string.IsNullOrEmpty(result.ReportTemplateFile))
                            {
                                result.ReportReaderWriter.ReportTemplateFile = result.ReportTemplateFile;
                            }

                            await (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).WriteReportCommand.ExecuteAsync(result.ReportReaderWriter);
                            executed = true;
                        }
                        else
                        {
                            if (TryResolveTaskIndex(descriptors, taskModel.SelectedExecuteConditionTaskIndex, out var targetTaskIndex))
                            {
                                if ((request.TaskHandler.TaskCollection[targetTaskIndex] as IGenericTask).CurrentTaskErrorLevel == taskModel.SelectedExecuteConditionErrorLevel)
                                {
                                    if (string.IsNullOrEmpty(result.ReportOutputPath))
                                    {
                                        var dlg = new SaveFileDialogViewModel
                                        {
                                            Title = ResourceLoader.GetResource("windowCaptionSaveReport"),
                                            Filter = ResourceLoader.GetResource("filterStringSaveReport"),
                                            InitialDirectory = reportTargetPathDirInfo != null ?
                                            (reportTargetPathDirInfo.Exists ? reportTargetPathDirInfo.FullName : null) : null
                                        };

                                        if (dlg.Show(request.Dialogs) && dlg.FileName != null)
                                        {
                                            result.ReportOutputPath = dlg.FileName;
                                        }
                                    }

                                    if (result.ReportReaderWriter == null)
                                    {
                                        result.ReportReaderWriter = new ReportReaderWriter();
                                    }

                                    result.ReportReaderWriter.ReportOutputPath = result.ReportOutputPath;
                                    if (!string.IsNullOrEmpty(result.ReportTemplateFile))
                                    {
                                        result.ReportReaderWriter.ReportTemplateFile = result.ReportTemplateFile;
                                    }

                                    await (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).WriteReportCommand.ExecuteAsync(result.ReportReaderWriter);
                                    executed = true;
                                }
                                else
                                {
                                    CurrentTaskIndex++;
                                }
                            }
                        }

                        taskTimeout.Start();
                        taskModel.ExecutionState = TaskExecutionState.Completed;
                    }
                    else if (taskModel.ExecutionState == TaskExecutionState.Completed)
                    {
                        CurrentTaskIndex++;
                        taskTimeout.Stop();
                        taskTimeout.Start();
                    }
                    break;
                }

                case TaskType_CommonTask.CheckLogicCondition:
                {
                    var taskModel = request.TaskHandler.TaskCollection[CurrentTaskIndex] as IGenericTask;

                    if (taskModel.ExecutionState == TaskExecutionState.NotStarted)
                    {
                        taskModel.ExecutionState = TaskExecutionState.Running;
                        taskTimeout.Start();

                        if (taskModel.SelectedExecuteConditionErrorLevel == ERROR.Empty)
                        {
                            await (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).CheckLogicCondition.ExecuteAsync(request.TaskHandler.TaskCollection);
                            executed = true;
                        }
                        else
                        {
                            if (TryResolveTaskIndex(descriptors, taskModel.SelectedExecuteConditionTaskIndex, out var targetTaskIndex))
                            {
                                if ((request.TaskHandler.TaskCollection[targetTaskIndex] as IGenericTask).CurrentTaskErrorLevel == taskModel.SelectedExecuteConditionErrorLevel)
                                {
                                    await (request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel).CheckLogicCondition.ExecuteAsync(request.TaskHandler.TaskCollection);
                                    executed = true;
                                }
                                else
                                {
                                    CurrentTaskIndex++;
                                }
                            }
                        }

                        taskModel.ExecutionState = TaskExecutionState.Completed;
                    }
                    else if (taskModel.ExecutionState == TaskExecutionState.Completed)
                    {
                        CurrentTaskIndex++;
                        taskTimeout.Stop();
                        taskTimeout.Start();
                    }
                    break;
                }

                case TaskType_CommonTask.ExecuteProgram:
                {
                    var taskModel = request.TaskHandler.TaskCollection[CurrentTaskIndex] as IGenericTask;

                    if (taskModel.ExecutionState == TaskExecutionState.NotStarted)
                    {
                        taskModel.ExecutionState = TaskExecutionState.Running;
                        taskTimeout.Start();

                        if (taskModel.SelectedExecuteConditionErrorLevel == ERROR.Empty)
                        {
                            StartProgram(request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel, request, result, descriptors);
                            executed = true;
                        }
                        else
                        {
                            if (TryResolveTaskIndex(descriptors, taskModel.SelectedExecuteConditionTaskIndex, out var targetTaskIndex))
                            {
                                if ((request.TaskHandler.TaskCollection[targetTaskIndex] as IGenericTask).CurrentTaskErrorLevel == taskModel.SelectedExecuteConditionErrorLevel)
                                {
                                    StartProgram(request.TaskHandler.TaskCollection[CurrentTaskIndex] as CommonTaskViewModel, request, result, descriptors);
                                    executed = true;
                                }
                                else
                                {
                                    CurrentTaskIndex++;
                                }
                            }
                        }

                        taskModel.ExecutionState = TaskExecutionState.Completed;
                    }
                    else if (taskModel.ExecutionState == TaskExecutionState.Completed)
                    {
                        CurrentTaskIndex++;
                        taskTimeout.Stop();
                        taskTimeout.Start();
                    }
                    break;
                }

                default:
                    break;
            }

            return executed;
        }

        private async Task<bool> HandleGenericChipTaskAsync(GenericChipTaskViewModel genericTask, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors, ReaderDevice device, string cardUid)
        {
            switch (genericTask.SelectedTaskType)
            {
                case TaskType_GenericChipTask.ChipIsOfType:
                    return await RunGenericChipCheckAsync(genericTask, request, descriptors, () => genericTask.CheckChipType.ExecuteAsync(device.GenericChip));
                case TaskType_GenericChipTask.ChipIsMultiChip:
                    return await RunGenericChipCheckAsync(genericTask, request, descriptors, () => genericTask.CheckChipIsMultiTecChip.ExecuteAsync(device.GenericChip));
                case TaskType_GenericChipTask.CheckUID:
                    // The variables of the run are the task's only while it runs: a check that is started from a window later must
                    // not find the ones of a run that is over.
                    genericTask.Args = request.VariablesFromArgs;

                    try
                    {
                        // The UID is the one that the read of this run found at its start, the one its result reports: a read that
                        // failed can leave the chip of an earlier card on the device (a PC/SC reader does), and that is not this
                        // run's card. A run whose read found no card passes null, which no expected UID matches.
                        return await RunGenericChipCheckAsync(genericTask, request, descriptors, () => genericTask.CheckUidOfRunAsync(cardUid));
                    }
                    finally
                    {
                        genericTask.Args = null;
                    }

                default:
                    return false;
            }
        }

        // The steps that every check of the generic chip task goes through: a task that has an answer already is stepped over, a
        // task with an execute condition runs only when the task it depends on ended with the error the condition asks for, and
        // otherwise the loop moves on. Only the check itself differs.
        private async Task<bool> RunGenericChipCheckAsync(GenericChipTaskViewModel genericTask, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors, Func<Task> check)
        {
            var executed = false;
            taskTimeout.Start();

            if (genericTask.CurrentTaskErrorLevel != ERROR.Empty)
            {
                genericTask.IsFocused = false;
                CurrentTaskIndex++;

                return false;
            }

            genericTask.IsFocused = true;

            if (genericTask.SelectedExecuteConditionErrorLevel == ERROR.Empty)
            {
                request.UpdateReaderBusy?.Invoke(true);
                await check();
                genericTask.ExecutionState = TaskExecutionState.Completed;
                executed = true;
            }
            else if (TryResolveTaskIndex(descriptors, genericTask.SelectedExecuteConditionTaskIndex, out var targetTaskIndex))
            {
                if ((request.TaskHandler.TaskCollection[targetTaskIndex] as IGenericTask).CurrentTaskErrorLevel == genericTask.SelectedExecuteConditionErrorLevel)
                {
                    request.UpdateReaderBusy?.Invoke(true);
                    await check();
                    // The other handlers mark a task that has run; a placeholder {{Task.n.Result}} of a later task names only those.
                    genericTask.ExecutionState = TaskExecutionState.Completed;
                    executed = true;
                }
                else
                {
                    CurrentTaskIndex++;
                }
            }

            request.UpdateReaderBusy?.Invoke(false);

            return executed;
        }

        private Task<bool> HandleClassicTaskAsync(MifareClassicSetupViewModel classicTask, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors) =>
            RunConditionalTaskAsync(request, descriptors, () => (request.TaskHandler.TaskCollection[CurrentTaskIndex] as MifareClassicSetupViewModel).CommandDelegator.ExecuteAsync(classicTask.SelectedTaskType));

        private Task<bool> HandleUltralightTaskAsync(MifareUltralightSetupViewModel ultralightTask, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors) =>
            RunConditionalTaskAsync(request, descriptors, () => ultralightTask.CommandDelegator.ExecuteAsync(ultralightTask.SelectedTaskType));

        /// <summary>
        /// Runs a task of an extension: the settings and the card of the run go to the kind that the extension registered, under the
        /// condition of the task like any other. A kind that is not installed ends <c>ProtocolConstraint</c> (the registry says so), and the
        /// project is left as it is.
        /// </summary>
        private Task<bool> HandleExtensionTaskAsync(
            ExtensionTaskViewModel extensionTask,
            TaskExecutionRequest request,
            IReadOnlyList<TaskDescriptor> descriptors,
            string runId,
            GenericChipModel chip,
            string cardUid,
            CancellationToken cancellationToken) =>
            RunConditionalTaskAsync(request, descriptors, () => RunExtensionTaskAsync(extensionTask, request, runId, chip, cardUid, cancellationToken));

        private async Task RunExtensionTaskAsync(
            ExtensionTaskViewModel extensionTask,
            TaskExecutionRequest request,
            string runId,
            GenericChipModel chip,
            string cardUid,
            CancellationToken cancellationToken)
        {
            extensionTask.CurrentTaskErrorLevel = ERROR.Empty;

            var hasCard = !string.IsNullOrEmpty(cardUid);
            var values = RunContext.ValuesFor(
                hasCard ? cardUid : null,
                hasCard && chip != null ? ResourceLoader.GetResource(string.Format(CultureInfo.InvariantCulture, "ENUM.CARD_TYPE.{0}", Enum.GetName(typeof(CARD_TYPE), chip.CardType))) : null,
                request.VariablesFromArgs,
                request.TaskHandler.TaskCollection,
                extensionTask,
                DateTime.Now);

            using var context = new ExtensionTaskRunContext(
                extensionTask.CurrentTaskIndex ?? string.Empty,
                extensionTask.Payload,
                hasCard ? cardUid : null,
                values,
                RunCardSessions);

            // The registry owns the deadline of the task (two minutes). The watchdog of a task that talks to a card runs for seconds and
            // would give up a task that is merely slow, so it stands still meanwhile, as it does while a key is asked for.
            taskTimeout.Stop();

            RFiDGear.Contracts.ExtensionTaskResult result;

            try
            {
                result = await extensionTasks.ExecuteAsync(extensionTask.KindId, context, cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                taskTimeout.Stop();
                taskTimeout.Start();
                taskTimeout.IsEnabled = true;
            }

            extensionTask.CurrentTaskErrorLevel = ExtensionTaskStatusMapper.ToError(result.Status);
            extensionTask.IsTaskCompletedSuccessfully = result.IsSuccess;

            // The kind and the answer; the detail is a short fixed token. No UID, no payload, no text of an exception.
            Log.ForContext<TaskExecutionService>().Information(
                "Extension task of kind {KindId} in run {RunId} ended {Status} {Detail}",
                extensionTask.KindId,
                runId,
                result.Status,
                result.Detail ?? string.Empty);
        }

        /// <summary>
        /// The visit of a task that has an execute condition and runs a command: the first visit of a task that has not started runs
        /// the command when it has no condition, or when the task that the condition names ended with the error level that it asks for,
        /// and steps over it when it did not; the visit of a task that is done steps over it. The reader is marked busy for the command.
        /// All the kinds of task that have a command share it.
        /// </summary>
        /// <param name="request">The request of the run.</param>
        /// <param name="descriptors">The tasks of the run, to find the task that the condition names.</param>
        /// <param name="run">The command of the task.</param>
        /// <returns><see langword="true"/> when the command ran on this visit.</returns>
        private async Task<bool> RunConditionalTaskAsync(TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors, Func<Task> run)
        {
            var executed = false;
            var taskModel = request.TaskHandler.TaskCollection[CurrentTaskIndex] as IGenericTask;

            if (taskModel.ExecutionState == TaskExecutionState.NotStarted)
            {
                taskModel.ExecutionState = TaskExecutionState.Running;
                taskTimeout.Start();

                if (taskModel.SelectedExecuteConditionErrorLevel == ERROR.Empty)
                {
                    request.UpdateReaderBusy?.Invoke(true);
                    await run();
                    executed = true;
                }
                else
                {
                    if (TryResolveTaskIndex(descriptors, taskModel.SelectedExecuteConditionTaskIndex, out var targetTaskIndex))
                    {
                        if ((request.TaskHandler.TaskCollection[targetTaskIndex] as IGenericTask).CurrentTaskErrorLevel == taskModel.SelectedExecuteConditionErrorLevel)
                        {
                            request.UpdateReaderBusy?.Invoke(true);
                            await run();
                            executed = true;
                        }
                        else
                        {
                            CurrentTaskIndex++;
                        }
                    }
                }

                request.UpdateReaderBusy?.Invoke(false);
                taskModel.ExecutionState = TaskExecutionState.Completed;
            }
            else if (taskModel.ExecutionState == TaskExecutionState.Completed)
            {
                CurrentTaskIndex++;
                taskTimeout.Stop();
                taskTimeout.Start();
            }

            return executed;
        }

        private Task<bool> HandleDesfireTaskAsync(MifareDesfireSetupViewModel desfireTask, TaskExecutionRequest request, IReadOnlyList<TaskDescriptor> descriptors) =>
            RunConditionalTaskAsync(request, descriptors, () => (request.TaskHandler.TaskCollection[CurrentTaskIndex] as MifareDesfireSetupViewModel).CommandDelegator.ExecuteAsync(desfireTask.SelectedTaskType));
    }
}
