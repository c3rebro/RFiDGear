using System;
using System.Collections.Generic;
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
    /// files of the packages unchanged (<c>components.json</c> lists them), and three long license texts sit beside it. These tests keep the list
    /// true (a package that is added or updated has to be looked at), keep the files that the list refers to there, and keep them in the output
    /// of the build and out of the reach of the ignore rules of git.
    /// </summary>
    public sealed class ThirdPartyNoticesTests
    {
        private static string RepositoryFile(params string[] parts) => Path.Combine(DotNetTool.RepositoryRoot(), Path.Combine(parts));

        private static string LicensesFolder() => RepositoryFile("RFiDGear", "Licenses");

        private static string Notices() => File.ReadAllText(Path.Combine(LicensesFolder(), "THIRD-PARTY-NOTICES.txt"));

        private static string Text(string path) => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

        // "<name> <version>" as a whole: not the end of a longer name, and not the start of a longer version ("3.7.0" is not "3.7.0.2", and
        // "1.2.3-preview" is not "1.2.3-preview.next"; a period that ends a sentence is no part of a version).
        private static bool Names(string notices, string nameAndVersion) =>
            Regex.IsMatch(notices, @"(?<![0-9A-Za-z_.\-])" + Regex.Escape(nameAndVersion) + @"(?![0-9A-Za-z_\-]|\.[0-9A-Za-z])");

        private static List<string> Manifest()
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(LicensesFolder(), "components.json")));
            return document.RootElement.GetProperty("components").EnumerateArray().Select(entry => entry.GetProperty("to").GetString()!).ToList();
        }

        private static List<string> ReferredFiles() =>
            Regex.Matches(Notices(), @"components\\([A-Za-z0-9._\-]*[A-Za-z0-9])").Select(match => match.Groups[1].Value).Distinct().ToList();

        [Fact]
        public void EveryPackageThatTheProgramShips_IsNamedWithItsWholeNameAndVersion()
        {
            // The packages of the graph of the host that have files in the output, as the build wrote them (the same list that the Store package
            // is made of): "<name> <version>" has to be in the file, so that an update of a package leads to a look at its license.
            var depsPath = Path.Combine(Path.GetDirectoryName(typeof(App).Assembly.Location)!, "RFiDGear.deps.json");
            using var deps = JsonDocument.Parse(File.ReadAllText(depsPath));
            var libraries = deps.RootElement.GetProperty("libraries");
            var target = deps.RootElement.GetProperty("targets").EnumerateObject().OrderBy(entry => entry.Name.Length).Last().Value;
            var notices = Notices();
            var missing = new List<string>();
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
                if (!Names(notices, name))
                {
                    missing.Add(name);
                }
            }

            Assert.True(shipped > 20, "The deps.json lists " + shipped + " packages with files: this test is not looking at the right file.");
            Assert.True(missing.Count == 0, "THIRD-PARTY-NOTICES.txt does not name: " + string.Join(", ", missing) + ". See docs/Update-ThirdPartyNotices.ps1.");
        }

        [Fact]
        public void TheSqlDriverOfTheCardCheckAssistant_IsNamedWithItsVersion()
        {
            // Not in the graph of the host: the Card Check Assistant brings it (in the folder Extensions of the Store package).
            var project = File.ReadAllText(RepositoryFile("RFiDGear.ExtensionLibraries", "CardCheck", "RFiDGear.ExtensionLibraries.CardCheck.csproj"));
            var notices = Notices();

            foreach (var package in new[] { "System.Data.SqlClient", "runtime.win-x64.runtime.native.System.Data.SqlClient.sni", "runtime.win-x86.runtime.native.System.Data.SqlClient.sni" })
            {
                var version = Regex.Match(project, "Include=\"" + Regex.Escape(package) + "\" Version=\"([^\"]+)\"").Groups[1].Value;
                Assert.NotEqual(string.Empty, version);
                Assert.True(Names(notices, package + " " + version), "THIRD-PARTY-NOTICES.txt does not name " + package + " " + version + ".");
            }
        }

        [Fact]
        public void TheNamesMatchWholeNamesAndVersions_NotTheirPrefixes()
        {
            // "LibLogicalAccessNetCE.Native 3.7.0.2" must not be taken for a notice of the version 3.7.0, nor "SkiaSharp 2.88.9" for the native one.
            var text = "  LibLogicalAccessNetCE.Native 3.7.0.2  its natives\n  SkiaSharp.NativeAssets.Win32 2.88.9\n  Serilog 4.3.0\n";

            Assert.True(Names(text, "LibLogicalAccessNetCE.Native 3.7.0.2"));
            Assert.False(Names(text, "LibLogicalAccessNetCE.Native 3.7.0"));
            Assert.False(Names(text, "SkiaSharp 2.88.9"));
            Assert.False(Names(text, "Serilog 4.3"));
            Assert.True(Names(text, "Serilog 4.3.0"));
            Assert.True(Names("Serilog 4.3.0.", "Serilog 4.3.0"), "a sentence may end after the version");
            Assert.False(Names("Foo 1.2.3-preview.next", "Foo 1.2.3-preview"), "a dotted suffix is part of a longer version");
            Assert.True(Names("Foo 1.2.3-preview.", "Foo 1.2.3-preview"));
            Assert.True(Names("Foo 1.2.3-preview\n", "Foo 1.2.3-preview"));
        }

        [Fact]
        public void EveryFileThatTheListRefersTo_IsThere()
        {
            var referred = ReferredFiles();

            Assert.NotEmpty(referred);
            foreach (var name in referred)
            {
                Assert.True(File.Exists(Path.Combine(LicensesFolder(), "components", name)), "THIRD-PARTY-NOTICES.txt names components\\" + name + ", which is not there.");
            }
        }

        [Fact]
        public void TheManifestAndTheFolder_ListTheSameFiles()
        {
            var listed = Manifest();
            var onDisk = Directory.EnumerateFiles(Path.Combine(LicensesFolder(), "components")).Select(file => Path.GetFileName(file)!).ToList();

            Assert.Equal(listed.Count, listed.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Empty(listed.Except(onDisk, StringComparer.OrdinalIgnoreCase));
            Assert.Empty(onDisk.Except(listed, StringComparer.OrdinalIgnoreCase));

            // Every file that the list of the notices names is one that the manifest has, so that the Store script (which reads the manifest)
            // requires it as well.
            Assert.Empty(ReferredFiles().Except(listed, StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public void EveryStaticEntry_IsPinnedByTheHashOfItsAddressAndText()
        {
            // A static entry is a copy of a text at an address (C#/WinRT, WPF, the wrapper of LibLogicalAccess, Boost, nlohmann/json, zlib).
            // The pin covers the address and the text together, so that changing either leaves the check failing until the new text has been
            // looked at and pinned (docs/Update-ThirdPartyNotices.ps1 does the same with a download).
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(LicensesFolder(), "components.json")));
            var pinned = 0;
            foreach (var entry in document.RootElement.GetProperty("components").EnumerateArray())
            {
                if (!entry.TryGetProperty("static", out var address))
                {
                    continue;
                }

                var to = entry.GetProperty("to").GetString()!;
                Assert.True(entry.TryGetProperty("sha256", out var pin), "components\\" + to + " has no sha256.");
                var text = Text(Path.Combine(LicensesFolder(), "components", to));
                var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address.GetString() + "\n" + text)));

                Assert.True(string.Equals(pin.GetString(), actual, StringComparison.Ordinal), "components\\" + to + " is not the address and text that components.json pins (" + actual + ").");
                pinned++;
            }

            Assert.True(pinned >= 7, "Only " + pinned + " static entries were found.");
        }

        [Fact]
        public void NoFileOfTheFolder_IsMarkdown_BecauseTheCopiesAreUnchangedAndTheLintOfTheRepositoryReadsMarkdown()
        {
            // The notice files are copies: a .md file of a package (BouncyCastle, Newtonsoft.Json, CommunityToolkit) is stored under a .txt name,
            // which leaves its content as it is and keeps it out of the markdown lint.
            Assert.Empty(Directory.EnumerateFiles(LicensesFolder(), "*.md", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData("LGPL-3.0.txt", "GNU LESSER GENERAL PUBLIC LICENSE", "Version 3, 29 June 2007", "E3A994D82E644B03A792A930F574002658412F62407F5FEE083F2555C5F23118")]
        [InlineData("GPL-3.0.txt", "GNU GENERAL PUBLIC LICENSE", "Version 3, 29 June 2007", "3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986")]
        [InlineData("Apache-2.0.txt", "Apache License", "Version 2.0, January 2004", "CFC7749B96F63BD31C3C42B5C471BF756814053E847C10F3EB003417BC523D30")]
        public void TheLongLicenseTexts_AreTheStandardOnes_WholeAndUnchanged(string file, string title, string version, string sha256)
        {
            // LibLogicalAccess is LGPL 3 (which refers to the GPL 3), and Serilog, Pkcs11Interop and OpenSSL are Apache 2.0. The hash is
            // that of the text as it was taken from gnu.org and apache.org (line endings do not count): a text that was cut or edited
            // fails, which a few words and a length would not catch. A deliberate change of a file needs the new hash here.
            var text = Text(Path.Combine(LicensesFolder(), file));

            Assert.Contains(title, text, StringComparison.Ordinal);
            Assert.Contains(version, text, StringComparison.Ordinal);
            Assert.Equal(sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))));
        }

        [Fact]
        public void TheLicenseOfRFiDGearItself_TravelsInTheFolder_AsTheStorePackageHasNoLicensePage()
        {
            // The setups show license.rtf; the Store package has no such page and does not copy the file LICENSE of the repository.
            Assert.Equal(Text(RepositoryFile("LICENSE")), Text(Path.Combine(LicensesFolder(), "RFiDGear-LICENSE.txt")));
            Assert.Contains("RFiDGear-LICENSE.txt", Notices(), StringComparison.Ordinal);
        }

        [Fact]
        public void TheListSaysUnderWhichLicenseTheKeyComponentsAre()
        {
            var notices = Notices();

            // What decides what a person who gets the program has to be told, and must not be lost in an edit.
            Assert.Contains("LibLogicalAccessNetCE 3.7.0", notices, StringComparison.Ordinal);
            Assert.Matches(@"(?s)LibLogicalAccess \(GNU LGPL 3\.0\).*LGPL-3\.0\.txt.*GPL-3\.0\.txt", notices);

            // The wrapper is another repository than the native libraries, and its file LICENSE is the LGPL 2.1: named and copied.
            Assert.Contains("liblogicalaccess-swig", notices, StringComparison.Ordinal);
            Assert.Contains("components\\LibLogicalAccessNet-LICENSE.txt", notices, StringComparison.Ordinal);
            Assert.Contains("Version 2.1, February 1999", File.ReadAllText(Path.Combine(LicensesFolder(), "components", "LibLogicalAccessNet-LICENSE.txt")), StringComparison.Ordinal);
            Assert.Contains("GemBox.Pdf 2025", notices, StringComparison.Ordinal);
            Assert.Contains("not open source software", notices, StringComparison.Ordinal);
            Assert.Contains("OpenSSL 3.6.0", notices, StringComparison.Ordinal);

            // The notices of the Store-only extensions go into a folder next to this file (the Store build puts them there).
            Assert.Contains("in the folder \"extensions\" next to this file", Regex.Replace(notices, @"\s+", " "), StringComparison.Ordinal);

            // The extensions bring libraries that their packages cannot carry notices for: the section says what they are used for.
            Assert.Matches(@"(?s)\n6\. Extensions\r?\n-+\r?\n.*Card Check Assistant.*System\.Data\.SqlClient 4\.8\.6.*\n7\. Only in the Microsoft Store edition", notices);

            // The Store package carries WPF, which has third-party code of its own (its notices are not those of the core runtime).
            Assert.Contains("components\\DotNet-Desktop-Runtime-THIRD-PARTY-NOTICES.txt", notices, StringComparison.Ordinal);

            // The libraries that the build recipe of LibLogicalAccess 3.7.0 requires, and that the licenses ask to be named.
            foreach (var library in new[] { "Boost 1.88.0", "nlohmann/json 3.12.0", "zlib 1.3.1", "cppkcs11 1.2" })
            {
                Assert.Contains(library, notices, StringComparison.Ordinal);
            }

            // The Store package is signed and cannot be changed in place: the statement about replacing the libraries is for the setup.
            Assert.Contains("cannot be changed in place", Regex.Replace(notices, @"\s+", " "), StringComparison.Ordinal);
        }

        [Fact]
        public void TheProject_CopiesTheFolderIntoItsOutput_AndTheBuildHasIt()
        {
            var project = File.ReadAllText(RepositoryFile("RFiDGear", "RFiDGear.csproj"));
            Assert.Matches(@"<None Update=""Licenses\\\*\*"" CopyToOutputDirectory=""PreserveNewest"" />", project);

            var output = Path.GetDirectoryName(typeof(App).Assembly.Location)!;
            Assert.True(File.Exists(Path.Combine(output, "Licenses", "THIRD-PARTY-NOTICES.txt")), "The build does not carry Licenses next to RFiDGear.dll.");
            Assert.True(File.Exists(Path.Combine(output, "Licenses", "components.json")));
            Assert.True(File.Exists(Path.Combine(output, "Licenses", "components", "DotNet-Runtime-THIRD-PARTY-NOTICES.txt")));
        }

        [Fact]
        public void TheStoreScript_RefusesAPackageWithoutTheNotices_EveryFileOfTheManifestIncluded()
        {
            var script = File.ReadAllText(RepositoryFile("RFiDGear.Store", "Packaging", "Build-StorePackage.ps1"));

            foreach (var required in new[] { "Licenses\\THIRD-PARTY-NOTICES.txt", "Licenses\\RFiDGear-LICENSE.txt", "Licenses\\LGPL-3.0.txt", "Licenses\\GPL-3.0.txt", "Licenses\\Apache-2.0.txt", "Licenses\\components.json", "Licenses\\components\\DotNet-Runtime-THIRD-PARTY-NOTICES.txt" })
            {
                Assert.Contains("'" + required + "'", script, StringComparison.Ordinal);
            }

            // The files of the manifest: the list that the refresh script copies and that the tests compare with the folder.
            Assert.Matches(@"(?s)Licenses\\components\.json.*ConvertFrom-Json.*'Licenses\\components\\' \+ \$_\.to", script);
        }

        [Fact]
        public void NoFileOfTheFolder_IsHiddenByTheIgnoreRulesOfGit()
        {
            // The repository ignores *.txt. Without an exception for this folder the notices would be on the disk of the person who wrote them
            // and in no commit (the first version of this change was nearly made like that), and a build from a clean checkout would have none.
            // --no-index: the rules are applied to files that git tracks as well, so that taking the exception out fails the test.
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
            start.ArgumentList.Add("--no-index");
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
    }
}
