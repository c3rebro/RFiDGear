#nullable enable
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Windows;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionPackages;

namespace RFiDGear.View
{
    /// <summary>
    /// The window that lists the extensions installed for the current user from a package, each with a button that uninstalls it.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half of the class is generated from the XAML, which the analyser cannot see.")]
    public partial class ExtensionUninstallView : Window
    {
        private readonly ExtensionUninstallViewModel _viewModel;

        /// <summary>Creates the window.</summary>
        /// <param name="viewModel">What the window shows.</param>
        internal ExtensionUninstallView(ExtensionUninstallViewModel viewModel)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

            InitializeComponent();
            DataContext = viewModel;

            _viewModel.CloseRequested += OnCloseRequested;
            Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
        }

        private void OnCloseRequested(object? sender, EventArgs e) => Close();
    }

    /// <summary>Shows the window that uninstalls extensions as a modal window of the main window.</summary>
    internal sealed class WpfExtensionUninstallLauncher : IExtensionUninstallLauncher
    {
        /// <inheritdoc />
        public bool Show(Window? owner, ExtensionPackageInstaller installer)
        {
            var viewModel = new ExtensionUninstallViewModel(
                installer,
                new WpfExtensionUninstallDialogs(() => Application.Current?.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.IsActive) ?? owner),
                ResourceLoader.GetResource);

            new ExtensionUninstallView(viewModel) { Owner = owner }.ShowDialog();

            return viewModel.RestartNeeded;
        }
    }

    /// <summary>The questions and messages of the window that uninstalls extensions, shown with message boxes.</summary>
    internal sealed class WpfExtensionUninstallDialogs : IExtensionUninstallDialogs
    {
        private readonly Func<Window?> _owner;

        /// <summary>Creates the dialogs.</summary>
        /// <param name="owner">Gets the window that the dialogs belong to; may give <see langword="null"/>.</param>
        internal WpfExtensionUninstallDialogs(Func<Window?> owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        /// <inheritdoc />
        public bool Confirm(string text) => Show(text, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

        /// <inheritdoc />
        public void Inform(string text, bool isError) =>
            Show(text, MessageBoxButton.OK, isError ? MessageBoxImage.Error : MessageBoxImage.Information, MessageBoxResult.OK);

        private MessageBoxResult Show(string text, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
        {
            var caption = ResourceLoader.GetResource("windowTitleUninstallExtension");
            var owner = _owner();

            return owner != null
                ? MessageBox.Show(owner, text, caption, buttons, image, defaultResult)
                : MessageBox.Show(text, caption, buttons, image, defaultResult);
        }
    }
}
