#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition.Hosting;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;

using Serilog;

namespace RFiDGear.Services.ExtensionTasks
{
    /// <summary>One kind of task that an extension adds: the id a project stores and the name the user sees.</summary>
    /// <param name="Id">The kind id.</param>
    /// <param name="DisplayName">The name shown to the user.</param>
    public sealed record ExtensionTaskKindInfo(string Id, string DisplayName);

    /// <summary>What the check of the settings of a task found.</summary>
    /// <param name="IsValid"><see langword="true"/> when the task can be run.</param>
    /// <param name="Problem">Why not, in words for the user; <see langword="null"/> when valid.</param>
    internal sealed record ExtensionTaskValidation(bool IsValid, string? Problem)
    {
        /// <summary>Gets the answer for settings that can be run.</summary>
        internal static ExtensionTaskValidation Valid { get; } = new ExtensionTaskValidation(true, null);

        /// <summary>Says that the settings cannot be run.</summary>
        /// <param name="problem">Why not.</param>
        /// <returns>The answer.</returns>
        internal static ExtensionTaskValidation Invalid(string problem) => new ExtensionTaskValidation(false, problem);
    }

    /// <summary>
    /// The kinds of task that extensions add to the project, and the only way to call one (modelled on <c>SecureKeyRegistry</c>): the
    /// kinds are found once, with the id and the name that each exports, and a call to one runs on a worker thread without the
    /// caller's synchronization context, under a time limit, and whatever the task does wrong becomes an answer of the host. An
    /// exception of a task is logged by its type only: what an extension throws can hold what it was working on (a UID, the data
    /// of a card), and the host promises not to print that. A kind that nobody registered (a project that came from a PC with
    /// another extension) is not an error of the registry: <see cref="IsAvailable"/> says no, and a run ends
    /// <see cref="ExtensionTaskStatus.ProtocolConstraint"/> with the detail <c>ExtensionMissing</c>.
    /// </summary>
    internal sealed class ExtensionTaskRegistry
    {
        /// <summary>The fixed detail of a run of a kind that is not installed.</summary>
        internal static string MissingDetail => "ExtensionMissing";

        /// <summary>The longest detail the host passes on.</summary>
        internal static int MaxDetailLength => 64;

        private static readonly TimeSpan DefaultValidateTimeoutValue = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan DefaultExecuteTimeoutValue = TimeSpan.FromMinutes(2);

        private readonly IReadOnlyDictionary<string, Entry> _entries;
        private readonly TimeSpan _validateTimeout;
        private readonly TimeSpan _executeTimeout;

        private ExtensionTaskRegistry(IReadOnlyDictionary<string, Entry> entries, TimeSpan validateTimeout, TimeSpan executeTimeout)
        {
            _entries = entries;
            _validateTimeout = validateTimeout;
            _executeTimeout = executeTimeout;
        }

        /// <summary>Gets how long the check of the settings and the making of default settings may take.</summary>
        internal static TimeSpan DefaultValidateTimeout => DefaultValidateTimeoutValue;

        /// <summary>Gets how long a run of a task may take before the host stops waiting for it.</summary>
        internal static TimeSpan DefaultExecuteTimeout => DefaultExecuteTimeoutValue;

        /// <summary>Gets a registry without a kind.</summary>
        internal static ExtensionTaskRegistry Empty { get; } = Create(Array.Empty<Lazy<IExtensionTask, IExtensionTaskMetadata>>());

        /// <summary>Gets the kinds, by name.</summary>
        internal IReadOnlyList<ExtensionTaskKindInfo> Kinds =>
            _entries.Values
                .Select(entry => new ExtensionTaskKindInfo(entry.Id, entry.DisplayName))
                .OrderBy(kind => kind.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(kind => kind.Id, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Builds the registry from the extensions that are installed. Call it on the user-interface thread, once: the tasks are
        /// created here, which runs the constructors of the extension classes.
        /// </summary>
        /// <returns>The registry.</returns>
        internal static ExtensionTaskRegistry FromApplicationExtensions() =>
            FromComposition(() =>
            {
                MefHelper.Instance.EnsureCompose();

                return MefHelper.Instance.Container;
            });

        /// <summary>
        /// Builds the registry from the container that <paramref name="compose"/> gives. When it throws, the registry holds no kind.
        /// Internal so that a test can make composing fail.
        /// </summary>
        /// <param name="compose">Composes the extensions and returns the container.</param>
        /// <returns>The registry.</returns>
        internal static ExtensionTaskRegistry FromComposition(Func<CompositionContainer?> compose)
        {
            try
            {
                return FromContainer(compose());
            }
            catch (Exception e)
            {
                Log.ForContext<ExtensionTaskRegistry>().Error(
                    "The tasks of the extensions could not be set up ({ExceptionType}); continuing without them",
                    e.GetType().FullName);

                return Empty;
            }
        }

        /// <summary>
        /// Builds the registry from the tasks that MEF found in the container. A container that fails the query is logged, and the
        /// registry then holds no kind.
        /// </summary>
        /// <param name="container">The composed container; may be <see langword="null"/> when MEF is not composed.</param>
        /// <returns>The registry.</returns>
        internal static ExtensionTaskRegistry FromContainer(CompositionContainer? container)
        {
            if (container == null)
            {
                return Empty;
            }

            try
            {
                return Create(container.GetExports<IExtensionTask, IExtensionTaskMetadata>().ToList());
            }
            catch (Exception e)
            {
                // Only the type: what an extension throws while its export is evaluated is not ours to print.
                Log.ForContext<ExtensionTaskRegistry>().Error(
                    "The extensions' tasks could not be listed ({ExceptionType}); continuing without them",
                    e.GetType().FullName);

                return Empty;
            }
        }

        /// <summary>
        /// Builds the registry. A task is left out, with a log entry, when its id is not valid, when its metadata cannot be read, when
        /// another extension uses the same id (neither is used: there is no safe way to tell which one the project meant) or when it
        /// cannot be created.
        /// </summary>
        /// <param name="extensions">The exports found in extensions.</param>
        /// <param name="validateTimeout">How long the check of settings may take; defaults to <see cref="DefaultValidateTimeout"/>.</param>
        /// <param name="executeTimeout">How long a run may take; defaults to <see cref="DefaultExecuteTimeout"/>.</param>
        /// <returns>The registry.</returns>
        internal static ExtensionTaskRegistry Create(
            IEnumerable<Lazy<IExtensionTask, IExtensionTaskMetadata>> extensions,
            TimeSpan? validateTimeout = null,
            TimeSpan? executeTimeout = null)
        {
            ArgumentNullException.ThrowIfNull(extensions);

            var candidates = ReadMetadata(extensions);
            var usedByMoreThanOne = candidates
                .GroupBy(candidate => candidate.Id, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);

            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

            foreach (var candidate in candidates.OrderBy(candidate => candidate.Id, StringComparer.Ordinal))
            {
                if (usedByMoreThanOne.Contains(candidate.Id))
                {
                    Log.ForContext<ExtensionTaskRegistry>().Warning("The task kind {KindId} was ignored: more than one extension uses this id", candidate.Id);
                }
                else if (TryCreate(candidate, out var task))
                {
                    entries.Add(candidate.Id, new Entry(candidate.Id, candidate.DisplayName, task));
                    Log.ForContext<ExtensionTaskRegistry>().Information(
                        "Extension task kind {KindId} ({DisplayName}) from {TaskAssembly}",
                        candidate.Id,
                        candidate.DisplayName,
                        task.GetType().Assembly.GetName().Name);
                }
            }

            return new ExtensionTaskRegistry(entries, validateTimeout ?? DefaultValidateTimeout, executeTimeout ?? DefaultExecuteTimeout);
        }

        /// <summary>Returns whether a kind with this id is registered.</summary>
        /// <param name="kindId">The kind id from a project.</param>
        /// <returns><see langword="true"/> when it is registered.</returns>
        internal bool IsAvailable(string? kindId) => kindId != null && _entries.ContainsKey(kindId);

        /// <summary>Gets the name the user sees for a kind.</summary>
        /// <param name="kindId">The kind id from a project.</param>
        /// <returns>The name, or <see langword="null"/> for a kind that is not registered.</returns>
        internal string? DisplayNameOf(string? kindId) => kindId != null && _entries.TryGetValue(kindId, out var entry) ? entry.DisplayName : null;

        /// <summary>
        /// Makes the editor that a kind brings for the settings of a task (<see cref="IExtensionTaskEditorSource"/>). Unlike every other call
        /// this one runs on the caller's thread, which has to be the user-interface thread (a control cannot be made anywhere else), and it
        /// has no time limit: a kind that blocks here blocks the window, which is why only the construction of the control is asked of it.
        /// What it throws is logged by type, and the dialog then shows the text of the settings.
        /// </summary>
        /// <param name="kindId">The kind id.</param>
        /// <param name="payload">The settings of the task.</param>
        /// <returns>The editor, or <see langword="null"/> when the kind is not registered, has none, or failed to make it.</returns>
        internal IExtensionTaskEditor? CreateEditor(string? kindId, string payload)
        {
            if (kindId == null || !_entries.TryGetValue(kindId, out var entry) || entry.Task is not IExtensionTaskEditorSource source)
            {
                return null;
            }

            try
            {
                var editor = source.CreateEditor(payload);

                return editor?.View == null ? null : editor;
            }
            catch (Exception e)
            {
                LogFailure(kindId, "CreateEditor", e);

                return null;
            }
        }

        /// <summary>Makes the settings of a new task of a kind.</summary>
        /// <param name="kindId">The kind id.</param>
        /// <param name="cancellationToken">Cancelled when the caller gives up.</param>
        /// <returns>The payload, or <see langword="null"/> when the kind is not registered, the task failed or the text cannot be saved in a project.</returns>
        internal async Task<string?> CreateDefaultPayloadAsync(string? kindId, CancellationToken cancellationToken = default)
        {
            if (kindId == null || !_entries.TryGetValue(kindId, out var entry))
            {
                return null;
            }

            var answer = await CallAsync(entry, "CreateDefaultPayload", _ => Task.FromResult<string?>(entry.Task.CreateDefaultPayload()), _validateTimeout, cancellationToken).ConfigureAwait(false);

            return answer.Completed && ExtensionTaskPayload.IsStorable(answer.Value) ? answer.Value : null;
        }

        /// <summary>Checks the settings of a task without touching a card.</summary>
        /// <param name="kindId">The kind id from the project.</param>
        /// <param name="payload">The settings from the project.</param>
        /// <param name="cancellationToken">Cancelled when the caller gives up.</param>
        /// <returns>The answer; a kind that is not registered, a task that failed and one that took too long are all invalid, with a reason.</returns>
        internal async Task<ExtensionTaskValidation> ValidateAsync(string? kindId, string? payload, CancellationToken cancellationToken = default)
        {
            if (kindId == null || !_entries.TryGetValue(kindId, out var entry))
            {
                return ExtensionTaskValidation.Invalid(MissingDetail);
            }

            var text = payload ?? string.Empty;
            var answer = await CallAsync(entry, "Validate", _ => Task.FromResult(entry.Task.Validate(text)), _validateTimeout, cancellationToken).ConfigureAwait(false);

            if (!answer.Completed)
            {
                return ExtensionTaskValidation.Invalid(answer.Reason);
            }

            return answer.Value == null ? ExtensionTaskValidation.Valid : ExtensionTaskValidation.Invalid(Sanitized(answer.Value, 200));
        }

        /// <summary>
        /// Runs a task of a kind. The call runs on a worker thread without the caller's synchronization context, and the host stops
        /// waiting after the time limit. Never throws for anything a task does; a caller that cancels gets the cancellation.
        /// </summary>
        /// <param name="kindId">The kind id from the project. A kind that nobody registered ends <see cref="ExtensionTaskStatus.ProtocolConstraint"/> with the detail <see cref="MissingDetail"/>.</param>
        /// <param name="context">The settings and the card of the run.</param>
        /// <param name="cancellationToken">Cancelled when the run is stopped.</param>
        /// <returns>The answer; the detail holds only what <see cref="ExtensionTaskResult"/> allows.</returns>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
        internal async Task<ExtensionTaskResult> ExecuteAsync(string? kindId, IExtensionTaskContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (kindId == null || !_entries.TryGetValue(kindId, out var entry))
            {
                return new ExtensionTaskResult(ExtensionTaskStatus.ProtocolConstraint, MissingDetail);
            }

            var answer = await CallAsync(entry, "Execute", token => entry.Task.ExecuteAsync(context, token), _executeTimeout, cancellationToken).ConfigureAwait(false);

            if (!answer.Completed)
            {
                return new ExtensionTaskResult(ExtensionTaskStatus.Unknown, answer.Reason);
            }

            var result = answer.Value;

            if (result == null)
            {
                return new ExtensionTaskResult(ExtensionTaskStatus.Unknown, "NoResult");
            }

            return new ExtensionTaskResult(result.Status, SanitizedDetail(result.Detail));
        }

        /// <summary>Keeps of a detail what is allowed in it: letters, digits, <c>.</c>, <c>_</c>, <c>-</c> and <c>:</c>, at most 64 characters.</summary>
        /// <param name="detail">What the task gave.</param>
        /// <returns>The detail, or <see langword="null"/> when nothing of it is left.</returns>
        internal static string? SanitizedDetail(string? detail)
        {
            if (string.IsNullOrEmpty(detail))
            {
                return null;
            }

            var kept = new StringBuilder(Math.Min(detail.Length, MaxDetailLength));

            foreach (var c in detail)
            {
                if (kept.Length == MaxDetailLength)
                {
                    break;
                }

                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' or ':')
                {
                    kept.Append(c);
                }
            }

            return kept.Length == 0 ? null : kept.ToString();
        }

        private static string Sanitized(string text, int maxLength)
        {
            var kept = new StringBuilder(Math.Min(text.Length, maxLength));

            foreach (var c in text)
            {
                if (kept.Length == maxLength)
                {
                    break;
                }

                kept.Append(char.IsControl(c) ? ' ' : c);
            }

            return kept.ToString();
        }

        /// <summary>
        /// Calls a task on a worker thread, with its own cancellation source (cancelled when the time is out or the caller gives up) and a
        /// limit that does not wait for a task that ignores the token.
        /// </summary>
        private static async Task<Call<T>> CallAsync<T>(Entry entry, string operation, Func<CancellationToken, Task<T>> call, TimeSpan timeout, CancellationToken cancellationToken)
            where T : class?
        {
            cancellationToken.ThrowIfCancellationRequested();

            var stop = new CancellationTokenSource();
            var started = Task.Run(() => call(stop.Token), CancellationToken.None);

            // What a task that finishes late does is looked at, so that nothing stays unobserved, and the source that was cancelled for
            // it goes only when nothing can cancel it any more (the task may still be running when the host has stopped waiting).
            _ = started.ContinueWith(
                finished =>
                {
                    ObserveLate(finished, entry.Id, operation);
                    stop.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            using var limit = new CancellationTokenSource(timeout);
            using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
            var abandoned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = gaveUp.Token.Register(() => abandoned.TrySetResult(true));

            var first = await Task.WhenAny(started, abandoned.Task).ConfigureAwait(false);

            if (first != started)
            {
                // The callbacks that the task registered on its token run on the thread that cancels: a callback that blocks or throws is
                // its own business and must not keep the caller waiting or reach it, so the cancellation is made on another thread.
                _ = Task.Run(() => CancelQuietly(stop, entry.Id, operation));

                cancellationToken.ThrowIfCancellationRequested();

                Log.ForContext<ExtensionTaskRegistry>().Warning("Extension task kind {KindId} ran out of time in {Operation}", entry.Id, operation);

                return Call<T>.Failed("Timeout");
            }

            if (started.IsFaulted)
            {
                LogFailure(entry.Id, operation, started.Exception?.GetBaseException());

                return Call<T>.Failed("ExtensionFailed");
            }

            if (started.IsCanceled)
            {
                return Call<T>.Failed("Cancelled");
            }

            return Call<T>.Done(started.Result);
        }

        private static void CancelQuietly(CancellationTokenSource stop, string kindId, string operation)
        {
            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The task ended first and the source went with it: nothing is left to cancel.
            }
            catch (Exception e)
            {
                // A callback of the task threw: only the type, as for everything an extension does.
                LogFailure(kindId, operation + "Cancel", e is AggregateException aggregate ? aggregate.GetBaseException() : e);
            }
        }

        private static void ObserveLate(Task finished, string kindId, string operation)
        {
            if (finished.IsFaulted)
            {
                LogFailure(kindId, operation, finished.Exception?.GetBaseException());
            }
        }

        private static void LogFailure(string kindId, string operation, Exception? exception) =>
            Log.ForContext<ExtensionTaskRegistry>().Warning(
                "Extension task kind {KindId} failed in {Operation} with {ExceptionType}",
                kindId,
                operation,
                exception?.GetType().FullName ?? "unknown");

        private static List<Candidate> ReadMetadata(IEnumerable<Lazy<IExtensionTask, IExtensionTaskMetadata>> extensions)
        {
            var candidates = new List<Candidate>();

            foreach (var export in extensions)
            {
                string id;
                string displayName;

                try
                {
                    id = export.Metadata.Id;
                    displayName = export.Metadata.DisplayName;
                }
                catch (Exception e)
                {
                    Log.ForContext<ExtensionTaskRegistry>().Warning(
                        "A task of an extension was ignored: its metadata cannot be read ({ExceptionType})",
                        e.GetType().FullName);
                    continue;
                }

                if (!ExtensionTaskKindSyntax.IsValidKindId(id))
                {
                    Log.ForContext<ExtensionTaskRegistry>().Warning(
                        "A task of an extension was ignored: its id is not 1 to {MaxLength} of a-z, 0-9, '.', '_' or '-'",
                        ExtensionTaskKindSyntax.MaxKindIdLength);
                    continue;
                }

                candidates.Add(new Candidate(id, string.IsNullOrWhiteSpace(displayName) ? id : displayName, export));
            }

            return candidates;
        }

        private static bool TryCreate(Candidate candidate, out IExtensionTask task)
        {
            try
            {
                task = candidate.Export.Value;

                if (task != null)
                {
                    return true;
                }

                Log.ForContext<ExtensionTaskRegistry>().Warning("The task kind {KindId} was ignored: the extension gave no task", candidate.Id);
            }
            catch (Exception e)
            {
                Log.ForContext<ExtensionTaskRegistry>().Warning(
                    "The task kind {KindId} was ignored: it could not be created ({ExceptionType})",
                    candidate.Id,
                    e.GetType().FullName);
                task = null!;
            }

            return false;
        }

        private sealed record Entry(string Id, string DisplayName, IExtensionTask Task);

        private sealed record Candidate(string Id, string DisplayName, Lazy<IExtensionTask, IExtensionTaskMetadata> Export);

        private sealed class Call<T>
            where T : class?
        {
            private Call(bool completed, T? value, string reason)
            {
                Completed = completed;
                Value = value;
                Reason = reason;
            }

            internal bool Completed { get; }

            internal T? Value { get; }

            internal string Reason { get; }

            internal static Call<T> Done(T? value) => new Call<T>(true, value, string.Empty);

            internal static Call<T> Failed(string reason) => new Call<T>(false, null, reason);
        }
    }
}
