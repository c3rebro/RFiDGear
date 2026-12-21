using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The native package of LibLogicalAccess is the one of the project with one changed dll (<c>ThirdParty\LibLogicalAccess</c>). These tests keep
    /// the pieces that have to agree in step: the version that the program asks for, the file in the feed, the feed that <c>nuget.config</c>
    /// names, and the hashes that were recorded when the package was made. A dll that is swapped without the hash, or a new package under an old
    /// version (NuGet would go on using the copy in its cache), fails here.
    /// </summary>
    public sealed class LibLogicalAccessPackageTests
    {
        private const string PackageId = "LibLogicalAccessNetCE.Native";

        private const string X64Dll = "runtimes/win10-x64/native/mifareultralightcards.dll";

        private static string Root(params string[] parts) => Path.Combine(DotNetTool.RepositoryRoot(), Path.Combine(parts));

        private static string FeedFolder() => Root("ThirdParty", "LibLogicalAccess", "packages");

        private static string ReferencedVersion()
        {
            var project = File.ReadAllText(Root("RFiDGear", "RFiDGear.csproj"));
            var match = Regex.Match(project, "Include=\"" + Regex.Escape(PackageId) + "\" Version=\"([^\"]+)\"");
            Assert.True(match.Success, "RFiDGear.csproj has no reference to " + PackageId + ".");
            return match.Groups[1].Value;
        }

        private static string PackagePath() => Path.Combine(FeedFolder(), PackageId + "." + ReferencedVersion() + ".nupkg");

        private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        private static byte[] ReadEntry(ZipArchive archive, string name)
        {
            var entry = archive.GetEntry(name);
            Assert.True(entry != null, name + " is not in the package.");
            using var stream = entry!.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        [Fact]
        public void TheProgramAsksForTheVersionThatIsTheOnlyPackageInTheFeed()
        {
            Assert.True(File.Exists(PackagePath()), "The feed has no " + Path.GetFileName(PackagePath()) + ".");
            var packages = Directory.GetFiles(FeedFolder(), "*.nupkg").Select(Path.GetFileName).ToList();
            Assert.Equal(new[] { Path.GetFileName(PackagePath()) }, packages);
        }

        [Fact]
        public void TheVersionIsAboveWhatTheWrapperAsksFor()
        {
            // LibLogicalAccessNetCE 3.7.0 depends on LibLogicalAccessNetCE.Native >= 3.7.0.2. 3.7.0.2-rfidgear.1 would be lower than that
            // (a prerelease is below its release): NuGet reports a downgrade and stops.
            var version = ReferencedVersion();
            var numbers = Version.Parse(version.Split('-')[0]);
            Assert.True(numbers > new Version(3, 7, 0, 2), version + " is not above 3.7.0.2.");
        }

        [Fact]
        public void TheNuGetConfigTakesThePackageFromTheFeedAndNothingElseDoes()
        {
            var config = XDocument.Load(Root("nuget.config"));
            var feed = config.Descendants("packageSources").Elements("add")
                .Single(source => (string?)source.Attribute("value") == @"ThirdParty\LibLogicalAccess\packages");
            var key = (string)feed.Attribute("key")!;

            var mapped = config.Descendants("packageSource")
                .Where(source => (string?)source.Attribute("key") == key)
                .SelectMany(source => source.Elements("package"))
                .Select(package => (string?)package.Attribute("pattern"))
                .ToList();

            Assert.Equal(new string?[] { PackageId }, mapped);
            Assert.NotNull(config.Descendants("clear").FirstOrDefault());
        }

        [Fact]
        public void TheHashesThatWereRecordedAreTheOnesOfTheFiles()
        {
            var recorded = File.ReadAllLines(Path.Combine(FeedFolder(), "SHA256SUMS.txt"))
                .Where(line => line.Length > 0 && line[0] != '#')
                .Select(line => line.Split("  ", 2))
                .ToDictionary(parts => parts[1], parts => parts[0], StringComparer.Ordinal);

            Assert.Equal(Sha256(File.ReadAllBytes(PackagePath())), recorded[Path.GetFileName(PackagePath())]);

            using var archive = ZipFile.OpenRead(PackagePath());
            Assert.Equal(Sha256(ReadEntry(archive, X64Dll)), recorded[X64Dll]);
        }

        [Fact]
        public void TheDllIsBuiltForX64_AndThePackageIsNoLongerSignedNorCarriesLinuxOr32BitFiles()
        {
            using var archive = ZipFile.OpenRead(PackagePath());

            Assert.Equal(0x8664, MachineOf(ReadEntry(archive, X64Dll)));
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName == ".signature.p7s");
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.StartsWith("runtimes/linux", StringComparison.Ordinal));
            // RFiDGear is 64-bit only; the 32-bit wrapper dll of the original package is a 64-bit file that no 32-bit process can load.
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.StartsWith("runtimes/win10-x86", StringComparison.Ordinal));
            Assert.Contains(archive.Entries, entry => entry.FullName.StartsWith("runtimes/win10-x64/native/", StringComparison.Ordinal));

            var nuspec = archive.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            using var reader = new StreamReader(nuspec.Open());
            Assert.Contains("<version>" + ReferencedVersion() + "</version>", reader.ReadToEnd(), StringComparison.Ordinal);
        }

        [Fact]
        public void NoFileOfThePackageFolder_IsHiddenByTheIgnoreRulesOfGit()
        {
            // The repository ignores *.txt (and the hashes are in a .txt file): without an exception they would be on the disk of the person
            // who made the package and in no commit. --no-index: the rules also count for files that git tracks, so that taking the exception
            // out fails this test.
            var root = DotNetTool.RepositoryRoot();
            var files = Directory.EnumerateFiles(Root("ThirdParty", "LibLogicalAccess"), "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                .ToList();
            Assert.Contains(files, file => file.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal));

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
                process.StandardInput.Write(string.Join('\n', files) + "\n");
                process.StandardInput.Close();
                var ignored = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                process.WaitForExit();
                Assert.Empty(ignored);
            }
        }

        [Fact]
        public void TheNoticesNameThePackageAndSayThatOneFileIsChanged()
        {
            var notices = File.ReadAllText(Root("RFiDGear", "Licenses", "THIRD-PARTY-NOTICES.txt"));

            Assert.Contains(PackageId + " " + ReferencedVersion(), notices, StringComparison.Ordinal);
            Assert.Contains("mifareultralightcards.dll", notices, StringComparison.Ordinal);
            Assert.Contains("https://github.com/c3rebro/liblogicalaccess", notices, StringComparison.Ordinal);
        }

        private static int MachineOf(byte[] pe)
        {
            Assert.True(pe.Length > 0x40 && pe[0] == 'M' && pe[1] == 'Z', "not a PE file");
            var peOffset = BitConverter.ToInt32(pe, 0x3C);
            return BitConverter.ToUInt16(pe, peOffset + 4);
        }
    }
}
