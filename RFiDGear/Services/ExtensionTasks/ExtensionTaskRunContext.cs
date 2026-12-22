#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;

using Serilog;

namespace RFiDGear.Services.ExtensionTasks
{
    /// <summary>
    /// What one run of a task of an extension is given (<see cref="IExtensionTaskContext"/>): the settings of the task, the card of the
    /// run, the values of the placeholders and a way to open a session on that card. It lives for one call of the task; whatever
    /// session the task left open is closed by <see cref="Dispose"/>, which the loop calls when the task has ended or has been given up.
    /// </summary>
    internal sealed class ExtensionTaskRunContext : IExtensionTaskContext, IDisposable
    {
        private readonly Func<string, CancellationToken, Task<CardSessionOpenResult>>? _openForRun;
        private readonly List<ICardSession> _sessions = new List<ICardSession>();
        private readonly object _gate = new object();
        private bool _disposed;

        /// <summary>Creates the context.</summary>
        /// <param name="taskIndex">The index of the task in the project.</param>
        /// <param name="payload">The settings of the task.</param>
        /// <param name="cardUid">The UID of the card of the run, or <see langword="null"/> when the run found none.</param>
        /// <param name="placeholders">The values of the placeholders for this task.</param>
        /// <param name="openForRun">Opens a session on the card of the run (it takes the UID); <see langword="null"/> for a host that cannot.</param>
        internal ExtensionTaskRunContext(
            string taskIndex,
            string payload,
            string? cardUid,
            PlaceholderValues placeholders,
            Func<string, CancellationToken, Task<CardSessionOpenResult>>? openForRun)
        {
            TaskIndex = taskIndex;
            Payload = payload;
            CardUid = cardUid;
            Placeholders = placeholders;
            _openForRun = openForRun;
        }

        /// <inheritdoc />
        public string TaskIndex { get; }

        /// <inheritdoc />
        public string Payload { get; }

        /// <inheritdoc />
        public string? CardUid { get; }

        /// <inheritdoc />
        public PlaceholderValues Placeholders { get; }

        /// <inheritdoc />
        public async Task<CardSessionOpenResult> OpenCardSessionAsync(CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(CardUid))
            {
                return new CardSessionOpenResult(CardSessionOpenStatus.NoCard, null);
            }

            if (_openForRun == null)
            {
                return new CardSessionOpenResult(CardSessionOpenStatus.ReaderNotSupported, null);
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    // A task that outlived its deadline asks again after the run has gone on: the reader is not its to open any more (the
                    // opener takes no gate and no slot, the run that holds them is another one by now).
                    return new CardSessionOpenResult(CardSessionOpenStatus.Failed, null);
                }
            }

            CardSessionOpenResult result;

            try
            {
                result = await _openForRun(CardUid, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                // Only the type: the text of a reader exception can hold what the card sent.
                Log.ForContext<ExtensionTaskRunContext>().Warning("Opening the session of the card of the run failed with {ExceptionType}.", e.GetType().FullName);

                return new CardSessionOpenResult(CardSessionOpenStatus.Failed, null);
            }

            if (result.Session != null)
            {
                bool closed;

                lock (_gate)
                {
                    closed = _disposed;

                    if (!closed)
                    {
                        _sessions.Add(result.Session);
                    }
                }

                if (closed)
                {
                    // The task has ended or was given up while the session was being opened: nothing may keep the reader.
                    result.Session.Dispose();

                    return new CardSessionOpenResult(CardSessionOpenStatus.Failed, null);
                }
            }

            return result;
        }

        /// <summary>Closes every session that the task opened and did not close.</summary>
        public void Dispose()
        {
            ICardSession[] open;

            lock (_gate)
            {
                _disposed = true;
                open = _sessions.ToArray();
                _sessions.Clear();
            }

            foreach (var session in open)
            {
                try
                {
                    session.Dispose();
                }
                catch (Exception e)
                {
                    Log.ForContext<ExtensionTaskRunContext>().Warning("Closing a session that a task left open failed with {ExceptionType}.", e.GetType().FullName);
                }
            }
        }
    }
}
