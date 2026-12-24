#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RFiDGear.Infrastructure.ExtensionPackages
{
    /// <summary>Shows the window that uninstalls extensions; the application shows it modal, the tests answer for it.</summary>
    internal interface IExtensionUninstallLauncher
    {
        /// <summary>Shows the window and waits until it is closed.</summary>
        /// <param name="owner">The window it belongs to; may be <see langword="null"/>.</param>
        /// <param name="installer">The installer that lists and uninstalls.</param>
        /// <returns><see langword="true"/> when an extension was marked for removal, so that RFiDGear has to be started again.</returns>
        bool Show(Window? owner, ExtensionPackageInstaller installer);
    }
    /// <summary>The questions and messages of the window that uninstalls an extension. The application shows message boxes, the tests answer for the person.</summary>
    internal interface IExtensionUninstallDialogs
    {
        /// <summary>Asks whether an extension may be uninstalled.</summary>
        /// <param name="text">The question, with what the person has to know.</param>
        /// <returns><see langword="true"/> when the person agrees.</returns>
        bool Confirm(string text);

        /// <summary>Tells the person what happened.</summary>
        /// <param name="text">The message.</param>
        /// <param name="isError">Whether the extension was not uninstalled because something failed.</param>
        void Inform(string text, bool isError);
    }

    /// <summary>One extension in the window that uninstalls extensions: what it is, a button that uninstalls it, and what is going to happen to it.</summary>
    internal sealed class ExtensionUninstallRow : ObservableObject
    {
        private bool _isPending;

        /// <summary>Creates a row.</summary>
        /// <param name="extension">The extension the row stands for.</param>
        /// <param name="text">Gives the text of a resource key.</param>
        /// <param name="uninstall">What the button does; it gets the row.</param>
        internal ExtensionUninstallRow(InstalledExtension extension, Func<string, string> text, Action<ExtensionUninstallRow> uninstall)
        {
            Extension = extension ?? throw new ArgumentNullException(nameof(extension));
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(uninstall);

            Title = extension.Version == null ? extension.Id : extension.Id + " " + extension.Version;
            Note = extension.AlsoForAllUsers ? text("textUninstallExtensionAlsoAllUsers") : string.Empty;
            UninstallText = text("buttonContentUninstallExtension");
            UninstallToolTip = text("toolTipUninstallExtension");
            PendingText = text("textUninstallExtensionPending");
            UninstallCommand = new RelayCommand(() => uninstall(this), () => !IsPending);
        }

        /// <summary>Gets the extension.</summary>
        public InstalledExtension Extension { get; }

        /// <summary>Gets the id and the version, as the person reads them.</summary>
        public string Title { get; }

        /// <summary>Gets what else the person should know (a copy for all users stays); empty for nothing.</summary>
        public string Note { get; }

        /// <summary>Gets a value indicating whether there is a note.</summary>
        public bool HasNote => Note.Length > 0;

        /// <summary>Gets the text of the button.</summary>
        public string UninstallText { get; }

        /// <summary>Gets the tooltip of the button.</summary>
        public string UninstallToolTip { get; }

        /// <summary>Gets what a row that was uninstalled says.</summary>
        public string PendingText { get; }

        /// <summary>Gets the command of the button; it cannot be used again once the extension is marked.</summary>
        public ICommand UninstallCommand { get; }

        /// <summary>Gets a value indicating whether the extension is marked for removal (it goes when RFiDGear is started again).</summary>
        public bool IsPending
        {
            get => _isPending;
            internal set
            {
                if (SetProperty(ref _isPending, value))
                {
                    OnPropertyChanged(nameof(CanUninstall));
                    ((RelayCommand)UninstallCommand).NotifyCanExecuteChanged();
                }
            }
        }

        /// <summary>Gets a value indicating whether the button can be used.</summary>
        public bool CanUninstall => !_isPending;
    }

    /// <summary>
    /// The window that lists the extensions which were installed for the current user from a package, with a button to uninstall each.
    /// An uninstall asks first, marks the extension for removal and says that it goes at the next start; nothing is deleted while the
    /// program runs. The extensions in the folder of the program (for all users) are not listed: this user cannot remove them.
    /// </summary>
    internal sealed class ExtensionUninstallViewModel : ObservableObject
    {
        private readonly ExtensionPackageInstaller _installer;
        private readonly IExtensionUninstallDialogs _dialogs;
        private readonly Func<string, string> _text;
        private IReadOnlyList<ExtensionUninstallRow> _rows = Array.Empty<ExtensionUninstallRow>();

        /// <summary>Creates the view model and reads the list.</summary>
        /// <param name="installer">The installer, which knows the folders and does the uninstall.</param>
        /// <param name="dialogs">How to ask the person and tell them what happened.</param>
        /// <param name="text">Gives the text of a resource key, in the language of the application.</param>
        internal ExtensionUninstallViewModel(ExtensionPackageInstaller installer, IExtensionUninstallDialogs dialogs, Func<string, string> text)
        {
            _installer = installer ?? throw new ArgumentNullException(nameof(installer));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _text = text ?? throw new ArgumentNullException(nameof(text));

            CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
            Refresh();
        }

        /// <summary>Raised when the person asks to close the window.</summary>
        internal event EventHandler? CloseRequested;

        /// <summary>Gets the extensions, with their buttons.</summary>
        public IReadOnlyList<ExtensionUninstallRow> Rows => _rows;

        /// <summary>Gets a value indicating whether any extension is listed.</summary>
        public bool HasRows => _rows.Count > 0;

        /// <summary>Gets a value indicating whether the text that says there is none is shown.</summary>
        public bool ShowNoneText => _rows.Count == 0;

        /// <summary>Gets a value indicating whether an extension was marked for removal: RFiDGear has to be started again for it to go.</summary>
        internal bool RestartNeeded { get; private set; }

        /// <summary>Gets the title of the window.</summary>
        public string Title => _text("windowTitleUninstallExtension");

        /// <summary>Gets the text at the top.</summary>
        public string IntroText => _text("labelUninstallExtensionIntro");

        /// <summary>Gets what is shown when there is no extension.</summary>
        public string NoneText => _text("labelUninstallExtensionNone");

        /// <summary>Gets the note about the extensions for all users.</summary>
        public string AllUsersText => _text("labelUninstallExtensionAllUsers");

        /// <summary>Gets the text of the button that closes the window.</summary>
        public string CloseText => _text("buttonContentUninstallExtensionClose");

        /// <summary>Gets the command of the button that closes the window.</summary>
        public ICommand CloseCommand { get; }

        /// <summary>Reads the list again; an extension that was marked stays in it as one that goes at the next start.</summary>
        internal void Refresh()
        {
            var pending = new HashSet<string>(_rows.Where(row => row.IsPending).Select(row => row.Extension.Id), StringComparer.OrdinalIgnoreCase);
            var rows = _installer.ListInstalled().Select(extension => new ExtensionUninstallRow(extension, _text, Uninstall)).ToList();

            // What was marked is not listed by the installer any more; the person still sees it, as one that goes at the next start.
            foreach (var id in pending.Where(id => rows.All(row => !string.Equals(row.Extension.Id, id, StringComparison.OrdinalIgnoreCase))))
            {
                var kept = _rows.First(row => string.Equals(row.Extension.Id, id, StringComparison.OrdinalIgnoreCase));
                kept.IsPending = true;
                rows.Add(kept);
            }

            _rows = rows.OrderBy(row => row.Extension.Id, StringComparer.OrdinalIgnoreCase).ToList();

            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(ShowNoneText));
        }

        private void Uninstall(ExtensionUninstallRow row)
        {
            var extension = row.Extension;
            var name = row.Title;

            var also = extension.AlsoForAllUsers ? Environment.NewLine + Environment.NewLine + _text("textUninstallExtensionAlsoAllUsers") : string.Empty;
            if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _text("messageUninstallExtensionConfirm"), extension.Id, extension.Version, also)))
            {
                return;
            }

            switch (_installer.Uninstall(extension.Id))
            {
                case ExtensionRemoval.Marked:
                    row.IsPending = true;
                    RestartNeeded = true;
                    _dialogs.Inform(string.Format(CultureInfo.CurrentCulture, _text("messageUninstallExtensionPending"), name), false);
                    break;

                case ExtensionRemoval.NotInstalled:
                    _dialogs.Inform(string.Format(CultureInfo.CurrentCulture, _text("messageUninstallExtensionGone"), name), false);
                    Refresh();
                    break;

                case ExtensionRemoval.Partly:
                    // The versions that were marked go at the next start and the rest is used then: the list shows what is left.
                    RestartNeeded = true;
                    Refresh();
                    _dialogs.Inform(string.Format(CultureInfo.CurrentCulture, _text("messageUninstallExtensionPartly"), name), true);
                    break;

                default:
                    _dialogs.Inform(string.Format(CultureInfo.CurrentCulture, _text("messageUninstallExtensionFailed"), name), true);
                    break;
            }
        }
    }
}
