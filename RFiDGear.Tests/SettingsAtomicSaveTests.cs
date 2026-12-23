using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.Models;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The settings file is saved in one step: a reader never finds half of it. Before, the file was truncated and then written, and the
    /// reader monitor, the task dialogs and the main window (which all read and save the settings) logged "Failed to read settings"
    /// whenever a read fell into that window.
    /// </summary>
    public class SettingsAtomicSaveTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", Guid.NewGuid().ToString("N"));

        public SettingsAtomicSaveTests()
        {
            Directory.CreateDirectory(folder);
        }

        public void Dispose()
        {
            Directory.Delete(folder, recursive: true);
        }

        private string SettingsPath => Path.Combine(folder, "settings.xml");

        private static DefaultSpecification SpecificationWithLanguage(string language)
        {
            var specification = new DefaultSpecification(true);
            specification.DefaultLanguage = language;

            return specification;
        }

        [Fact]
        public void ASave_LeavesOnlyTheSettingsFile_AndReplacesWhatWasThere()
        {
            using var writer = new SettingsReaderWriter(folder, loadSettings: false);

            writer.SaveSettings(SpecificationWithLanguage("english"), SettingsPath);
            writer.SaveSettings(SpecificationWithLanguage("german"), SettingsPath);

            Assert.Equal(new[] { "settings.xml" }, Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
            using var reader = new SettingsReaderWriter(folder, loadSettings: false);
            Assert.Equal("german", reader.ReadSettings(SettingsPath).DefaultLanguage);
        }

        // The reader of the application, as the monitor and the dialogs use it, while the file is saved again and again (much more often
        // than in daily use). It logs "Failed to read settings" for a file that it cannot read after its tries.
        [Fact]
        public void TheReaderOfTheApplication_FindsTheFileWhole_WhileItIsSavedAgainAndAgain()
        {
            using var logs = CapturedLogs.Install();
            using var writer = new SettingsReaderWriter(folder, loadSettings: false);
            using var reader = new SettingsReaderWriter(folder, loadSettings: false);
            writer.SaveSettings(SpecificationWithLanguage("english"), SettingsPath);
            var done = false;
            var reads = 0;

            var reading = Task.Run(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    reader.ReadSettings(SettingsPath);
                    reads++;
                }
            });

            for (var save = 0; save < 400; save++)
            {
                writer.SaveSettings(SpecificationWithLanguage(save % 2 == 0 ? "english" : "german"), SettingsPath);
                Thread.Sleep(2);
            }

            Volatile.Write(ref done, true);
            reading.GetAwaiter().GetResult();

            var failed = logs.All()
                .Select(CapturedLogs.EverythingWrittenFor)
                .Count(line => line.Contains("Failed to read settings", StringComparison.Ordinal) && line.Contains(folder, StringComparison.OrdinalIgnoreCase));
            Assert.True(reads > 0);
            Assert.True(failed == 0, $"{failed} of {reads} reads of the settings failed");
            Assert.Equal(new[] { "settings.xml" }, Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
        }

        // Loading a project cleans the folder of the settings (ProjectManager.ResetTemporaryArtifacts deletes every *.tmp file there).
        // A save stages its content in a file of its own first; if that file matched, the clean-up could take it between the write and the
        // move, and the save would fail.
        [Fact]
        public void ACleanUpOfTemporaryFiles_WhileTheSettingsAreSaved_DoesNotBreakASave()
        {
            using var writer = new SettingsReaderWriter(folder, loadSettings: false);
            writer.SaveSettings(SpecificationWithLanguage("english"), SettingsPath);
            var projects = new ProjectManager(folder);
            var done = false;
            var cleanUps = 0;

            var cleaning = Task.Run(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    projects.ResetTemporaryArtifacts();
                    cleanUps++;
                }
            });

            try
            {
                for (var save = 0; save < 600; save++)
                {
                    writer.SaveSettings(SpecificationWithLanguage(save % 2 == 0 ? "english" : "german"), SettingsPath);
                }
            }
            finally
            {
                Volatile.Write(ref done, true);
                cleaning.GetAwaiter().GetResult();
            }

            using var reader = new SettingsReaderWriter(folder, loadSettings: false);
            Assert.Contains(reader.ReadSettings(SettingsPath).DefaultLanguage, new[] { "english", "german" });
            Assert.Equal(new[] { "settings.xml" }, Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
            Assert.True(cleanUps > 0, "the clean-up never ran");
        }
        [Fact]
        public void TwoWritersAtOnce_LeaveAValidFile_AndNoTemporaryFile()
        {
            using var first = new SettingsReaderWriter(folder, loadSettings: false);
            using var second = new SettingsReaderWriter(folder, loadSettings: false);
            first.SaveSettings(SpecificationWithLanguage("english"), SettingsPath);

            Parallel.Invoke(
                () => { for (var i = 0; i < 300; i++) { first.SaveSettings(SpecificationWithLanguage("english"), SettingsPath); } },
                () => { for (var i = 0; i < 300; i++) { second.SaveSettings(SpecificationWithLanguage("german"), SettingsPath); } });

            using var reader = new SettingsReaderWriter(folder, loadSettings: false);
            Assert.Contains(reader.ReadSettings(SettingsPath).DefaultLanguage, new[] { "english", "german" });
            Assert.Equal(new[] { "settings.xml" }, Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
        }
    }
}
