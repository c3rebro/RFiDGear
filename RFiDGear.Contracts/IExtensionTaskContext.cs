using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// What a task of an extension gets for one run: its own settings, the card of the run and the values that its settings may
    /// name by <c>{{Group.Name}}</c>. It is valid for that one call of <see cref="IExtensionTask.ExecuteAsync"/> only; do not keep it.
    /// </summary>
    public interface IExtensionTaskContext
    {
        /// <summary>Gets the index of the task in the project, as the project stores it. Free text: do not put it into a path or a query.</summary>
        string TaskIndex { get; }

        /// <summary>Gets the settings of the task, as saved in the project: the text that <see cref="IExtensionTask.CreateDefaultPayload"/> or the extension's own editor made, with its line breaks as line feeds (a project file does not keep a carriage return) and, when it was nothing but white space, empty. It still holds the placeholders; resolve them with <see cref="PlaceholderResolver"/> and <see cref="Placeholders"/>.</summary>
        string Payload { get; }

        /// <summary>Gets the UID of the card that this run read at its start (upper-case hex, no separators), or <see langword="null"/> when it found none.</summary>
        string? CardUid { get; }

        /// <summary>Gets the values that the placeholders of the settings take: the card of the run, the type of the card, today, the variables of the run and the results of the tasks before this one.</summary>
        PlaceholderValues Placeholders { get; }

        /// <summary>
        /// Opens a session on the card that this run is working on: the card with <see cref="CardUid"/>, never another one. Unlike
        /// <see cref="ICardAccessHost.OpenSessionAsync"/> it does not compete with the run for the reader (the run holds it). Dispose the
        /// session before the task ends; a session that was left open is closed by the host when the task ends.
        /// </summary>
        /// <param name="cancellationToken">Cancels the open.</param>
        /// <returns>The result: a session, or why there is none (no card, another card, a reader that cannot).</returns>
        Task<CardSessionOpenResult> OpenCardSessionAsync(CancellationToken cancellationToken = default);
    }
}
