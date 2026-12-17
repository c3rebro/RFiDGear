using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The notices of the third-party components. The program ships NuGet packages (and the Store edition the .NET runtime) whose licenses ask
    /// for a notice to travel with the binaries: <c>Licenses\THIRD-PARTY-NOTICES.txt</c> names them, the folder <c>components</c> holds the notice
    /// files of the packages unchanged, and three long license texts sit beside it. These tests keep the list true (a package that is added or
    /// updated has to be looked at), keep the files that the list refers to there, and keep them in the output of the build.
    /// </summary>
    public sealed class ThirdPartyNoticesTests
    {
        private static string LicensesFolder() => Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "Licenses");

        private static string Notices() => File.ReadAllText(Path.Combine(LicensesFolder(), "THIRD-PARTY-NOTICES.txt"));

        [Fact]
        public void EveryPackageThatTheProgramShips_IsNamedWithItsVersion()
        {
            // The packages of the graph of the host that have files in the output, as the build wrote them (the same list that the Store package
            // is made of): "<name> <version>" has to be in the file, so that an update of a package leads to a look at its license.
            var depsPath = Path.Combine(Path.GetDirectoryName(typeof(App).Assembly.Location)!, "RFiDGear.deps.json");
            using var deps = JsonDocument.Parse(File.ReadAllText(depsPath));
            var libraries = deps.RootElement.GetProperty("libraries");
            var target = deps.RootElement.GetProperty("targets").EnumerateObject().OrderBy(entry => entry.Name.Length).Last().Value;
            var notices = Notices();
            var missing = new System.Collections.Generic.List<string>();
            var shipped = 0;

            foreach (var library in target.EnumerateObject())
            {
                if (libraries.GetProperty(library.Name).GetProperty("type").GetString() != "package")
                {
                    continue;
                }

                // Managed and plain native assets ship everywhere; a runtime target counts only for Windows (the setups and the Store package
                // leave out the natives of Linux and macOS: runtimes\linux-*, runtimes\osx*).
                var hasFiles = library.Value.EnumerateObject().Any(property =>
                    property.Name is "runtime" or "native"
                    || (property.Name == "runtimeTargets" && property.Value.EnumerateObject().Any(asset =>
                        asset.Value.TryGetProperty("rid", out var rid) && (rid.GetString() ?? string.Empty).StartsWith("win", StringComparison.OrdinalIgnoreCase))));
                if (!hasFiles)
                {
                    continue;
                }

                shipped++;
                var name = library.Name.Replace('/', ' ');
                if (!notices.Contains(name, StringComparison.Ordinal))
                {
                    missing.Add(name);
                }
            }

            Assert.True(shipped > 20, "The deps.json lists " + shipped + " packages with files: this test is not looking at the right file.");
            Assert.True(missing.Count == 0, "THIRD-PARTY-NOTICES.txt does not name: " + string.Join(", ", missing) + ". See docs/Update-ThirdPartyNotices.ps1.");
        }

        [Fact]
        public void EveryFileThatTheListRefersTo_IsThere()
        {
            var notices = Notices();
            var referred = Regex.Matches(notices, @"components\\([A-Za-z0-9._\-]*[A-Za-z0-9])").Select(match => match.Groups[1].Value).Distinct().ToList();

            Assert.NotEmpty(referred);
            foreach (var name in referred)
            {
                Assert.True(File.Exists(Path.Combine(LicensesFolder(), "components", name)), "THIRD-PARTY-NOTICES.txt names components\\" + name + ", which is not there.");
            }

            // The names of the continued lists ("...-NOTICE.txt" after a first name) are not looked at: the files of the components are the
            // ones that the script copies, and it checks every one of them against the package (docs/Update-ThirdPartyNotices.ps1 -Check).
        }

        [Theory]
        [InlineData("LGPL-3.0.txt", "GNU LESSER GENERAL PUBLIC LICENSE", "Version 3, 29 June 2007")]
        [InlineData("GPL-3.0.txt", "GNU GENERAL PUBLIC LICENSE", "Version 3, 29 June 2007")]
        [InlineData("Apache-2.0.txt", "Apache License", "Version 2.0, January 2004")]
        public void TheLongLicenseTexts_AreTheStandardOnes(string file, string title, string version)
        {
            // LibLogicalAccess is LGPL 3 (which refers to the GPL 3), and Serilog, Pkcs11Interop and OpenSSL are Apache 2.0.
            var text = File.ReadAllText(Path.Combine(LicensesFolder(), file));

            Assert.Contains(title, text, StringComparison.Ordinal);
            Assert.Contains(version, text, StringComparison.Ordinal);
            Assert.True(text.Length > 7000, file + " is too short to be the whole text.");
        }

        [Fact]
        public void TheListSaysUnderWhichLicenseTheKeyComponentsAre()
        {
            var notices = Notices();

            // The three things that decide what a person who gets the program has to be told, and that must not be lost in an edit.
            Assert.Contains("LibLogicalAccessNetCE 3.7.0", notices, StringComparison.Ordinal);
            Assert.Matches(@"(?s)LibLogicalAccess \(GNU LGPL 3\.0\).*LGPL-3\.0\.txt.*GPL-3\.0\.txt", notices);
            Assert.Contains("GemBox.Pdf 2025", notices, StringComparison.Ordinal);
            Assert.Contains("not open source software", notices, StringComparison.Ordinal);
            Assert.Contains("OpenSSL", notices, StringComparison.Ordinal);
        }

        [Fact]
        public void TheProject_CopiesTheFolderIntoItsOutput_AndTheBuildHasIt()
        {
            var project = File.ReadAllText(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "RFiDGear.csproj"));
            Assert.Matches(@"<None Update=""Licenses\\\*\*"" CopyToOutputDirectory=""PreserveNewest"" />", project);

            var output = Path.GetDirectoryName(typeof(App).Assembly.Location)!;
            Assert.True(File.Exists(Path.Combine(output, "Licenses", "THIRD-PARTY-NOTICES.txt")), "The build does not carry Licenses next to RFiDGear.dll.");
            Assert.True(File.Exists(Path.Combine(output, "Licenses", "components", "DotNet-Runtime-THIRD-PARTY-NOTICES.txt")));
        }

        [Fact]
        public void NoFileOfTheFolder_IsHiddenByTheIgnoreRulesOfGit()
        {
            // The repository ignores *.txt. Without an exception for this folder the notices would be on the disk of the person who wrote them
            // and in no commit (the first version of this change was nearly made like that), and a build from a clean checkout would have none.
            var root = DotNetTool.RepositoryRoot();
            var files = Directory.EnumerateFiles(LicensesFolder(), "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                .ToList();
            Assert.True(files.Count > 25, "The folder Licenses is nearly empty: " + files.Count + " files.");

            var start = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("check-ignore");
            start.ArgumentList.Add("--stdin");

            System.Diagnostics.Process process;
            try
            {
                process = System.Diagnostics.Process.Start(start)!;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Assert.Skip("git is not available here.");
                return;
            }

            using (process)
            {
                process.StandardInput.Write(string.Join("\n", files) + "\n");
                process.StandardInput.Close();
                var ignored = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                process.StandardError.ReadToEnd();
                process.WaitForExit();

                // 0: something is ignored, 1: nothing is; anything else (128: this is no git repository, for example an unpacked archive) is not a verdict.
                if (process.ExitCode is not (0 or 1))
                {
                    Assert.Skip("This is not a git working copy (git exit code " + process.ExitCode + ").");
                    return;
                }

                Assert.True(ignored.Length == 0, "git ignores: " + string.Join(", ", ignored) + ". Add an exception to .gitignore.");
            }
        }

        [Fact]
        public void TheStoreScript_RefusesAPackageWithoutTheNotices()
        {
            var script = File.ReadAllText(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear.Store", "Packaging", "Build-StorePackage.ps1"));

            foreach (var required in new[] { "Licenses\\THIRD-PARTY-NOTICES.txt", "Licenses\\LGPL-3.0.txt", "Licenses\\GPL-3.0.txt", "Licenses\\Apache-2.0.txt", "Licenses\\components\\DotNet-Runtime-THIRD-PARTY-NOTICES.txt" })
            {
                Assert.Contains("'" + required + "'", script, StringComparison.Ordinal);
            }
        }
    }
}
