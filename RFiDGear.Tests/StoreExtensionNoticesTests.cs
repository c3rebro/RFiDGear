using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The notices of the further extensions of the Store package (<c>-ExtensionNotice</c>): a package (<c>.rfext</c>) cannot carry the
    /// licenses of its libraries, so a file for each extension is handed to the build and goes into <c>Licenses\extensions</c>.
    /// <c>StoreExtensions.ps1</c> looks at the files and at which extension each belongs to; this runs it on crafted files, in both shells.
    /// </summary>
    public sealed class StoreExtensionNoticesTests : IDisposable
    {
        private const string Id = "RFiDGear.Extensions.Sample";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "RFiDGear.Tests", "store-notice-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private static string Quote(string text) => text.Replace("'", "''", StringComparison.Ordinal);

        private void Put(string relative, byte[] content)
        {
            var path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }

        private void Put(string relative, string text) => Put(relative, Encoding.UTF8.GetBytes(text));

        [Fact]
        public void TheScript_AcceptsGoodNotices_AndRefusesEachWayThatTheyCanBeWrong_InBothShells()
        {
            Put("in\\" + Id + "-NOTICES.txt", "Sample 1.0: MIT license, used for the sample.");
            Put("in\\" + Id + ".txt", "A second file of the same extension.");
            Put("in\\" + Id + "-empty.txt", Array.Empty<byte>());
            Put("in\\" + Id + "-big.txt", new byte[(2 * 1024 * 1024) + 1].Select(_ => (byte)'a').ToArray());
            Put("in\\" + Id + "-binary.txt", new byte[] { 0x61, 0x00, 0x62 });
            Put("in\\" + Id + "-latin.txt", new byte[] { 0x61, 0xFF, 0xFE, 0x62 });
            Put("in\\" + Id + "-blank.txt", "  \r\n\t \r\n");
            Put("in\\bad name.txt", "a name with a space");
            Put("in\\" + Id + "-readme.md", "markdown is no notice file");
            Put("in\\RFiDGear.Extensions.Other-NOTICES.txt", "belongs to an extension that was not passed");
            Put("in\\RFiDGear.Extensions.SampleX-NOTICES.txt", "starts like the id, but is another extension");
            Put("in\\" + Id + "-bom.txt", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("with a byte order mark")).ToArray());
            Put("one\\" + Id + "-same.txt", "one text");
            Put("two\\" + Id + "-same.txt", "another text");
            Put("three\\" + Id + "-same.txt", "one text");
            Put("work\\" + Id + "-inwork.txt", "in the work folder");
            Put("folder\\" + Id + "-a.txt", "a");
            Put("folder\\ignored.md", "ignored");

            var destination = Path.Combine(_root, "written");
            var script = Path.Combine(_root, "cases.ps1");
            File.WriteAllText(script, """
                $ErrorActionPreference = 'Stop'
                . '@@SCRIPT@@'
                $dir = '@@DIR@@'
                $sample = [pscustomobject]@{ Id = '@@ID@@'; Name = 'sample.rfext' }
                function Try-Case([string]$Name, [scriptblock]$Body) {
                    try { $out = @(& $Body) -join ','; "$Name|ok|$out" }
                    catch { "$Name|error|" + $_.Exception.Message }
                }
                function Notice([string]$Relative) { Read-StoreExtensionNotice -Path (Join-Path $dir $Relative) }
                Try-Case 'good' { (Notice 'in\@@ID@@-NOTICES.txt').Name }
                Try-Case 'bom' { (Notice 'in\@@ID@@-bom.txt').Name }
                foreach ($name in 'empty', 'big', 'binary', 'latin', 'blank') {
                    Try-Case $name { $null = Notice ('in\@@ID@@-' + $name + '.txt') }
                }
                Try-Case 'badname' { $null = Notice 'in\bad name.txt' }
                Try-Case 'markdown' { Resolve-StoreExtensionNoticePath -Path (Join-Path $dir 'in\@@ID@@-readme.md') | Out-Null }
                Try-Case 'plan' { (Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'in\@@ID@@-NOTICES.txt'), (Notice 'in\@@ID@@.txt'))).Files.Count }
                Try-Case 'none-needed' { (Get-StoreExtensionNoticePlan).Files.Count }
                Try-Case 'missing' { Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @() | Out-Null }
                Try-Case 'stray' { Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'in\@@ID@@-NOTICES.txt'), (Notice 'in\RFiDGear.Extensions.Other-NOTICES.txt')) | Out-Null }
                Try-Case 'prefix' { Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'in\@@ID@@-NOTICES.txt'), (Notice 'in\RFiDGear.Extensions.SampleX-NOTICES.txt')) | Out-Null }
                Try-Case 'noextension' { Get-StoreExtensionNoticePlan -Notice @((Notice 'in\@@ID@@-NOTICES.txt')) | Out-Null }
                Try-Case 'samenamedifferent' { Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'one\@@ID@@-same.txt'), (Notice 'two\@@ID@@-same.txt')) | Out-Null }
                Try-Case 'samenamesame' { (Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'one\@@ID@@-same.txt'), (Notice 'three\@@ID@@-same.txt'))).Files.Count }
                Try-Case 'underwork' { Resolve-StoreExtensionNoticePath -Path (Join-Path $dir 'work\@@ID@@-inwork.txt') -NotUnder (Join-Path $dir 'work') | Out-Null }
                Try-Case 'folder' { @(Resolve-StoreExtensionNoticePath -Path (Join-Path $dir 'folder') -NotUnder (Join-Path $dir 'elsewhere')).Count }
                Try-Case 'nopath' { @(Resolve-StoreExtensionNoticePath).Count }
                Try-Case 'request' { @(Get-StoreExtensionNoticeRequest -Path @('a.txt', ' ', 'b.txt')).Count }
                Try-Case 'written' {
                    $plan = Get-StoreExtensionNoticePlan -Extension @($sample) -Notice @((Notice 'in\@@ID@@-NOTICES.txt'))
                    Write-StoreExtensionNoticePlan -Plan $plan -Destination '@@DESTINATION@@'
                    Get-StoreExtensionNoticeRequiredFile -Plan $plan
                }
                """.Replace("@@SCRIPT@@", Quote(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear.Store", "Packaging", "StoreExtensions.ps1")), StringComparison.Ordinal)
                .Replace("@@DIR@@", Quote(_root), StringComparison.Ordinal)
                .Replace("@@ID@@", Id, StringComparison.Ordinal)
                .Replace("@@DESTINATION@@", Quote(destination), StringComparison.Ordinal));

            // What each refused case must say, as a part of the message; the message names the file or the extension.
            var refused = new Dictionary<string, string>
            {
                ["empty"] = "is empty",
                ["big"] = "larger than 2 MB",
                ["binary"] = "zero byte",
                ["latin"] = "not valid UTF-8",
                ["blank"] = "no text",
                ["badname"] = "plain file name",
                ["markdown"] = "not a notice file",
                ["missing"] = "has no notice file",
                ["stray"] = "belongs to none of the extensions",
                ["prefix"] = "belongs to none of the extensions",
                ["noextension"] = "no extension was passed",
                ["samenamedifferent"] = "different content",
                ["underwork"] = "work folder",
            };

            foreach (var shell in PowerShellHost.Shells())
            {
                if (Directory.Exists(destination))
                {
                    Directory.Delete(destination, recursive: true);
                }

                var results = PowerShellHost.Run(shell, script)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(line => line.Contains('|', StringComparison.Ordinal))
                    .Select(line => line.Split('|', 3))
                    .ToDictionary(parts => parts[0], parts => (Outcome: parts[1], Text: parts.Length > 2 ? parts[2] : string.Empty));

                Assert.True(results.Count >= 22, shell + " answered " + results.Count + " cases.");

                // A good file is taken (also with a byte order mark), and its name is what the build writes.
                Assert.Equal("ok", results["good"].Outcome);
                Assert.Equal(Id + "-NOTICES.txt", results["good"].Text);
                Assert.Equal("ok", results["bom"].Outcome);

                foreach (var (name, reason) in refused)
                {
                    Assert.True(results[name].Outcome == "error", shell + ": '" + name + "' was not refused.");
                    Assert.Contains(reason, results[name].Text, StringComparison.Ordinal);
                }

                // A file that is refused names itself; an extension without a file names the extension and how to give it one.
                Assert.Contains("-empty.txt", results["empty"].Text, StringComparison.Ordinal);
                Assert.Contains(Id, results["missing"].Text, StringComparison.Ordinal);
                Assert.Contains("-ExtensionNotice", results["missing"].Text, StringComparison.Ordinal);
                Assert.Contains("RFiDGear.Extensions.Other-NOTICES.txt", results["stray"].Text, StringComparison.Ordinal);
                Assert.Contains("Card Check Assistant", results["stray"].Text, StringComparison.Ordinal);

                // Two files for one extension are both taken; no extension and no file is a plan of nothing; the same name with the
                // same content (given twice) is written once.
                Assert.Equal("2", results["plan"].Text);
                Assert.Equal("0", results["none-needed"].Text);
                Assert.Equal("1", results["samenamesame"].Text);

                // A folder gives its *.txt files only; nothing asked for is nothing; blank entries of the request are dropped.
                Assert.Equal("1", results["folder"].Text);
                Assert.Equal("0", results["nopath"].Text);
                Assert.Equal("2", results["request"].Text);

                // What is written is the content that was checked, under its name, and the package folder is required to hold it.
                Assert.Equal("ok", results["written"].Outcome);
                Assert.Equal("Licenses\\extensions\\" + Id + "-NOTICES.txt", results["written"].Text);
                Assert.Equal(
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Sample 1.0: MIT license, used for the sample."))),
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(destination, Id + "-NOTICES.txt")))));
            }
        }
    }
}