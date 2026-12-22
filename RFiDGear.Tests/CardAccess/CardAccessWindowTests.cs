#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.Models;
using RFiDGear.Services;
using RFiDGear.Services.Interfaces;
using RFiDGear.Services.Licensing;
using RFiDGear.ViewModel;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>
    /// The card access of an extension through the real main window: what the license gate does while a session is open, and how
    /// the session and the busy flag of the window keep out of each other's way.
    /// </summary>
    [Collection("SettingsFileAccess")]
    public sealed class CardAccessWindowTests : IDisposable
    {
        private const string Uid = "047D03B2D73884";

        private readonly List<string> _folders = new List<string>();

        public void Dispose()
        {
            foreach (var folder in _folders)
            {
                try
                {
                    if (Directory.Exists(folder))
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                }
                catch (IOException)
                {
                    // A temporary folder that is still held is left for the system to clear; it must not fail a test.
                }
            }
        }

        [Fact]
        public async Task ASessionThatIsOpenWhenTheTrialEnds_HoldsTheDialogBack_AsARunDoes_AndIsNotCutOff()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var service = new FakeLicenseService(LicenseSnapshot.Trial(DateTimeOffset.UtcNow.AddDays(3)));
                var window = await InitializedWindowAsync(service);
                var host = (HeadlessExtensionHost)window.ExtensionHost;
                host.UseCardLinkProvider(new ScriptedCardLinkProvider(new TestCardLink(Uid, CardSessionKind.Iso14443Part4, type4: ScriptedType4Link.Always9000())));

                var session = (await host.CardAccess.OpenSessionAsync()).Session!;

                // The Store says that the trial has ended while a write may be on the wire: the dialog, whose button closes the
                // program, is not shown, and the Buy entry of the menu does not open it either.
                service.Change(LicenseSnapshot.Expired);
                Assert.Empty(window.Dialogs);
                window.BuyCommand.Execute(null);
                Assert.Empty(window.Dialogs);

                // The session is not cut off, and no new one is given.
                Assert.True((await session.Type4!.SelectNdefApplicationAsync()).IsOk);
                Assert.Equal(CardSessionOpenStatus.Busy, (await host.CardAccess.OpenSessionAsync()).Status);

                session.Dispose();
                Assert.Equal(CardSessionOpenStatus.Blocked, (await host.CardAccess.OpenSessionAsync()).Status);

                // Once nothing is in progress the end of the trial is shown (the timer of the window looks once a minute; the
                // Store telling the program again does the same at once).
                service.Change(LicenseSnapshot.Expired);
                Assert.Single(window.Dialogs);
            });
        }

        [Fact]
        public async Task TheBusyFlagOfTheWindow_KeepsASessionOut_AndASessionSetsIt()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var window = await InitializedWindowAsync(new NullLicenseService());
                var host = (HeadlessExtensionHost)window.ExtensionHost;
                host.UseCardLinkProvider(new ScriptedCardLinkProvider(new TestCardLink(Uid, CardSessionKind.Iso14443Part4, type4: ScriptedType4Link.Always9000())));

                // The quick check of the window works on the reader and says so with this flag.
                window.IsReaderBusy = true;
                Assert.Equal(CardSessionOpenStatus.Busy, (await host.CardAccess.OpenSessionAsync()).Status);
                Assert.True(window.IsReaderBusy);

                window.IsReaderBusy = false;
                var session = (await host.CardAccess.OpenSessionAsync()).Session!;
                Assert.True(window.IsReaderBusy);

                session.Dispose();
                Assert.False(window.IsReaderBusy);
            });
        }

        [Fact]
        public async Task TheMainWindow_GivesTheHostTheReaderThatIsInUse_SoWithoutAReaderTheAnswerIsNoReader_NotReaderNotSupported()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var readerBefore = RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader;
                RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader = ReaderTypes.None;
                try
                {
                    var window = await InitializedWindowAsync(new NullLicenseService());

                    var result = await window.ExtensionHost.CardAccess.OpenSessionAsync();

                    // "Not supported" is what a host without the wiring answers; with it, no reader says so.
                    Assert.Equal(CardSessionOpenStatus.NoReader, result.Status);
                }
                finally
                {
                    RFiDGear.Infrastructure.ReaderProviders.ReaderDevice.Reader = readerBefore;
                }
            });
        }

        // A main window that has started up with the given license service; its settings and project folders are the test's own.
        private async Task<MainWindowViewModel> InitializedWindowAsync(ILicenseService licenseService)
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", Guid.NewGuid().ToString("N"));
            _folders.Add(tempRoot);
            var settingsDirectory = Path.Combine(tempRoot, "settings");
            Directory.CreateDirectory(settingsDirectory);

            using (var settings = new SettingsReaderWriter(settingsDirectory, loadSettings: false))
            {
                settings.DefaultSpecification = new DefaultSpecification(true);
                settings.SaveSettings(settings.DefaultSpecification, Path.Combine(settingsDirectory, "settings.xml"));
            }

            var bootstrapper = new DeferredSettingsBootstrapper();
            var viewModel = new MainWindowViewModel(
                bootstrapper,
                new NoopUpdateNotifier(),
                new FakeContextMenuBuilder(),
                new FakeAppStartupInitializer(),
                new FakeTimerFactory(),
                new FakeTaskServiceInitializer(),
                new FakeMenuInitializer(),
                new FakeStartupArgumentProcessor(),
                new NoopUpdateScheduler(),
                new FakeReaderMonitor(),
                new FakeProjectBootstrapper(),
                () => new SettingsReaderWriter(settingsDirectory),
                () => new DatabaseReaderWriter(new ProjectManager(Path.Combine(tempRoot, "appdata"))),
                licenseService: licenseService);

            var initializationTask = viewModel.InitializeAsync();
            bootstrapper.Complete(new SettingsBootstrapResult
            {
                CurrentReaderName = "Reader",
                DefaultReaderProvider = ReaderTypes.None,
                Culture = CultureInfo.InvariantCulture
            });
            await initializationTask;

            return viewModel;
        }
    }
}