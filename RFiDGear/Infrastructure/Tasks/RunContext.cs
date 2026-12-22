#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure.Tasks.Interfaces;

using System;
using System.Collections.Generic;
using System.Linq;

namespace RFiDGear.Infrastructure.Tasks
{
    /// <summary>
    /// A text of a task holds a placeholder (<c>{{Group.Name}}</c>) that could not be replaced: the group or the name is not known, or
    /// the run has no value for it (no card, a variable the caller did not give, a task that has not run). The task stops before it
    /// reaches a card or writes a field, because a text with <c>{{...}}</c> in it would be written as it is.
    /// <para>
    /// The message names nothing: a placeholder, a variable and a value belong in no log.
    /// </para>
    /// </summary>
    internal sealed class PlaceholderUnresolvedException : InvalidOperationException
    {
        /// <summary>Creates the exception.</summary>
        /// <param name="unresolved">How many placeholders of the text could not be replaced.</param>
        /// <param name="total">How many placeholders the text has.</param>
        internal PlaceholderUnresolvedException(int unresolved, int total)
            : base($"{unresolved} of {total} placeholders of a text could not be replaced.")
        {
        }
    }

    /// <summary>
    /// What a run knows about itself that a text may name: the card, the day, the variables of the caller and the results of the tasks
    /// that have run. It is read when a task needs it, from the state of the run at that moment (the task that asks, the tasks before it),
    /// and it is never saved: the text of a task stays as it was typed, so that the next run (the next card) resolves it again.
    /// </summary>
    internal static class RunContext
    {
        /// <summary>
        /// Collects the values for one task of a run.
        /// </summary>
        /// <param name="cardUid">The UID of the card of the run, or <see langword="null"/> when it has none.</param>
        /// <param name="cardType">The name of the type of the card as a person reads it, or <see langword="null"/>.</param>
        /// <param name="variables">The variables of the caller of the run, or <see langword="null"/> when it gave none.</param>
        /// <param name="tasks">The tasks of the project, in order, or <see langword="null"/> outside a project.</param>
        /// <param name="current">The task that asks; its own result is not a result that it can name.</param>
        /// <param name="now">The moment the task asks.</param>
        /// <returns>The values of the run.</returns>
        internal static PlaceholderValues ValuesFor(
            string? cardUid,
            string? cardType,
            IReadOnlyDictionary<string, string>? variables,
            IEnumerable<object>? tasks,
            object? current,
            DateTime now)
        {
            var results = new Dictionary<string, string>(StringComparer.Ordinal);
            string? previous = null;
            IGenericTask? before = null;

            foreach (var task in tasks?.OfType<IGenericTask>() ?? Enumerable.Empty<IGenericTask>())
            {
                if (ReferenceEquals(task, current))
                {
                    previous = ResultOf(before);
                    continue;
                }

                var result = ResultOf(task);

                if (result != null && !string.IsNullOrEmpty(task.CurrentTaskIndex))
                {
                    results[task.CurrentTaskIndex] = result;
                }

                before = task;
            }

            return new PlaceholderValues
            {
                CardUid = cardUid,
                CardType = cardType,
                Today = now.Date,
                Variables = variables,
                PreviousTaskResult = previous,
                TaskResults = results
            };
        }

        /// <summary>
        /// Replaces the placeholders of a text and stops when one cannot be replaced.
        /// </summary>
        /// <param name="text">The text as it was typed.</param>
        /// <param name="values">The values of the run.</param>
        /// <param name="transformLiteral">What to do with the typed text between the placeholders (see <see cref="PlaceholderResolver.Resolve"/>), or <see langword="null"/>.</param>
        /// <returns>The text with every placeholder replaced. A text without a placeholder comes back as it is.</returns>
        /// <exception cref="PlaceholderUnresolvedException">A placeholder could not be replaced.</exception>
        internal static string ResolveOrThrow(string text, PlaceholderValues values, Func<string, string>? transformLiteral = null)
        {
            var resolution = PlaceholderResolver.Resolve(text, values, transformLiteral);

            return resolution.IsComplete
                ? resolution.Text!
                : throw new PlaceholderUnresolvedException(resolution.Issues.Count, resolution.PlaceholderCount);
        }

        // The name of the result of a task that has run in this pass; a task that has not run has none.
        private static string? ResultOf(IGenericTask? task)
        {
            return task is { ExecutionState: TaskExecutionState.Completed } && task.CurrentTaskErrorLevel != ERROR.Empty
                ? task.CurrentTaskErrorLevel.ToString()
                : null;
        }
    }
}
