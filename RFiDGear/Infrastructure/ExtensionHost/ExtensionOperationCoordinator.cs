#nullable enable
using System;
using System.Linq;
using System.Threading;

using Serilog;

namespace RFiDGear.Infrastructure.ExtensionHost
{
    /// <summary>
    /// Shared admission gate for <see cref="ProjectHostImpl"/> and <see cref="TaskExecHostImpl"/>.
    /// Guarantees that at most one load, one execution, one project edit (New, ReplaceTaskCollection, or a
    /// task-status reset), one reader scan or one card operation (a session of an extension on the card) is in progress at any
    /// time, eliminating the TOCTOU race between checking a flag and replacing the task collection.
    /// </summary>
    public sealed class ExtensionOperationCoordinator
    {
        // Possible states of the coordinator.
        private const int Idle = 0;
        private const int Loading = 1;
        private const int Executing = 2;
        private const int Mutating = 3;
        private const int Scanning = 4;
        private const int CardOperation = 5;

        private int _state;
        private int _executionBlocked;

        /// <summary>
        /// Gets or sets a value indicating whether new executions are refused. The license gate sets it when the trial of the
        /// Store edition has ended. An execution that is already admitted is not touched: a card operation is never cut off.
        /// It is not a state of the coordinator: a refusal looks like any other one (<see cref="TryBeginExecution"/> returns
        /// <c>false</c>), which every caller already handles.
        /// </summary>
        internal bool ExecutionBlocked
        {
            get => Volatile.Read(ref _executionBlocked) != 0;
            set => Volatile.Write(ref _executionBlocked, value ? 1 : 0);
        }

        /// <summary>
        /// Raised each time the coordinator enters or leaves the executing state: once after a successful
        /// <see cref="TryBeginExecution"/>, and once when a release finds the state <c>Executing</c>. It is never
        /// raised for a refused attempt, for loads, for project edits, or for reader scans. The state has already changed when it is
        /// raised, so <see cref="IsExecuting"/> reports the new value. Handlers run synchronously on the thread that
        /// made the transition; an exception from one is logged and does not reach the caller, because it would
        /// otherwise leave the gate held.
        /// </summary>
        internal event EventHandler? IsExecutingChanged;

        /// <summary>
        /// Attempts to begin a project load. Returns <c>true</c> if the load was admitted;
        /// returns <c>false</c> if another load, an execution, a project edit, a reader scan or a card operation is already in progress.
        /// Callers must pair each <c>true</c> return with a call to <see cref="EndLoad"/>.
        /// </summary>
        public bool TryBeginLoad() =>
            Interlocked.CompareExchange(ref _state, Loading, Idle) == Idle;

        /// <summary>
        /// Releases the load slot. Must be called in a <c>finally</c> block after <see cref="TryBeginLoad"/> returns <c>true</c>.
        /// </summary>
        public void EndLoad() =>
            ReleaseToIdle();

        /// <summary>
        /// Attempts to begin a task execution. Returns <c>true</c> if execution was admitted;
        /// returns <c>false</c> if a load, a project edit, a reader scan, a card operation, or another execution is already in progress, or if
        /// new executions are blocked (<see cref="ExecutionBlocked"/>).
        /// Callers must pair each <c>true</c> return with a call to <see cref="EndExecution"/>.
        /// </summary>
        public bool TryBeginExecution()
        {
            if (Interlocked.CompareExchange(ref _state, Executing, Idle) != Idle)
            {
                return false;
            }

            // Checked after the slot is taken, not before: the license gate sets the block and then looks whether a run is in
            // progress, so either this attempt sees the block, or the gate sees this run. (A check before the slot would leave a
            // gap in which a run is admitted behind the dialog of the ended trial.) The slot is given back without an event: a
            // refused attempt is never announced.
            if (ExecutionBlocked)
            {
                Interlocked.CompareExchange(ref _state, Idle, Executing);
                return false;
            }

            RaiseIsExecutingChanged();
            return true;
        }

        /// <summary>
        /// Releases the execution slot. Must be called in a <c>finally</c> block after <see cref="TryBeginExecution"/> returns <c>true</c>.
        /// </summary>
        public void EndExecution() =>
            ReleaseToIdle();

        /// <summary>
        /// Attempts to begin a project edit: one that replaces the task collection (New, ReplaceTaskCollection) or one
        /// that clears the state of every task (a task-status reset).
        /// Returns <c>true</c> if the edit was admitted; returns <c>false</c> if a load, an execution, a reader scan, a card
        /// operation, or another edit is already in progress, so the collection can never change under a running task loop.
        /// Callers must pair each <c>true</c> return with a call to <see cref="EndProjectOperation"/>.
        /// </summary>
        public bool TryBeginProjectOperation() =>
            Interlocked.CompareExchange(ref _state, Mutating, Idle) == Idle;

        /// <summary>
        /// Releases the project-edit slot. Must be called in a <c>finally</c> block after
        /// <see cref="TryBeginProjectOperation"/> returns <c>true</c>.
        /// </summary>
        public void EndProjectOperation() =>
            ReleaseToIdle();

        /// <summary>
        /// Attempts to begin a reader scan (<c>IReaderHost.ScanAsync</c>). Returns <c>true</c> if the scan was admitted;
        /// returns <c>false</c> if a load, an execution, a project edit, a card operation or another scan is in progress. While a scan is
        /// admitted, none of those can start: a scan re-activates the card, which would end a card session in the
        /// middle of an operation. Callers must pair each <c>true</c> return with a call to <see cref="EndScan"/>.
        /// </summary>
        public bool TryBeginScan() =>
            Interlocked.CompareExchange(ref _state, Scanning, Idle) == Idle;

        /// <summary>
        /// Releases the scan slot. Must be called in a <c>finally</c> block after <see cref="TryBeginScan"/> returns <c>true</c>.
        /// </summary>
        public void EndScan() =>
            ReleaseToIdle();

        /// <summary>
        /// Attempts to begin a card operation: a session that an extension holds on the card (<c>ICardAccessHost</c>), which lasts
        /// from the opening of the session to its disposal. Returns <c>true</c> if the operation was admitted; returns <c>false</c>
        /// if a load, an execution, a project edit, a reader scan or another card operation is in progress, or if new executions
        /// are blocked (<see cref="ExecutionBlocked"/>): a card operation is work on a card like a run is, so a trial that has
        /// ended refuses it too. While one is admitted, none of those can start.
        /// Callers must pair each <c>true</c> return with a call to <see cref="EndCardOperation"/>.
        /// </summary>
        public bool TryBeginCardOperation()
        {
            if (Interlocked.CompareExchange(ref _state, CardOperation, Idle) != Idle)
            {
                return false;
            }

            // Checked after the slot is taken, for the same reason as in TryBeginExecution: the license gate sets the block and then
            // looks whether work is in progress, so either this attempt sees the block or the gate sees this operation. The slot is
            // given back without an event: a card operation is not an execution and is never announced.
            if (ExecutionBlocked)
            {
                Interlocked.CompareExchange(ref _state, Idle, CardOperation);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Releases the card-operation slot. Must be called in a <c>finally</c> block after <see cref="TryBeginCardOperation"/>
        /// returns <c>true</c>.
        /// </summary>
        public void EndCardOperation() =>
            ReleaseToIdle();

        /// <summary>
        /// <c>true</c> when nothing is in progress: no load, run, project edit, reader scan or card operation. A hint for callers that only
        /// want to look; the state can change right after it is read, so admission still goes through the
        /// <c>TryBegin*</c> methods.
        /// </summary>
        public bool IsIdle => Volatile.Read(ref _state) == Idle;

        /// <summary><c>true</c> when a task execution is in progress.</summary>
        public bool IsExecuting => Volatile.Read(ref _state) == Executing;

        /// <summary><c>true</c> when a project load is in progress.</summary>
        public bool IsLoading => Volatile.Read(ref _state) == Loading;

        /// <summary><c>true</c> when a project edit (New, ReplaceTaskCollection, or a task-status reset) is in progress.</summary>
        public bool IsMutating => Volatile.Read(ref _state) == Mutating;

        /// <summary><c>true</c> when a reader scan is in progress.</summary>
        public bool IsScanning => Volatile.Read(ref _state) == Scanning;

        /// <summary><c>true</c> when a card operation (a session of an extension on the card) is in progress.</summary>
        public bool IsCardOperationInProgress => Volatile.Read(ref _state) == CardOperation;

        /// <summary>
        /// <c>true</c> when work on a card is in progress that must not be interrupted: a task execution or a card operation. The
        /// license gate asks this before it shows the dialog of an ended trial, whose button closes the program: a run is one attempt
        /// per card operation, and so is a write of an extension. It is one read of the state, so it never sees a mixture of the two.
        /// </summary>
        public bool IsCardWorkInProgress
        {
            get
            {
                var state = Volatile.Read(ref _state);

                return state == Executing || state == CardOperation;
            }
        }

        /// <summary>
        /// Unconditionally returns to idle, as the <c>End*</c> methods always have, and announces the change
        /// only when the state it replaced was <c>Executing</c>. Releasing while idle, loading, mutating or scanning
        /// changes nothing a subscriber can observe.
        /// </summary>
        private void ReleaseToIdle()
        {
            var previous = Interlocked.Exchange(ref _state, Idle);
            if (previous == Executing)
            {
                RaiseIsExecutingChanged();
            }
        }

        /// <summary>
        /// Raises <see cref="IsExecutingChanged"/> to each handler in isolation. This runs inside admission and
        /// release, so an exception that escaped here would either leave the gate held or skip the release.
        /// </summary>
        private void RaiseIsExecutingChanged()
        {
            var handlers = IsExecutingChanged;
            if (handlers == null)
            {
                return;
            }

            foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
            {
                try
                {
                    handler(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    var error = new SanitizedException(ex);
                    Log.ForContext<ExtensionOperationCoordinator>().Error(
                        "An IsExecutingChanged handler threw; the exception was not propagated. {ExceptionType}: {ExceptionMessage} {ExceptionStackTrace}",
                        error.TypeName, error.Message, error.StackTrace);
                }
            }
        }
    }
}
