#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition.Hosting;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.Editions;
using RFiDGear.Infrastructure.ExtensionPackages;
using RFiDGear.UI.MVVMDialogs.ViewModels;
using RFiDGear.View;
using RFiDGear.ViewModel;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// Uninstalling an extension that was installed for the current user from a package: the list, the mark that an uninstall puts
    /// in every version folder (nothing is deleted while the program runs, because a loaded extension has its files open), the
    /// start-up tidying that removes what was marked, the window, and the entry of the File menu.
    /// </summary>
    public sealed class ExtensionUninstallTests : IDisposable
    {
        private const string Id = "RFiDGear.Extensions.Sample";
        private const string Other = "RFiDGear.Extensions.Other";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", "ext-uninstall-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private string UserRoot => Path.Combine(_root, "user");

        private string MachineFolder => Path.Combine(_root, "machine");

        private static string Ver(int major, int minor) => new Version(major, minor, 0, 0).ToString();

        private ExtensionPackageInstaller Installer() => new ExtensionPackageInstaller(UserRoot, MachineFolder, new Version(2, 2, 0, 0), _ => null, _ => null, "x64");

        // A version of an extension, as an install leaves it: the folder with the main file in it (and one more file).
        private string MakeInstalled(string version, string id = Id)
        {
            var folder = Path.Combine(UserRoot, id, version);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, id + ".dll"), version);
            File.WriteAllText(Path.Combine(folder, "library.dll"), "library");

            return folder;
        }

        private string MakeMachineCopy(string id = Id)
        {
            Directory.CreateDirectory(MachineFolder);
            var path = Path.Combine(MachineFolder, id + ".dll");
            File.WriteAllText(path, "machine");

            return path;
        }

        private static bool IsMarked(string versionFolder) => File.Exists(Path.Combine(versionFolder, ExtensionPackageLayout.RemovedMarkerFileName));

        private static string[] Names(string folder) => Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray()!;

        // ── the list ──

        [Fact]
        public void TheList_HasTheExtensionsOfTheUser_WithTheirNewestVersion_InTheOrderOfTheirIds()
        {
            MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(1, 10));
            MakeInstalled(Ver(1, 9));
            MakeInstalled(Ver(3, 0), Other);

            var list = Installer().ListInstalled();

            Assert.Equal(new[] { Other, Id }, list.Select(item => item.Id));
            Assert.Equal(new Version(3, 0, 0, 0), list[0].Version);
            Assert.Equal(new Version(1, 10, 0, 0), list[1].Version);   // 1.10 is newer than 1.9
            Assert.All(list, item => Assert.False(item.AlsoForAllUsers));
        }

        [Fact]
        public void TheList_SaysThatACopyForAllUsersIsInstalledAsWell()
        {
            MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(1, 2), Other);
            MakeMachineCopy();

            var list = Installer().ListInstalled();

            Assert.True(list.Single(item => item.Id == Id).AlsoForAllUsers);
            Assert.False(list.Single(item => item.Id == Other).AlsoForAllUsers);
        }

        [Fact]
        public void TheList_LeavesOutWhatIsNoInstalledExtension()
        {
            Directory.CreateDirectory(Path.Combine(UserRoot, ExtensionPackageLayout.StagingFolderName, "abc"));
            File.WriteAllText(Path.Combine(UserRoot, ExtensionPackageLayout.StagingFolderName, "abc", Id + ".dll"), "x");
            MakeInstalled(Ver(1, 0), "CardCheckAssistant");                              // not named like an extension
            Directory.CreateDirectory(Path.Combine(UserRoot, Id, Ver(1, 0)));            // a folder without the extension in it
            File.WriteAllText(Path.Combine(UserRoot, Other + ".txt"), "a file, no folder");

            Assert.Empty(Installer().ListInstalled());
            Assert.Empty(new ExtensionPackageInstaller(Path.Combine(_root, "no-such-folder"), MachineFolder, new Version(2, 2, 0, 0)).ListInstalled());
        }

        // Denies the listing of a folder to everybody for the time of a test; the rule is taken away again, whatever happens.
        private sealed class DeniedListing : IDisposable
        {
            private readonly DirectoryInfo _folder;
            private readonly FileSystemAccessRule _rule = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ListDirectory, AccessControlType.Deny);

            public DeniedListing(string folder)
            {
                _folder = new DirectoryInfo(folder);
                var security = _folder.GetAccessControl();
                security.AddAccessRule(_rule);
                _folder.SetAccessControl(security);
            }

            public void Dispose()
            {
                var security = _folder.GetAccessControl();
                security.RemoveAccessRule(_rule);
                _folder.SetAccessControl(security);
            }
        }

        [Fact]
        public void AnExtensionWhoseFolderCannotBeRead_IsNotListed_ButTheOnesAfterItAre()
        {
            MakeInstalled(Ver(1, 0), "RFiDGear.Extensions.Aaa");
            MakeInstalled(Ver(2, 0), Other);

            using (new DeniedListing(Path.Combine(UserRoot, "RFiDGear.Extensions.Aaa")))
            {
                var list = Installer().ListInstalled();

                Assert.Equal(new[] { Other }, list.Select(item => item.Id));
            }

            Assert.Equal(new[] { "RFiDGear.Extensions.Aaa", Other }, Installer().ListInstalled().Select(item => item.Id));
        }

        [Fact]
        public void AFolderWhoseNameIsNoVersion_IsListed_WithoutAVersion()
        {
            var folder = Path.Combine(UserRoot, Id, "not-a-version");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, Id + ".dll"), "x");

            var item = Assert.Single(Installer().ListInstalled());

            Assert.Equal(Id, item.Id);
            Assert.Null(item.Version);
        }

        // ── the uninstall ──

        [Fact]
        public void AnUninstall_MarksEveryVersionFolder_AndDeletesNothing()
        {
            var one = MakeInstalled(Ver(1, 1));
            var two = MakeInstalled(Ver(1, 2));
            var untouched = MakeInstalled(Ver(1, 0), Other);

            var result = Installer().Uninstall(Id);

            Assert.Equal(ExtensionRemoval.Marked, result);
            Assert.True(IsMarked(one));
            Assert.True(IsMarked(two));
            Assert.False(IsMarked(untouched));

            // The extension is loaded now and works until the next start: not a file of it is gone.
            Assert.True(File.Exists(Path.Combine(one, Id + ".dll")));
            Assert.True(File.Exists(Path.Combine(one, "library.dll")));
            Assert.True(File.Exists(Path.Combine(two, Id + ".dll")));
            Assert.True(File.Exists(Path.Combine(untouched, Other + ".dll")));
        }

        [Fact]
        public void AnExtensionThatWasUninstalled_IsNoLongerListed_AndASecondUninstallFindsNothingToDo()
        {
            MakeInstalled(Ver(1, 1));
            MakeInstalled(Ver(2, 0), Other);

            Assert.Equal(ExtensionRemoval.Marked, Installer().Uninstall(Id));

            Assert.Equal(new[] { Other }, Installer().ListInstalled().Select(item => item.Id));
            Assert.Equal(ExtensionRemoval.Marked, Installer().Uninstall(Id));   // marking again changes nothing and is no error
            Assert.Equal(new[] { Other }, Installer().ListInstalled().Select(item => item.Id));
        }

        [Fact]
        public void AnUninstall_OfAnExtensionThatIsNotInstalled_ChangesNothing()
        {
            var installed = MakeInstalled(Ver(1, 1), Other);

            Assert.Equal(ExtensionRemoval.NotInstalled, Installer().Uninstall(Id));
            Assert.False(IsMarked(installed));
            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("..")]
        [InlineData("..\\user")]
        [InlineData("RFiDGear.Extensions.Sample\\1.1.0.0")]
        [InlineData("RFiDGear.Extensions.Sample/1.1.0.0")]
        [InlineData("RFiDGear.Extensions.Sample\\..\\CardCheckAssistant")]
        [InlineData("RFiDGear.Extensions.Sample/../CardCheckAssistant")]
        [InlineData("CardCheckAssistant")]
        [InlineData("_staging")]
        public void AnId_ThatIsNoNameOfAnExtensionFolder_IsRefused_AndNothingIsMarked(string id)
        {
            var installed = MakeInstalled(Ver(1, 1));
            MakeInstalled(Ver(1, 0), "CardCheckAssistant");
            File.WriteAllText(Path.Combine(_root, "outside.txt"), "keep");

            Assert.Equal(ExtensionRemoval.NotInstalled, Installer().Uninstall(id));

            Assert.False(IsMarked(installed));
            Assert.False(IsMarked(Path.Combine(UserRoot, "CardCheckAssistant", Ver(1, 0))));
            Assert.Empty(Directory.EnumerateFiles(_root, ExtensionPackageLayout.RemovedMarkerFileName, SearchOption.AllDirectories));
        }

        [Fact]
        public void AnIdThatIsNull_IsRefusedToo()
        {
            MakeInstalled(Ver(1, 1));

            Assert.Equal(ExtensionRemoval.NotInstalled, Installer().Uninstall(null!));
        }

        [Fact]
        public void AnUninstall_ThatCannotMarkAVersionFolder_SaysSo_AndTheOtherVersionsAreMarkedAnyway()
        {
            var good = MakeInstalled(Ver(1, 1));
            var bad = MakeInstalled(Ver(1, 2));
            Directory.CreateDirectory(Path.Combine(bad, ExtensionPackageLayout.RemovedMarkerFileName));   // a folder where the mark goes

            var result = Installer().Uninstall(Id);

            Assert.Equal(ExtensionRemoval.Partly, result);
            Assert.True(IsMarked(good));
            Assert.False(IsMarked(bad));
        }

        [Fact]
        public void AnUninstall_ThatCannotMarkAnyVersionFolder_ChangesNothing()
        {
            var only = MakeInstalled(Ver(1, 2));
            Directory.CreateDirectory(Path.Combine(only, ExtensionPackageLayout.RemovedMarkerFileName));

            Assert.Equal(ExtensionRemoval.CannotWrite, Installer().Uninstall(Id));
            Assert.Equal(new[] { Id }, Installer().ListInstalled().Select(item => item.Id));
        }

        // ── links ──

        // A junction needs no privilege (a symbolic link does); mklink makes it.
        private static void MakeJunction(string link, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = System.Diagnostics.Process.Start(info)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0 && Directory.Exists(link), "the test could not make a junction");
        }

        // What lies outside the root of the installed extensions, with a file that must never be touched.
        private string Outside()
        {
            var outside = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, Id + ".dll"), "not ours");
            File.WriteAllText(Path.Combine(outside, "precious.txt"), "not ours");

            return outside;
        }

        private static void AssertUntouched(string outside)
        {
            Assert.Equal("not ours", File.ReadAllText(Path.Combine(outside, Id + ".dll")));
            Assert.Equal("not ours", File.ReadAllText(Path.Combine(outside, "precious.txt")));
        }

        [Fact]
        public void AVersionFolderThatIsALink_IsNeverMarked_AndNothingBehindItIsWritten()
        {
            var outside = Outside();
            var link = Path.Combine(UserRoot, Id, Ver(1, 1));
            MakeJunction(link, outside);

            try
            {
                Assert.Equal(ExtensionRemoval.CannotWrite, Installer().Uninstall(Id));

                Assert.False(File.Exists(Path.Combine(outside, ExtensionPackageLayout.RemovedMarkerFileName)));
                AssertUntouched(outside);
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Fact]
        public void AnExtensionFolderThatIsALink_IsNeverMarked_AndNothingBehindItIsWritten()
        {
            var outside = Outside();
            Directory.CreateDirectory(Path.Combine(outside, Ver(1, 1)));
            File.WriteAllText(Path.Combine(outside, Ver(1, 1), Id + ".dll"), "not ours");
            var link = Path.Combine(UserRoot, Id);
            MakeJunction(link, outside);

            try
            {
                Assert.Equal(ExtensionRemoval.CannotWrite, Installer().Uninstall(Id));

                Assert.False(File.Exists(Path.Combine(outside, Ver(1, 1), ExtensionPackageLayout.RemovedMarkerFileName)));
                AssertUntouched(outside);
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Fact]
        public void AtTheNextStart_AMarkedVersionFolderThatIsALink_IsLeftAlone_AndNothingBehindItIsDeleted()
        {
            var outside = Outside();
            File.WriteAllText(Path.Combine(outside, ExtensionPackageLayout.RemovedMarkerFileName), string.Empty);   // it looks marked through the link
            var link = Path.Combine(UserRoot, Id, Ver(1, 1));
            MakeJunction(link, outside);

            try
            {
                ExtensionPackageInstaller.Tidy(UserRoot);

                Assert.True(Directory.Exists(link));
                AssertUntouched(outside);
                Assert.True(File.Exists(Path.Combine(outside, ExtensionPackageLayout.RemovedMarkerFileName)));
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Fact]
        public void AtTheNextStart_AMarkedExtensionFolderThatIsALink_IsLeftAlone()
        {
            var outside = Outside();
            Directory.CreateDirectory(Path.Combine(outside, Ver(1, 1)));
            File.WriteAllText(Path.Combine(outside, Ver(1, 1), Id + ".dll"), "not ours");
            File.WriteAllText(Path.Combine(outside, Ver(1, 1), ExtensionPackageLayout.RemovedMarkerFileName), string.Empty);
            var link = Path.Combine(UserRoot, Id);
            MakeJunction(link, outside);

            try
            {
                ExtensionPackageInstaller.Tidy(UserRoot);

                Assert.Equal("not ours", File.ReadAllText(Path.Combine(outside, Ver(1, 1), Id + ".dll")));
                AssertUntouched(outside);
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Fact]
        public void AtTheNextStart_ALinkInsideAMarkedFolder_IsTakenAwayItself_AndWhatItPointsToStays()
        {
            var outside = Outside();
            var folder = MakeInstalled(Ver(1, 1));
            Installer().Uninstall(Id);
            MakeJunction(Path.Combine(folder, "linked"), outside);

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
            AssertUntouched(outside);
        }
        // ── which copy is used ──

        [Fact]
        public void WhenEveryVersionIsMarked_TheCopyForAllUsersIsTheOneThatIsUsedAgain()
        {
            var machine = MakeMachineCopy();
            MakeInstalled(Ver(1, 5));
            MakeInstalled(Ver(1, 4));

            // Before the uninstall the copy of the user is the newer one and is chosen.
            Version FileVersion(string path) => path.StartsWith(UserRoot, StringComparison.OrdinalIgnoreCase) ? new Version(1, 5) : new Version(1, 0);
            var before = Assert.Single(ExtensionSelector.Select(new[] { machine }, UserRoot, FileVersion));
            Assert.True(before.Candidates[0].IsUserInstalled);

            Installer().Uninstall(Id);

            // Afterwards no version of the user is a candidate, however new its files are.
            var after = Assert.Single(ExtensionSelector.Select(new[] { machine }, UserRoot, _ => new Version(9, 0)));
            Assert.Equal(machine, Assert.Single(after.Candidates).AssemblyPath);
        }

        [Fact]
        public void AnExtensionThatWasUninstalled_IsNotSelectedAtAll_WithoutAMachineWideCopy()
        {
            MakeInstalled(Ver(1, 5));
            Installer().Uninstall(Id);

            Assert.Empty(ExtensionSelector.Select(Array.Empty<string>(), UserRoot, _ => new Version(1, 5)));
        }

        [Fact]
        public void ANewerVersionThatWasInstalledAfterTheUninstall_IsTheOneThatIsUsed_AndTheMarkedOneIsNot()
        {
            MakeInstalled(Ver(1, 5));
            Installer().Uninstall(Id);
            var newer = MakeInstalled(Ver(1, 6));

            var selected = Assert.Single(ExtensionSelector.Select(Array.Empty<string>(), UserRoot, _ => new Version(1, 6)));

            Assert.Equal(Path.Combine(newer, Id + ".dll"), Assert.Single(selected.Candidates).AssemblyPath);
            Assert.Equal(new[] { Id }, Installer().ListInstalled().Select(item => item.Id));
            Assert.Equal(new Version(1, 6, 0, 0), Installer().ListInstalled().Single().Version);
        }

        // ── the start ──

        [Fact]
        public void AtTheNextStart_WhatWasMarked_IsRemoved_WithTheFolderOfTheExtension_AndNothingElse()
        {
            MakeInstalled(Ver(1, 1));
            MakeInstalled(Ver(1, 2));
            var other = MakeInstalled(Ver(1, 0), Other);
            var notAnExtension = MakeInstalled(Ver(1, 0), "CardCheckAssistant");
            Installer().Uninstall(Id);

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
            Assert.True(File.Exists(Path.Combine(other, Other + ".dll")));
            Assert.True(File.Exists(Path.Combine(notAnExtension, "CardCheckAssistant.dll")));
            Assert.Equal(new[] { Other }, Installer().ListInstalled().Select(item => item.Id));
        }

        [Fact]
        public void AtTheNextStart_AVersionThatWasInstalledAfterTheUninstall_Stays_AndTheMarkedOneGoes()
        {
            var marked = MakeInstalled(Ver(1, 5));
            Installer().Uninstall(Id);
            var newer = MakeInstalled(Ver(1, 6));

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.False(Directory.Exists(marked));
            Assert.True(File.Exists(Path.Combine(newer, Id + ".dll")));
            Assert.Equal(new[] { Ver(1, 6) }, Names(Path.Combine(UserRoot, Id)));
        }

        [Fact]
        public void AtTheNextStart_AMarkedVersionDoesNotCountForTheVersionsThatAreKept()
        {
            // 1.1 to 1.4 are installed and 1.4 was marked: the two newest of what is left stay, as they would without it.
            foreach (var version in new[] { Ver(1, 1), Ver(1, 2), Ver(1, 3), Ver(1, 4) })
            {
                MakeInstalled(version);
            }

            File.WriteAllText(Path.Combine(UserRoot, Id, Ver(1, 4), ExtensionPackageLayout.RemovedMarkerFileName), string.Empty);

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.Equal(new[] { Ver(1, 2), Ver(1, 3) }, Names(Path.Combine(UserRoot, Id)));
        }

        [Fact]
        public void AtTheNextStart_AMarkedVersionThatCannotBeRemoved_DoesNotPushAVersionThatWorksOut()
        {
            // 1.4 was marked and has a file that is open; 1.1 to 1.3 work. The two newest that are not marked stay: 1.2 and 1.3.
            foreach (var version in new[] { Ver(1, 1), Ver(1, 2), Ver(1, 3) })
            {
                MakeInstalled(version);
            }

            var locked = MakeInstalled(Ver(1, 4));
            File.WriteAllText(Path.Combine(locked, ExtensionPackageLayout.RemovedMarkerFileName), string.Empty);

            using (new FileStream(Path.Combine(locked, "library.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ExtensionPackageInstaller.Tidy(UserRoot);
            }

            Assert.Equal(new[] { Ver(1, 2), Ver(1, 3), Ver(1, 4) }, Names(Path.Combine(UserRoot, Id)));
            Assert.True(IsMarked(locked));
        }
        [Fact]
        public void AtTheNextStart_WhenTheEmptyFolderCannotBeRemoved_TheMarkComesBack_AndTheNextStartTriesAgain()
        {
            var folder = MakeInstalled(Ver(1, 1));
            Installer().Uninstall(Id);
            var info = new DirectoryInfo(folder);

            // A read-only folder cannot be removed, but the files in it can be deleted.
            info.Attributes |= FileAttributes.ReadOnly;

            try
            {
                ExtensionPackageInstaller.Tidy(UserRoot);

                Assert.True(Directory.Exists(folder));
                Assert.True(IsMarked(folder));
                Assert.Equal(new[] { ExtensionPackageLayout.RemovedMarkerFileName }, Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToArray());
                Assert.Empty(Installer().ListInstalled());
            }
            finally
            {
                info.Attributes &= ~FileAttributes.ReadOnly;
            }

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
        }
        [Fact]
        public void AtTheNextStart_AFileThatIsOpen_StaysWithTheMark_AndTheNextStartTriesAgain()
        {
            var folder = MakeInstalled(Ver(1, 1));
            Installer().Uninstall(Id);

            using (new FileStream(Path.Combine(folder, "library.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ExtensionPackageInstaller.Tidy(UserRoot);

                // What could be deleted is gone; the folder is not taken for an extension that works, and it still says that it goes.
                Assert.True(Directory.Exists(folder));
                Assert.True(IsMarked(folder));
                Assert.False(File.Exists(Path.Combine(folder, Id + ".dll")));
                Assert.True(File.Exists(Path.Combine(folder, "library.dll")));
                Assert.Empty(Installer().ListInstalled());
                Assert.Empty(ExtensionSelector.Select(Array.Empty<string>(), UserRoot, _ => new Version(1, 1)));
            }

            ExtensionPackageInstaller.Tidy(UserRoot);

            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
        }

        [Fact]
        public void AtTheNextStart_TheExtensionIsNotLoaded_AndItsFolderIsGone_ByTheHostThatLoadsExtensions()
        {
            var machine = MakeMachineCopy(Other);
            MakeInstalled(Ver(9, 0));
            Installer().Uninstall(Id);
            var tried = new List<string>();

            using (var helper = new MefHelper(
                MachineFolder,
                typeof(IRFiDGearExtensionHost).Assembly,
                path =>
                {
                    tried.Add(path);
                    return new TypeCatalog();
                },
                UserRoot))
            {
                helper.Compose();

                Assert.Equal(new[] { machine }, tried);
                Assert.Null(helper.FindExtensionAssembly(Id));
            }

            Assert.False(Directory.Exists(Path.Combine(UserRoot, Id)));
        }

        // ── the window ──

        // The texts as the resources have them: the question takes three values, the messages one, the rest none.
        private static string Text(string key) => key switch
        {
            "messageUninstallExtensionConfirm" => "[" + key + "] {0}|{1}|{2}",
            "messageUninstallExtensionPending" or "messageUninstallExtensionFailed" or "messageUninstallExtensionGone" => "[" + key + "] {0}",
            _ => "[" + key + "]",
        };

        private sealed class Dialogs : IExtensionUninstallDialogs
        {
            public bool Answer { get; set; } = true;

            public List<string> Questions { get; } = new List<string>();

            public List<(string Text, bool IsError)> Messages { get; } = new List<(string Text, bool IsError)>();

            public bool Confirm(string text)
            {
                Questions.Add(text);

                return Answer;
            }

            public void Inform(string text, bool isError) => Messages.Add((text, isError));
        }

        private ExtensionUninstallViewModel ViewModel(Dialogs dialogs) => new ExtensionUninstallViewModel(Installer(), dialogs, Text);

        [Fact]
        public void TheRows_ShowTheIdAndTheVersion_AndWhatBecomesOfACopyForAllUsers()
        {
            MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(3, 0), Other);
            MakeMachineCopy();

            var viewModel = ViewModel(new Dialogs());

            Assert.Equal(new[] { Other + " 3.0.0.0", Id + " 1.2.0.0" }, viewModel.Rows.Select(row => row.Title));
            Assert.True(viewModel.HasRows);
            Assert.False(viewModel.ShowNoneText);
            Assert.False(viewModel.Rows[0].HasNote);
            Assert.True(viewModel.Rows[1].HasNote);
            Assert.Equal(Text("textUninstallExtensionAlsoAllUsers"), viewModel.Rows[1].Note);
            Assert.All(viewModel.Rows, row => Assert.True(row.CanUninstall));
            Assert.False(viewModel.RestartNeeded);
        }

        [Fact]
        public void WithoutExtensions_TheWindowSaysSo()
        {
            var viewModel = ViewModel(new Dialogs());

            Assert.Empty(viewModel.Rows);
            Assert.False(viewModel.HasRows);
            Assert.True(viewModel.ShowNoneText);
            Assert.False(viewModel.RestartNeeded);
        }

        [Fact]
        public void TheButton_AsksFirst_AndWhenThePersonDeclines_NothingIsMarked_AndNothingIsSaid()
        {
            var folder = MakeInstalled(Ver(1, 2));
            var dialogs = new Dialogs { Answer = false };
            var viewModel = ViewModel(dialogs);

            viewModel.Rows[0].UninstallCommand.Execute(null);

            var question = Assert.Single(dialogs.Questions);
            Assert.Contains(Id, question, StringComparison.Ordinal);
            Assert.Contains(Ver(1, 2), question, StringComparison.Ordinal);
            Assert.False(IsMarked(folder));
            Assert.Empty(dialogs.Messages);
            Assert.False(viewModel.RestartNeeded);
            Assert.False(viewModel.Rows[0].IsPending);
            Assert.True(viewModel.Rows[0].UninstallCommand.CanExecute(null));
        }

        [Fact]
        public void TheButton_MarksTheExtension_TellsThatItGoesAtTheNextStart_AndCannotBePressedAgain()
        {
            var folder = MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(1, 0), Other);
            var dialogs = new Dialogs();
            var viewModel = ViewModel(dialogs);
            var row = viewModel.Rows.Single(candidate => candidate.Extension.Id == Id);

            row.UninstallCommand.Execute(null);

            Assert.True(IsMarked(folder));
            Assert.True(row.IsPending);
            Assert.False(row.CanUninstall);
            Assert.False(row.UninstallCommand.CanExecute(null));
            Assert.True(viewModel.RestartNeeded);
            var message = Assert.Single(dialogs.Messages);
            Assert.False(message.IsError);
            Assert.Contains("messageUninstallExtensionPending", message.Text, StringComparison.Ordinal);
            Assert.Contains(Id, message.Text, StringComparison.Ordinal);

            // The other extension is not touched.
            var other = viewModel.Rows.Single(candidate => candidate.Extension.Id == Other);
            Assert.False(other.IsPending);
            Assert.True(other.UninstallCommand.CanExecute(null));
            Assert.False(IsMarked(Path.Combine(UserRoot, Other, Ver(1, 0))));
        }

        [Fact]
        public void AfterTheList_IsReadAgain_AnExtensionThatWasMarked_IsStillShown_AsOneThatGoes()
        {
            MakeInstalled(Ver(1, 2));
            var viewModel = ViewModel(new Dialogs());
            viewModel.Rows[0].UninstallCommand.Execute(null);

            viewModel.Refresh();

            var row = Assert.Single(viewModel.Rows);
            Assert.Equal(Id, row.Extension.Id);
            Assert.True(row.IsPending);
            Assert.False(row.CanUninstall);
            Assert.True(viewModel.RestartNeeded);
        }

        [Fact]
        public void WhenTheMarkCannotBeWritten_ThePersonIsToldItIsAnError_AndTheExtensionStaysAsItWas()
        {
            var folder = MakeInstalled(Ver(1, 2));
            Directory.CreateDirectory(Path.Combine(folder, ExtensionPackageLayout.RemovedMarkerFileName));
            var dialogs = new Dialogs();
            var viewModel = ViewModel(dialogs);

            viewModel.Rows[0].UninstallCommand.Execute(null);

            var message = Assert.Single(dialogs.Messages);
            Assert.True(message.IsError);
            Assert.Contains("messageUninstallExtensionFailed", message.Text, StringComparison.Ordinal);
            Assert.False(viewModel.Rows[0].IsPending);
            Assert.True(viewModel.Rows[0].UninstallCommand.CanExecute(null));
            Assert.False(viewModel.RestartNeeded);
        }

        [Fact]
        public void WhenOnlyOneVersionCouldBeMarked_ThePersonIsToldThatTheRestStays_AndTheListShowsWhatIsLeft()
        {
            var newest = MakeInstalled(Ver(1, 2));
            var older = MakeInstalled(Ver(1, 1));
            Directory.CreateDirectory(Path.Combine(older, ExtensionPackageLayout.RemovedMarkerFileName));   // this one cannot be marked
            var dialogs = new Dialogs();
            var viewModel = ViewModel(dialogs);
            Assert.Equal(new Version(1, 2, 0, 0), viewModel.Rows[0].Extension.Version);

            viewModel.Rows[0].UninstallCommand.Execute(null);

            // The newest version is marked and goes at the next start, so the extension that is left is the older one.
            Assert.True(IsMarked(newest));
            var message = Assert.Single(dialogs.Messages);
            Assert.True(message.IsError);
            Assert.Contains("messageUninstallExtensionPartly", message.Text, StringComparison.Ordinal);
            Assert.True(viewModel.RestartNeeded);
            var row = Assert.Single(viewModel.Rows);
            Assert.Equal(new Version(1, 1, 0, 0), row.Extension.Version);
            Assert.False(row.IsPending);
            Assert.True(row.UninstallCommand.CanExecute(null));
        }

        [Fact]
        public void WhenTheExtensionIsGoneMeanwhile_ThePersonIsTold_AndTheListIsReadAgain()
        {
            var folder = MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(1, 0), Other);
            var dialogs = new Dialogs();
            var viewModel = ViewModel(dialogs);
            Directory.Delete(Path.Combine(UserRoot, Id), recursive: true);

            viewModel.Rows.Single(row => row.Extension.Id == Id).UninstallCommand.Execute(null);

            var message = Assert.Single(dialogs.Messages);
            Assert.False(message.IsError);
            Assert.Contains("messageUninstallExtensionGone", message.Text, StringComparison.Ordinal);
            Assert.Equal(new[] { Other }, viewModel.Rows.Select(row => row.Extension.Id));
            Assert.False(viewModel.RestartNeeded);
            Assert.False(Directory.Exists(folder));
        }

        [Fact]
        public void TheQuestion_NamesACopyForAllUsersThatStays()
        {
            MakeInstalled(Ver(1, 2));
            MakeMachineCopy();
            var dialogs = new Dialogs { Answer = false };

            ViewModel(dialogs).Rows[0].UninstallCommand.Execute(null);

            Assert.Contains("textUninstallExtensionAlsoAllUsers", Assert.Single(dialogs.Questions), StringComparison.Ordinal);
        }

        [Fact]
        public void TheCloseButton_AsksTheWindowToClose()
        {
            var viewModel = ViewModel(new Dialogs());
            var closed = 0;
            viewModel.CloseRequested += (_, _) => closed++;

            viewModel.CloseCommand.Execute(null);

            Assert.Equal(1, closed);
        }

        [Fact]
        public void TheTextsOfTheWindow_AreTheOnesOfTheResources()
        {
            var viewModel = ViewModel(new Dialogs());

            Assert.Equal(Text("windowTitleUninstallExtension"), viewModel.Title);
            Assert.Equal(Text("labelUninstallExtensionIntro"), viewModel.IntroText);
            Assert.Equal(Text("labelUninstallExtensionNone"), viewModel.NoneText);
            Assert.Equal(Text("labelUninstallExtensionAllUsers"), viewModel.AllUsersText);
            Assert.Equal(Text("buttonContentUninstallExtensionClose"), viewModel.CloseText);
        }

        // ── the window on a screen ──

        private static async Task Flush()
        {
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        }

        private static List<T> All<T>(DependencyObject root)
            where T : DependencyObject
        {
            var found = new List<T>();

            void Walk(DependencyObject parent)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);

                    if (child is T match)
                    {
                        found.Add(match);
                    }

                    Walk(child);
                }
            }

            Walk(root);

            return found;
        }

        // A window that is shown without being activated or listed in the task bar, and closed whatever the test does.
        private static async Task WithWindow(ExtensionUninstallViewModel viewModel, Func<ExtensionUninstallView, Task> test)
        {
            var window = new ExtensionUninstallView(viewModel)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
            };

            try
            {
                window.Show();
                await Flush();
                await test(window);
            }
            finally
            {
                window.Close();
            }
        }

        private static bool Shown(FrameworkElement element) => element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0;

        [Fact]
        public async Task TheWindow_ListsEveryExtension_WithAButtonThatNamesIt_AndFitsItsWidth()
        {
            MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(3, 0), Other);
            MakeMachineCopy();

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await WithWindow(ViewModel(new Dialogs()), window =>
                {
                    var buttons = All<Button>(window).Where(button => button.Name == "UninstallButton").ToList();
                    var titles = All<TextBlock>(window).Where(text => text.Name == "TitleText").Select(text => text.Text).ToList();

                    Assert.Equal(2, buttons.Count);
                    Assert.All(buttons, button => Assert.True(Shown(button), "a button of the list is not shown"));
                    Assert.Equal(new[] { Other + " 3.0.0.0", Id + " 1.2.0.0" }, titles);
                    Assert.Contains(Id, AutomationProperties.GetName(buttons[1]), StringComparison.Ordinal);
                    Assert.Contains(Other, AutomationProperties.GetName(buttons[0]), StringComparison.Ordinal);

                    // The note of the extension that has a copy for all users is shown, the other one has none.
                    var notes = All<TextBlock>(window).Where(text => text.Name == "NoteText").ToList();
                    Assert.Equal(new[] { false, true }, notes.Select(Shown));

                    Assert.False(Shown(Assert.IsType<TextBlock>(window.FindName("NoneText"))));
                    Assert.All(buttons, button => Assert.True(button.TransformToAncestor(window).Transform(new Point(button.ActualWidth, 0)).X <= window.ActualWidth, "a button reaches out of the window"));

                    return Task.CompletedTask;
                });
            });
        }

        [Fact]
        public async Task AVeryLongId_IsCutWithAnEllipsis_AndTheButtonStaysInTheWindow()
        {
            var longId = "RFiDGear.Extensions." + new string('X', 120);
            MakeInstalled(Ver(1, 0), longId);
            MakeInstalled(Ver(2, 0), Other);

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await WithWindow(ViewModel(new Dialogs()), window =>
                {
                    var buttons = All<Button>(window).Where(button => button.Name == "UninstallButton").ToList();

                    Assert.Equal(2, buttons.Count);
                    Assert.All(buttons, button =>
                    {
                        Assert.True(Shown(button), "a button of the list is not shown");
                        Assert.True(button.TransformToAncestor(window).Transform(new Point(button.ActualWidth, 0)).X <= window.ActualWidth, "a button reaches out of the window");
                    });

                    var title = All<TextBlock>(window).Single(text => text.Name == "TitleText" && text.Text.StartsWith(longId, StringComparison.Ordinal));
                    Assert.True(title.ActualWidth < window.ActualWidth, "the title is wider than the window");

                    return Task.CompletedTask;
                });
            });
        }
        [Fact]
        public async Task TheWindow_WithoutExtensions_ShowsTheTextThatSaysSo_AndNoButton()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await WithWindow(ViewModel(new Dialogs()), window =>
                {
                    Assert.True(Shown(Assert.IsType<TextBlock>(window.FindName("NoneText"))));
                    Assert.Empty(All<Button>(window).Where(button => button.Name == "UninstallButton"));
                    Assert.True(Shown(Assert.IsType<TextBlock>(window.FindName("AllUsersText"))));

                    return Task.CompletedTask;
                });
            });
        }

        [Fact]
        public async Task TheButtonOfAnExtensionThatWasUninstalled_GivesWayToTheTextThatItGoesAtTheNextStart()
        {
            MakeInstalled(Ver(1, 2));
            MakeInstalled(Ver(3, 0), Other);

            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                await WithWindow(ViewModel(new Dialogs()), async window =>
                {
                    var first = All<Button>(window).First(button => button.Name == "UninstallButton");
                    first.Command.Execute(null);
                    await Flush();

                    var buttons = All<Button>(window).Where(button => button.Name == "UninstallButton").ToList();
                    var pending = All<TextBlock>(window).Where(text => text.Name == "PendingText").ToList();

                    Assert.Equal(new[] { false, true }, buttons.Select(Shown));
                    Assert.Equal(new[] { true, false }, pending.Select(Shown));
                    Assert.Equal(Text("textUninstallExtensionPending"), pending[0].Text);
                });
            });
        }

        [Fact]
        public async Task TheCloseButton_ClosesTheWindow()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var viewModel = ViewModel(new Dialogs());
                var window = new ExtensionUninstallView(viewModel) { ShowActivated = false, ShowInTaskbar = false };
                var closed = false;
                window.Closed += (_, _) => closed = true;

                window.Show();
                await Flush();
                viewModel.CloseCommand.Execute(null);
                await Flush();

                Assert.True(closed);
            });
        }

        // ── the menu and the command of the main window ──

        private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        private static IEnumerable<XElement> FileMenu()
        {
            var document = XDocument.Load(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "Views", "MainWindow.xaml"));
            var file = document.Descendants(Presentation + "MenuItem")
                .Single(item => ((string?)item.Attribute("Header") ?? string.Empty).Contains("'menuItemFileHeader'", StringComparison.Ordinal));

            return file.Elements().ToList();
        }

        [Fact]
        public void TheFileMenu_HasTheUninstallEntry_RightAfterTheInstallEntry_AndHidesItWhereTheInstallIsHidden()
        {
            var entries = FileMenu().ToList();
            var install = entries.FindIndex(item => ((string?)item.Attribute("Command") ?? string.Empty).Contains("InstallExtensionCommand", StringComparison.Ordinal));

            Assert.True(install >= 0, "the entry that installs an extension is not in the File menu");
            var uninstall = entries[install + 1];
            Assert.Equal("MenuItem", uninstall.Name.LocalName);
            Assert.Contains("UninstallExtensionCommand", (string?)uninstall.Attribute("Command"), StringComparison.Ordinal);
            Assert.Contains("'menuItemUninstallExtension'", (string?)uninstall.Attribute("Header"), StringComparison.Ordinal);
            Assert.Equal((string?)entries[install].Attribute("Visibility"), (string?)uninstall.Attribute("Visibility"));
            Assert.Contains("IsExtensionInstallAllowed", (string?)uninstall.Attribute("Visibility"), StringComparison.Ordinal);
        }

        private static string NewRoot() => Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", "ext-uninstall-window-" + Guid.NewGuid().ToString("N"));

        private sealed class RecordingLauncher : IExtensionUninstallLauncher
        {
            private readonly bool _restartNeeded;

            public RecordingLauncher(bool restartNeeded) => _restartNeeded = restartNeeded;

            public int TimesShown { get; private set; }

            public Window? Owner { get; private set; }

            public ExtensionPackageInstaller? Installer { get; private set; }

            public bool Show(Window? owner, ExtensionPackageInstaller installer)
            {
                TimesShown++;
                Owner = owner;
                Installer = installer;

                return _restartNeeded;
            }
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public async Task TheCommand_ShowsTheWindow_AndOnlyAfterAnUninstallTellsThatRFiDGearHasToBeRestarted(bool restartNeeded, int dialogs)
        {
            var folder = NewRoot();

            try
            {
                await StaTestRunner.RunOnStaThreadAsync(() =>
                {
                    var (viewModel, _) = MainWindowViewModelTests.CreateUninitializedViewModel(folder);
                    var launcher = new RecordingLauncher(restartNeeded);
                    viewModel.ExtensionUninstallLauncher = launcher;
                    viewModel.ExtensionInstallerSource = Installer;

                    Assert.True(viewModel.IsExtensionInstallAllowed);

                    viewModel.UninstallExtensionCommand.Execute(null);

                    Assert.Equal(1, launcher.TimesShown);
                    Assert.NotNull(launcher.Installer);
                    Assert.Equal(dialogs, viewModel.Dialogs.OfType<CustomDialogViewModel>().Count());

                    return Task.CompletedTask;
                });
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }

        // The main window with the bridge on, whose process cannot end and whose question about a run in flight is answered by the test.
        private async Task WithNotice(bool runInFlight, bool answer, Action<int, int> check)
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var viewModel = await ExternalControl.ExternalControlWiringTests.InitializeAsync("RFiDGear.Bridge.test-" + Guid.NewGuid().ToString("N"), setting: true);

                try
                {
                    var exits = 0;
                    var asked = 0;
                    viewModel.ExternalControl!.RunInFlight = () => runInFlight;
                    viewModel.ExitProcess = () => exits++;
                    viewModel.ConfirmCloseDuringBridgeRun = () =>
                    {
                        asked++;

                        return answer;
                    };
                    viewModel.ExtensionUninstallLauncher = new RecordingLauncher(true);
                    viewModel.ExtensionInstallerSource = Installer;

                    viewModel.UninstallExtensionCommand.Execute(null);
                    var notice = Assert.Single(viewModel.Dialogs.OfType<CustomDialogViewModel>());
                    notice.OnOk(notice);

                    check(exits, asked);
                }
                finally
                {
                    viewModel.ExternalControl?.Dispose();
                }
            });
        }

        [Fact]
        public async Task TheRestartNotice_ClosesWithoutAsking_WhenNoRunOfTheBridgeIsInFlight()
        {
            await WithNotice(runInFlight: false, answer: false, (exits, asked) =>
            {
                Assert.Equal(1, exits);
                Assert.Equal(0, asked);
            });
        }

        [Fact]
        public async Task TheRestartNotice_AsksBeforeItCutsARunOfTheBridgeOff_AndStaysOpenWhenThePersonSaysNo()
        {
            await WithNotice(runInFlight: true, answer: false, (exits, asked) =>
            {
                Assert.Equal(0, exits);
                Assert.Equal(1, asked);
            });
        }

        [Fact]
        public async Task TheRestartNotice_ClosesDuringARunOfTheBridge_WhenThePersonSaysYes()
        {
            await WithNotice(runInFlight: true, answer: true, (exits, asked) =>
            {
                Assert.Equal(1, exits);
                Assert.Equal(1, asked);
            });
        }

        [Fact]
        public async Task TheCommandOfTheStoreEdition_ShowsNothing()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var viewModel = new MainWindowViewModel(
                    new DeferredSettingsBootstrapper(),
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
                    editionPolicy: EditionPolicy.Store);
                var launcher = new RecordingLauncher(true);
                viewModel.ExtensionUninstallLauncher = launcher;
                viewModel.ExtensionInstallerSource = Installer;

                Assert.False(viewModel.IsExtensionInstallAllowed);

                viewModel.UninstallExtensionCommand.Execute(null);

                Assert.Equal(0, launcher.TimesShown);
                Assert.Empty(viewModel.Dialogs);

                return Task.CompletedTask;
            });
        }

        // ── the texts ──

        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void EveryTextOfTheWindow_ExistsInBothLanguages_AndTheQuestionsTakeWhatTheyNeed(string language)
        {
            var resources = new ResourceManager("RFiDGear.Resources.Manifest", typeof(MainWindowViewModel).Assembly);
            var other = new CultureInfo(language == "en" ? "de" : "en");
            var culture = new CultureInfo(language);
            var keys = new[]
            {
                "menuItemUninstallExtension", "windowTitleUninstallExtension", "labelUninstallExtensionIntro", "labelUninstallExtensionNone",
                "labelUninstallExtensionAllUsers", "buttonContentUninstallExtension", "buttonContentUninstallExtensionClose",
                "toolTipUninstallExtension", "textUninstallExtensionAlsoAllUsers", "textUninstallExtensionPending",
                "messageUninstallExtensionConfirm", "messageUninstallExtensionPending", "messageUninstallExtensionFailed",
                "messageUninstallExtensionGone",
            };

            foreach (var key in keys)
            {
                var text = resources.GetString(key, culture);
                Assert.False(string.IsNullOrWhiteSpace(text), key + " has no text in " + language);
                Assert.NotEqual(resources.GetString(key, other), text);
            }

            // The question has the name, the version and the note about a copy for all users; the messages have the name.
            var question = resources.GetString("messageUninstallExtensionConfirm", culture)!;
            Assert.Contains("{0}", question, StringComparison.Ordinal);
            Assert.Contains("{1}", question, StringComparison.Ordinal);
            Assert.Contains("{2}", question, StringComparison.Ordinal);

            foreach (var key in new[] { "messageUninstallExtensionPending", "messageUninstallExtensionFailed", "messageUninstallExtensionGone" })
            {
                Assert.Contains("{0}", resources.GetString(key, culture), StringComparison.Ordinal);
            }
        }
    }
}
