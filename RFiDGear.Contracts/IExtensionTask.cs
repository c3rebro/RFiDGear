using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// A kind of task that an extension adds to the project: it has settings that the project saves (the payload, a text that only
    /// the extension reads), and it runs as a step of the project like any other task, in its order, under its condition ("run only
    /// if task 3 ended without an error"). It is exported from an extension with <c>[ExtensionTask("id", "Display name")]</c> (see the
    /// extension SDK). The rules a task has to keep:
    /// <list type="bullet">
    /// <item><description>
    /// <b>Thread safety.</b> The host creates one instance per kind and calls it from worker threads, never from the user-interface
    /// thread and never with a synchronization context. Keep no state of a run in the instance.
    /// </description></item>
    /// <item><description>
    /// <b>Stable settings.</b> The payload is saved in projects, so the extension has to keep reading what it wrote before. A project
    /// that was saved with a newer version of the extension may reach an older one: <see cref="Validate"/> says so, instead of
    /// the task failing on the card.
    /// </description></item>
    /// <item><description>
    /// <b>No secrets outside the answer.</b> Do not log or throw a UID, a key or the data of a card. The host catches everything
    /// that a task throws and logs only the exception type and the id of the kind.
    /// </description></item>
    /// <item><description>
    /// <b>One attempt.</b> Whatever changes a card is tried once and never repeated (a card that was taken away half way is
    /// <see cref="ExtensionTaskStatus.TransportError"/>); the project decides whether to try again.
    /// </description></item>
    /// <item><description>
    /// <b>Time.</b> Honour the token. The host stops waiting after a limit and then ends the task as
    /// <see cref="ExtensionTaskStatus.Unknown"/>.
    /// </description></item>
    /// </list>
    /// Extensions run inside the application with its full rights; a task is trusted as much as the application is.
    /// </summary>
    public interface IExtensionTask
    {
        /// <summary>Makes the settings of a new task of this kind.</summary>
        /// <returns>The payload text. It must be storable in an XML text (no control characters but tab, line feed and carriage return), and its line breaks are kept as line feeds (a project file does not keep a carriage return); a text of nothing but white space is kept as the empty text.</returns>
        string CreateDefaultPayload();

        /// <summary>Checks the settings of a task without touching a card.</summary>
        /// <param name="payload">The settings as saved in the project.</param>
        /// <returns><see langword="null"/> when they can be run, otherwise a short text that tells the user what is wrong.</returns>
        string? Validate(string payload);

        /// <summary>Runs the task.</summary>
        /// <param name="context">The settings and the card of this run.</param>
        /// <param name="cancellationToken">Cancelled when the run is stopped or the time is out.</param>
        /// <returns>How the task ended. Throwing is treated as <see cref="ExtensionTaskStatus.Unknown"/>.</returns>
        Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken);
    }
}
