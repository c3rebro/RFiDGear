using System.Windows;

namespace RFiDGear.View
{
    /// <summary>
    /// The window in which a task of an extension is added or changed (<c>ExtensionTaskDialogViewModel</c>): the index, the description and
    /// the execute condition of every task, and the settings, edited by the editor that the extension brings or as text.
    /// </summary>
    public partial class ExtensionTaskView : Window
    {
        /// <summary>Creates the window.</summary>
        public ExtensionTaskView()
        {
            InitializeComponent();
            MaxHeight = (uint)SystemParameters.MaximizedPrimaryScreenHeight - 8;
        }
    }
}
