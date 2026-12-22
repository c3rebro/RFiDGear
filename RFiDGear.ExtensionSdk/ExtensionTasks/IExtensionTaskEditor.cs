using System.Windows;
using RFiDGear.Contracts;

namespace RFiDGear.ExtensionSdk
{
    /// <summary>
    /// Implemented by the class of an <see cref="IExtensionTask"/> that has an editor of its own for the settings of a task (the
    /// payload). Without it the host shows the payload as text that the user can change. The dialog that adds or changes a task asks
    /// the kind for an editor each time it opens, on the user-interface thread; the editor lives as long as that dialog.
    /// </summary>
    public interface IExtensionTaskEditorSource
    {
        /// <summary>Makes an editor for the settings of one task. Called on the user-interface thread, every time the dialog opens.</summary>
        /// <param name="payload">The settings of the task as saved in the project (for a new task: <see cref="IExtensionTask.CreateDefaultPayload"/>).</param>
        /// <returns>The editor; it is not shared between dialogs.</returns>
        IExtensionTaskEditor CreateEditor(string payload);
    }

    /// <summary>The editor of the settings of one task, as long as its dialog is open. Everything runs on the user-interface thread.</summary>
    public interface IExtensionTaskEditor
    {
        /// <summary>Gets the control that the dialog shows. It is created for this editor and not shared.</summary>
        FrameworkElement View { get; }

        /// <summary>
        /// Gets the settings as the editor holds them now: the text that becomes the payload of the task. It is asked when the user
        /// confirms the dialog; the host then checks it with <see cref="IExtensionTask.Validate"/> and keeps the dialog open, with
        /// the answer shown, when that is not <see langword="null"/>.
        /// </summary>
        /// <returns>The payload text (line breaks become line feeds, and a text of nothing but white space is the empty text).</returns>
        string GetPayload();
    }
}
