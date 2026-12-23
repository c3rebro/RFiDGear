using Elatec.NET;
using Elatec.NET.Interfaces;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Models;
using RFiDGear.UI.MVVMDialogs.ViewModels.Interfaces;
using RFiDGear.ViewModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// A reader's COM port can be open in one provider object only. Found on 2026-12-23: the provider was changed from PC/SC to the TWN4 in the
    /// settings window, "Connect" opened the port in a provider of the window, and after "Save" the status bar showed "port busy" until the
    /// program was closed, because <c>Dispose</c> of the Elatec provider does nothing and nobody let go of the port. The readers here are doubles.
    /// </summary>
    [Collection("SettingsFileAccess")]
    public class ReaderPortReleaseTests
    {
        private const string Port = "COM-TEST";

        // ── the provider ──────────────────────────────────────────────────────

        [Fact]
        public async Task ReleasingTheReader_ClosesThePort_SoThatAnotherProviderCanOpenIt()
        {
            var ports = new PortRegistry();
            var first = new PortHoldingProvider(ports);
            var second = new PortHoldingProvider(ports);

            await first.ConnectAsync();
            Assert.True(ports.IsOpen(Port));

            // What the settings window did on close, and still is no way to let go: Dispose does nothing on purpose (the application disposes
            // its one shared provider after many operations and expects the reader to stay open).
            first.Dispose();
            Assert.True(ports.IsOpen(Port));
            await second.ConnectAsync();
            Assert.False(second.IsConnected);
            Assert.NotNull(second.LastConnectError);

            first.ReleaseReader();

            Assert.False(ports.IsOpen(Port));
            Assert.False(first.IsConnected);

            await second.ConnectAsync();
            Assert.True(ports.IsOpen(Port));
            Assert.True(second.IsConnected);
        }

        [Fact]
        public async Task AProviderThatWasReleased_CanConnectAgain()
        {
            var ports = new PortRegistry();
            var provider = new PortHoldingProvider(ports);

            await provider.ConnectAsync();
            provider.ReleaseReader();
            provider.ReleaseReader();
            await provider.ConnectAsync();

            Assert.True(ports.IsOpen(Port));
            Assert.True(provider.IsConnected);
        }

        // The settings window may be closed while "Connect" is still reading the chip. The release must neither wait for that operation on the
        // thread of the user interface (the operation may need it) nor take the reader from under it.
        [Fact]
        public async Task ReleasingWhileAnOperationUsesTheReader_NeitherBlocksNorCutsItOff_AndClosesWhenItIsDone()
        {
            var ports = new PortRegistry();
            var provider = new PortHoldingProvider(ports);
            await provider.ConnectAsync();
            await provider.StartAnOperationAsync();

            provider.ReleaseReader();

            Assert.True(ports.IsOpen(Port), "the operation was cut off");

            provider.EndTheOperation();

            Assert.True(await WaitUntil(() => !ports.IsOpen(Port)), "the port was not closed after the operation ended");
            Assert.False(provider.IsConnected);
        }

        // The same for the connect itself: it opens the port and then asks the reader for its version. A release in between must wait, or the
        // connect finds its device gone when it resumes.
        [Fact]
        public async Task ReleasingWhileTheProviderConnects_WaitsForTheConnect_AndDoesNotTakeTheDeviceFromIt()
        {
            var gate = new TaskCompletionSource();
            var ports = new PortRegistry { Gate = gate.Task };
            var provider = new PortHoldingProvider(ports);

            var connecting = provider.ConnectAsync();
            Assert.True(await WaitUntil(() => ports.IsOpen(Port)), "the connect never opened the port");

            provider.ReleaseReader();

            Assert.True(ports.IsOpen(Port), "the connect was cut off");

            gate.SetResult();
            await connecting;

            Assert.DoesNotContain("NullReference", provider.LastConnectError ?? string.Empty, StringComparison.Ordinal);
            Assert.True(await WaitUntil(() => !ports.IsOpen(Port)), "the port was not closed after the connect ended");
        }

        // The release may come before the connect has made its device (the readers are still being looked for): there is nothing to close
        // then, and the connect must not go on to open a port that nobody closes. A connect that is asked for later is not affected.
        [Fact]
        public async Task ReleasingBeforeTheConnectHasMadeItsDevice_ClosesWhatTheConnectOpens_ButNotALaterConnect()
        {
            var ports = new PortRegistry();
            var provider = new PortHoldingProvider(ports);
            using var enumerating = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            provider.OnEnumerate = () =>
            {
                enumerating.Set();
                Assert.True(proceed.Wait(TimeSpan.FromSeconds(10)), "the test did not let the connect go on");
            };

            var connecting = Task.Run(() => provider.ConnectAsync());
            Assert.True(enumerating.Wait(TimeSpan.FromSeconds(10)), "the connect never looked for the readers");

            provider.ReleaseReader();
            provider.OnEnumerate = null;
            proceed.Set();
            await connecting;

            Assert.True(await WaitUntil(() => !ports.IsOpen(Port)), "the discarded provider kept the port");

            await provider.ConnectAsync();

            Assert.True(ports.IsOpen(Port), "a connect that was asked for afterwards was closed by the earlier release");
        }

        [Fact]
        public void ReleasingAProviderThatWasNeverConnected_DoesNothing()
        {
            var provider = new PortHoldingProvider(new PortRegistry());

            provider.ReleaseReader();

            Assert.False(provider.IsConnected);
        }

        // ── replacing the provider of the application ─────────────────────────

        [Fact]
        public void TheProviderThatIsReplaced_LetsGoOfItsReader_AndTheNewOneDoesNot()
        {
            var old = new RecordingElatecProvider();
            var next = new RecordingElatecProvider();
            ReaderDevice current = old;

            var result = ReaderDevice.Replace(ref current, next);

            Assert.Same(next, result);
            Assert.Same(next, current);
            Assert.Equal(1, old.Releases);
            Assert.Equal(0, next.Releases);
        }

        [Fact]
        public void TheFirstProvider_ReplacesNothing()
        {
            ReaderDevice current = null!;
            var first = new RecordingElatecProvider();

            ReaderDevice.Replace(ref current, first);

            Assert.Same(first, current);
            Assert.Equal(0, first.Releases);
        }

        // ── the settings window ───────────────────────────────────────────────

        [Fact]
        public async Task TheProviderOfTheWindow_LetsGoOfTheReader_WhenTheWindowCloses()
        {
            await InSettingsWindow(ReaderTypes.Elatec, (settings, factory) =>
            {
                // No provider of the application was given, so the window makes its own.
                var viewModel = new SetupViewModel(null!, settings, new ObservableCollection<IDialogViewModel>(), null, factory.Make);

                Assert.Equal(1, factory.Made.Count);
                viewModel.Close();

                Assert.Equal(1, factory.Made[0].Releases);
                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheProviderOfTheApplication_IsNotLetGoOf_WhenTheWindowCloses()
        {
            await InSettingsWindow(ReaderTypes.Elatec, (settings, factory) =>
            {
                var application = new RecordingElatecProvider();
                var viewModel = new SetupViewModel(application, settings, new ObservableCollection<IDialogViewModel>(), null, factory.Make);

                viewModel.Close();

                Assert.Equal(0, application.Releases);
                Assert.Empty(factory.Made);
                return Task.CompletedTask;
            });
        }

        // The sequence of the report: PC/SC was the provider of the application, the window changes it to the TWN4 and connects, then saves.
        [Fact]
        public async Task ConnectingAnotherProviderInTheWindow_ThenClosing_LeavesNoPortOpen()
        {
            await InSettingsWindow(ReaderTypes.PCSC, async (settings, factory) =>
            {
                var application = new RecordingPcscProvider();
                var viewModel = new SetupViewModel(application, settings, new ObservableCollection<IDialogViewModel>(), null, factory.Make);

                viewModel.SelectedReader = ReaderTypes.Elatec;
                await viewModel.ConnectToReaderCommand.ExecuteAsync(null);

                var made = Assert.Single(factory.Made);
                Assert.True(made.IsConnected);
                Assert.Equal(0, made.Releases);

                viewModel.Close();

                Assert.Equal(1, made.Releases);
                Assert.False(made.IsConnected);
            });
        }

        [Fact]
        public async Task ConnectingTheSameProviderTwice_KeepsTheOneProviderOfTheWindow()
        {
            await InSettingsWindow(ReaderTypes.Elatec, async (settings, factory) =>
            {
                var viewModel = new SetupViewModel(null!, settings, new ObservableCollection<IDialogViewModel>(), null, factory.Make);

                await viewModel.ConnectToReaderCommand.ExecuteAsync(null);
                await viewModel.ConnectToReaderCommand.ExecuteAsync(null);
                viewModel.Close();

                var made = Assert.Single(factory.Made);
                Assert.Equal(1, made.Releases);
            });
        }

        private static async Task<bool> WaitUntil(Func<bool> condition)
        {
            for (var waited = 0; waited < 5000; waited += 10)
            {
                if (condition())
                {
                    return true;
                }

                await Task.Delay(10);
            }

            return condition();
        }

        private static async Task InSettingsWindow(ReaderTypes provider, Func<SettingsReaderWriter, ElatecFactory, Task> scenario)
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var directory = Directory.CreateTempSubdirectory("ReaderPortRelease").FullName;
                try
                {
                    using var settings = new SettingsReaderWriter(directory, loadSettings: false);
                    settings.DefaultSpecification.DefaultReaderProvider = provider;

                    await scenario(settings, new ElatecFactory());
                }
                finally
                {
                    Directory.Delete(directory, recursive: true);
                }
            });
        }

        // ── doubles ───────────────────────────────────────────────────────────

        /// <summary>Which COM ports are open: a port can be open once, as with the real one.</summary>
        private sealed class PortRegistry
        {
            private readonly HashSet<string> open = new HashSet<string>();

            /// <summary>Gets or sets a task that a connect waits for after it has opened the port: the connect is then under way.</summary>
            public Task? Gate { get; set; }

            public bool IsOpen(string port)
            {
                lock (open)
                {
                    return open.Contains(port);
                }
            }

            public void Open(string port)
            {
                lock (open)
                {
                    if (!open.Add(port))
                    {
                        throw new UnauthorizedAccessException("Access to the port is denied.");
                    }
                }
            }

            public void Close(string port)
            {
                lock (open)
                {
                    open.Remove(port);
                }
            }
        }

        /// <summary>A serial port that only one transport can have open, whatever the reader says to it afterwards.</summary>
        private sealed class ExclusiveTransport : IReaderTransport, IDisposable
        {
            private readonly PortRegistry ports;
            private bool opened;

            public ExclusiveTransport(PortRegistry ports, string portName)
            {
                this.ports = ports;
                PortName = portName;
            }

            public string PortName { get; }

            public int ReadTimeout { get; set; }

            public int WriteTimeout { get; set; }

            public bool IsOpen => opened;

            public event EventHandler<Exception>? ErrorReceived;

            /// <summary>Gets what was written to the reader.</summary>
            public List<string> Written { get; } = new List<string>();

            /// <summary>Gets how often the buffers were discarded.</summary>
            public int Discards { get; private set; }

            public async Task ConnectAsync()
            {
                ports.Open(PortName);
                opened = true;

                if (ports.Gate != null)
                {
                    await ports.Gate;
                }
            }

            public Task DisconnectAsync()
            {
                CloseIfOpen();

                return Task.CompletedTask;
            }

            public Task<string> ReadLineAsync()
            {
                var failure = new TimeoutException("The reader does not answer.");
                ErrorReceived?.Invoke(this, failure);

                throw failure;
            }

            public Task WriteLineAsync(string value)
            {
                Written.Add(value);

                return Task.CompletedTask;
            }

            public void DiscardInBuffer() => Discards++;

            public void DiscardOutBuffer() => Discards++;

            public void Dispose() => CloseIfOpen();

            private void CloseIfOpen()
            {
                if (opened)
                {
                    opened = false;
                    ports.Close(PortName);
                }
            }
        }

        /// <summary>An Elatec provider whose SDK device is made fresh on every connect, as the real one is, over a port that can be open once.</summary>
        private sealed class PortHoldingProvider : ElatecNetProvider
        {
            private readonly PortRegistry ports;

            public PortHoldingProvider(PortRegistry ports) => this.ports = ports;

            /// <summary>Gets or sets what runs when the readers are looked for, before a device is made: a test can stop a connect there.</summary>
            public Action? OnEnumerate { get; set; }

            protected override IEnumerable<TWN4ReaderDevice> EnumerateReaders()
            {
                OnEnumerate?.Invoke();

                return new[] { new TWN4ReaderDevice(Port, name => new ExclusiveTransport(ports, name)) };
            }

            /// <summary>Takes the lock that every operation on the reader takes: an operation is under way.</summary>
            public Task StartAnOperationAsync() => ClassicGate.WaitAsync();

            /// <summary>Lets go of that lock: the operation is done.</summary>
            public void EndTheOperation() => ClassicGate.Release();
        }

        /// <summary>An Elatec provider that counts how often its reader was let go of, and is "connected" when connect succeeded.</summary>
        private class RecordingElatecProvider : ElatecNetProvider
        {
            private bool connected;

            public int Releases { get; private set; }

            public override bool IsConnected => connected;

            public override Task<ERROR> ConnectAsync()
            {
                connected = true;

                return Task.FromResult(ERROR.NoError);
            }

            public override Task<ERROR> ReadChipPublic() => Task.FromResult(ERROR.NoError);

            public override void ReleaseReader()
            {
                Releases++;
                connected = false;
            }
        }

        /// <summary>Makes the Elatec providers of the window and remembers them.</summary>
        private sealed class ElatecFactory
        {
            public List<RecordingElatecProvider> Made { get; } = new List<RecordingElatecProvider>();

            public ElatecNetProvider Make()
            {
                var provider = new RecordingElatecProvider();
                Made.Add(provider);

                return provider;
            }
        }

        /// <summary>The provider of the application when it is a PC/SC reader: it reads nothing and holds no port.</summary>
        private sealed class RecordingPcscProvider : LibLogicalAccessProvider
        {
            public override Task<ERROR> ReadChipPublic() => Task.FromResult(ERROR.NoError);
        }
    }
}
