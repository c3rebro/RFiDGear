using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ExtensionPackages;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The extensions that the Store package carries besides the Card Check Assistant: <c>StoreExtensions.ps1</c> looks at a package
    /// (<c>.rfext</c>) before the Store build uses it, by the rules of the reader of packages of RFiDGear itself. The rules are written
    /// twice (C# in the program, PowerShell in the build), so one test compares them, and one runs the script on crafted packages.
    /// </summary>
    public sealed class StoreExtensionPackagesTests : IDisposable
    {
        private const string Id = "RFiDGear.Extensions.Sample";
        private const string Main = Id + ".dll";
        private const string Library = "RFiDGear.ExtensionLibraries.Sample.dll";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", "store-ext-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private static string Script() => File.ReadAllText(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear.Store", "Packaging", "StoreExtensions.ps1"));

        private static string Pattern(string name) => Regex.Match(Script(), @"\$" + name + @"\s*=\s*'([^']+)'").Groups[1].Value;

        [Fact]
        public void TheBuildScript_HasTheRulesOfTheReaderOfPackagesOfTheProgram()
        {
            var script = Script();
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Static;

            // The four patterns, as the program has them (they are private fields of the manifest).
            foreach (var (variable, field) in new[]
            {
                ("StoreExtensionIdPattern", "IdPattern"),
                ("StoreExtensionFileNamePattern", "FileNamePattern"),
                ("StoreExtensionHashPattern", "HashPattern"),
                ("StoreExtensionPlatformPattern", "PlatformPattern"),
            })
            {
                var program = ((Regex)typeof(ExtensionPackageManifest).GetField(field, Private)!.GetValue(null)!).ToString();
                Assert.Equal(program, Pattern(variable));
            }

            // The assemblies that the program owns, the limits and the names that it knows.
            var block = Regex.Match(script, @"\$StoreHostOwnedAssemblies\s*=\s*@\((.*?)\)", RegexOptions.Singleline).Groups[1].Value;
            var owned = Regex.Matches(block, "'([^']+)'").Select(match => match.Groups[1].Value).ToList();
            Assert.Equal(ExtensionPackageManifest.HostOwnedAssemblies.OrderBy(name => name, StringComparer.Ordinal), owned.OrderBy(name => name, StringComparer.Ordinal));

            Assert.Equal(ExtensionPackageReader.MaxFiles, int.Parse(Regex.Match(script, @"\$StoreExtensionMaxFiles\s*=\s*(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(ExtensionPackageReader.MaxFileBytes, 64L * 1024 * 1024);
            Assert.Contains("$StoreExtensionMaxFileBytes = 64MB", script, StringComparison.Ordinal);
            Assert.Equal(ExtensionPackageReader.MaxTotalBytes, 256L * 1024 * 1024);
            Assert.Contains("$StoreExtensionMaxTotalBytes = 256MB", script, StringComparison.Ordinal);
            Assert.Equal(ZipDirectoryCheck.MaxArchiveBytes, 257L * 1024 * 1024);
            Assert.Contains("$StoreExtensionMaxArchiveBytes = 257MB", script, StringComparison.Ordinal);
            Assert.Equal(ExtensionPackageLayout.ManifestFileName, Regex.Match(script, @"\$StoreExtensionManifestName\s*=\s*'([^']+)'").Groups[1].Value);
            Assert.Equal(ExtensionPackageLayout.ExtensionNamePrefix, Regex.Match(script, @"\$StoreExtensionPrefix\s*=\s*'([^']+)'").Groups[1].Value);
        }

        // ── crafted packages ──

        private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

        // A file of the extension that has a file version (the manifest has to name it): a copy of the contract assembly of the program.
        private static (byte[] Content, string Version) Donor()
        {
            var path = typeof(IRFiDGearExtensionHost).Assembly.Location;
            var info = FileVersionInfo.GetVersionInfo(path);
            return (File.ReadAllBytes(path), string.Join('.', info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart));
        }

        private static Dictionary<string, byte[]> Files(string id = Id, string library = "library")
        {
            return new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                [id + ".dll"] = Donor().Content,
                [Library] = Encoding.UTF8.GetBytes(library),
                ["sni.dll"] = Encoding.UTF8.GetBytes("native"),
            };
        }

        private static string Json(IReadOnlyDictionary<string, byte[]> listed, string id = Id, string? version = null, string? platform = "x64", string? minHost = null, string? zeroHashOf = null)
        {
            var files = string.Join(",", listed.Select(file => $"{{\"name\":\"{file.Key}\",\"sha256\":\"{(file.Key == zeroHashOf ? new string('0', 64) : Hash(file.Value))}\"}}"));
            var target = platform == null ? string.Empty : $"\"platform\":\"{platform}\",";
            var min = minHost == null ? string.Empty : $"\"minHostVersion\":\"{minHost}\",";
            return $"{{\"schema\":1,\"id\":\"{id}\",\"displayName\":\"Sample\",\"version\":\"{version ?? Donor().Version}\",{target}{min}\"files\":[{files}]}}";
        }

        // The archive as given: the entries are written under the names in the dictionary, and extension.json only when there is a manifest.
        private void Write(string name, IReadOnlyDictionary<string, byte[]> archiveEntries, string? manifest)
        {
            Directory.CreateDirectory(_root);
            using var stream = File.Create(Path.Combine(_root, name + ".rfext"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var entry in archiveEntries)
            {
                using var writer = archive.CreateEntry(entry.Key).Open();
                writer.Write(entry.Value, 0, entry.Value.Length);
            }

            if (manifest != null)
            {
                using var writer = archive.CreateEntry("extension.json").Open();
                writer.Write(Encoding.UTF8.GetBytes(manifest));
            }
        }

        private void WriteGood(string name, string id = Id, string library = "library")
        {
            var files = Files(id, library);
            Write(name, files, Json(files, id));
        }

        private static IReadOnlyDictionary<string, byte[]> With(IReadOnlyDictionary<string, byte[]> files, string name, string content = "x")
        {
            return new Dictionary<string, byte[]>(files, StringComparer.OrdinalIgnoreCase) { [name] = Encoding.UTF8.GetBytes(content) };
        }

        private static string Shell(string name, string script)
        {
            var start = new ProcessStartInfo(name)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("The shell did not end.");
            }

            return output.Result + errors.Result;
        }

        // Windows PowerShell is always there and is what the batch file falls back to; PowerShell 7 is what it prefers, when it is installed.
        private static IEnumerable<string> Shells()
        {
            yield return "powershell.exe";

            string? seven = null;
            try
            {
                using var probe = Process.Start(new ProcessStartInfo("pwsh.exe", "-NoProfile -Command exit") { UseShellExecute = false, CreateNoWindow = true });
                probe!.WaitForExit();
                seven = "pwsh.exe";
            }
            catch (Win32Exception)
            {
                // PowerShell 7 is not installed: the test runs in Windows PowerShell only.
            }

            if (seven != null)
            {
                yield return seven;
            }
        }

        [Fact]
        public void TheScript_AcceptsAGoodPackage_AndRefusesEachWayThatAPackageCanBeWrong_InBothShells()
        {
            var good = Files();
            WriteGood("good");
            WriteGood("goodtwice");
            Write("badhash", good, Json(good, zeroHashOf: "sni.dll"));
            Write("extraentry", With(good, "extra.dll"), Json(good));
            Write("missingentry", good, Json(With(good, "gone.dll")));
            Write("hostowned", With(good, "Serilog.dll"), Json(With(good, "Serilog.dll")));
            Write("otherextension", With(good, "RFiDGear.Extensions.Other.dll"), Json(With(good, "RFiDGear.Extensions.Other.dll")));
            Write("fileversion", good, Json(good, version: "9.9.9"));
            Write("toonew", good, Json(good, minHost: new Version(99, 0, 0, 0).ToString()));
            Write("x86", good, Json(good, platform: "x86"));
            Write("nomanifest", good, null);
            Write("folderentry", new Dictionary<string, byte[]>(good) { ["lib/sni.dll"] = new byte[] { 1 } }, Json(good));
            Write("nomain", With(new Dictionary<string, byte[]> { [Library] = new byte[] { 1 } }, "sni.dll"), Json(With(new Dictionary<string, byte[]> { [Library] = new byte[] { 1 } }, "sni.dll")));
            Write("badid", good, Json(good, id: "Sample.Thing"));
            Write("second", Files("RFiDGear.Extensions.Second"), Json(Files("RFiDGear.Extensions.Second"), "RFiDGear.Extensions.Second"));
            WriteGood("sharedlibrary", "RFiDGear.Extensions.Third");
            WriteGood("differentlibrary", "RFiDGear.Extensions.Fourth", library: "another build of the library");
            File.WriteAllText(Path.Combine(_root, "notzip.rfext"), "this is not a zip archive");

            // A main assembly without a version resource reads as 0.0.0.0: that is no version, whatever the manifest says.
            var unversioned = Files();
            unversioned[Main] = Encoding.UTF8.GetBytes("not an assembly");
            Write("noversion", unversioned, Json(unversioned, version: "0.0.0"));

            // An archive that is larger than the reader of the program takes at all (padding makes one of any size): it is refused by
            // its size, before the file is read into memory.
            using (var padded = File.Create(Path.Combine(_root, "paddedarchive.rfext")))
            {
                padded.SetLength(258L * 1024 * 1024);
            }

            // Many files that are each allowed and are more than the program's reader takes together (the sizes are declared in the
            // archive, which compresses the zeros to almost nothing).
            using (var stream = File.Create(Path.Combine(_root, "toolarge.rfext")))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var chunk = new byte[1024 * 1024];
                for (var index = 0; index < 5; index++)
                {
                    using var writer = archive.CreateEntry("part" + index + ".dll", CompressionLevel.Fastest).Open();
                    for (var megabyte = 0; megabyte < 60; megabyte++)
                    {
                        writer.Write(chunk, 0, chunk.Length);
                    }
                }
            }

            var host = new Version(2, 1, 1, 0).ToString();
            var destination = Path.Combine(_root, "written");
            var script = Path.Combine(_root, "cases.ps1");
            File.WriteAllText(script, """
                $ErrorActionPreference = 'Stop'
                . '@@SCRIPT@@'
                $dir = '@@DIR@@'
                $hostVersion = [version]'@@HOST@@'
                function Try-Case([string]$Name, [scriptblock]$Body) {
                    try { $out = @(& $Body) -join ','; "$Name|ok|$out" }
                    catch { "$Name|error|" + $_.Exception.Message }
                }
                function Package([string]$Name) { Read-StoreExtensionPackage -Path (Join-Path $dir ($Name + '.rfext')) -HostVersion $hostVersion }
                foreach ($name in 'good', 'badhash', 'extraentry', 'missingentry', 'hostowned', 'otherextension', 'fileversion', 'toonew', 'x86', 'nomanifest', 'folderentry', 'nomain', 'badid', 'notzip', 'noversion', 'toolarge', 'paddedarchive') {
                    Try-Case $name { $null = Package $name }
                }
                Try-Case 'sameid' { Get-StoreExtensionPlan -Package @((Package 'good'), (Package 'goodtwice')) | Out-Null }
                Try-Case 'differentlibrary' { Get-StoreExtensionPlan -Package @((Package 'good'), (Package 'differentlibrary')) | Out-Null }
                Try-Case 'sharedlibrary' { (Get-StoreExtensionPlan -Package @((Package 'good'), (Package 'sharedlibrary'))).Files.Count }
                Try-Case 'underwork' { Resolve-StoreExtensionPackagePath -Path (Join-Path $dir 'good.rfext') -NotUnder $dir | Out-Null }
                Try-Case 'outsidework' { (Resolve-StoreExtensionPackagePath -Path $dir -NotUnder (Join-Path $dir 'work')).Count }
                Try-Case 'written' { Write-StoreExtensionPlan -Plan (Get-StoreExtensionPlan -Package @((Package 'good'), (Package 'second'))) -Destination '@@DESTINATION@@' }
                """.Replace("@@SCRIPT@@", Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear.Store", "Packaging", "StoreExtensions.ps1").Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal)
                .Replace("@@DIR@@", _root.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal)
                .Replace("@@HOST@@", host, StringComparison.Ordinal)
                .Replace("@@DESTINATION@@", destination.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal));

            // What each case must say, as a part of the message: the message names the package, and says why.
            var refused = new Dictionary<string, string>
            {
                ["badhash"] = "SHA-256 differs",
                ["extraentry"] = "not the files that extension.json lists",
                ["missingentry"] = "not the files that extension.json lists",
                ["hostowned"] = "an assembly that RFiDGear owns",
                ["otherextension"] = "named like another extension",
                ["fileversion"] = "file version",
                ["toonew"] = "needs RFiDGear",
                ["x86"] = "platform 'x86'",
                ["nomanifest"] = "no extension.json",
                ["folderentry"] = "not a plain file name",
                ["nomain"] = "does not list the assembly of the extension",
                ["badid"] = "RFiDGear.Extensions.<Name>",
                ["notzip"] = "not a zip archive",
                ["noversion"] = "has no file version",
                ["toolarge"] = "larger than 256 MB together",
                ["paddedarchive"] = "larger than 257 MB",
            };

            foreach (var shell in Shells())
            {
                if (Directory.Exists(destination))
                {
                    Directory.Delete(destination, recursive: true);
                }

                var results = Shell(shell, script)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(line => line.Contains('|', StringComparison.Ordinal))
                    .Select(line => line.Split('|', 3))
                    .ToDictionary(parts => parts[0], parts => (Outcome: parts[1], Text: parts.Length > 2 ? parts[2] : string.Empty));

                Assert.True(results.Count >= 17 + 6, shell + " answered " + results.Count + " cases.");
                Assert.Equal("ok", results["good"].Outcome);

                foreach (var (name, reason) in refused)
                {
                    Assert.True(results[name].Outcome == "error", shell + ": '" + name + "' was not refused.");
                    Assert.Contains(reason, results[name].Text, StringComparison.Ordinal);
                    Assert.Contains(name + ".rfext", results[name].Text, StringComparison.Ordinal);
                }

                // Two packages: the same extension twice, and a file of the same name with another content, name both packages ...
                Assert.Equal("error", results["sameid"].Outcome);
                Assert.Contains("goodtwice.rfext", results["sameid"].Text, StringComparison.Ordinal);
                Assert.Equal("error", results["differentlibrary"].Outcome);
                Assert.Contains("different content", results["differentlibrary"].Text, StringComparison.Ordinal);
                Assert.Contains("good.rfext", results["differentlibrary"].Text, StringComparison.Ordinal);
                Assert.Contains("differentlibrary.rfext", results["differentlibrary"].Text, StringComparison.Ordinal);

                // ... and the same file with the same content (a library that two extensions share) is written once: 3 + 3 - 1 files
                // (the library is shared; the assembly of each extension and the native file differ by name or are the same file).
                Assert.Equal("ok", results["sharedlibrary"].Outcome);
                Assert.Equal((3 + 3 - 2).ToString(System.Globalization.CultureInfo.InvariantCulture), results["sharedlibrary"].Text);

                // A package inside the folder that the build clears is refused; the folder itself is searched for *.rfext otherwise.
                Assert.Equal("error", results["underwork"].Outcome);
                Assert.Contains("work folder", results["underwork"].Text, StringComparison.Ordinal);
                Assert.Equal("ok", results["outsidework"].Outcome);

                // What is written is the content that was checked, under the plain names.
                Assert.Equal("ok", results["written"].Outcome);
                Assert.Equal(Hash(good["sni.dll"]), Hash(File.ReadAllBytes(Path.Combine(destination, "sni.dll"))));
                Assert.True(File.Exists(Path.Combine(destination, Main)));
                Assert.True(File.Exists(Path.Combine(destination, "RFiDGear.Extensions.Second.dll")));
            }
        }
    }
}
