using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The tag of a release. The version of the program has four parts and the last one is always 0 (the MSI and the bundle want four,
    /// the Store keeps the fourth for itself), so a release advances x.y.z, and that is its tag: 2.1.2.0 is v2.1.2. The release scripts
    /// derive the tag, the title and the changelog link from the version, and stop when the version is not x.y.z.0 or is not higher than
    /// the one of the release before it.
    /// </summary>
    public sealed class ReleaseTagTests
    {
        private static string Common() => Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGearBundleSetup", "Release.Common.ps1");

        private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(DotNetTool.RepositoryRoot(), Path.Combine(parts)));

        private static string RunCases(string shell, string folder)
        {
            var script = Path.Combine(folder, "cases.ps1");
            File.WriteAllText(script, """
                $ErrorActionPreference = 'Stop'
                . '@@COMMON@@'
                function Show([string]$Label, [scriptblock]$Body) {
                    try { "$Label = " + (@(& $Body) -join ',') } catch { "$Label = ERROR: " + $_.Exception.Message }
                }
                foreach ($v in '2.1.1.0', '2.1.2.0', '2.1.0.0', '3.0.0.0', '2.0.10.0', '2.0.4.1') { Show "tag $v" { Get-ReleaseTag $v } }
                Show 'advance 2.1.2.0 after 2.1.1.0' { Assert-ReleaseVersion -Version '2.1.2.0' -Previous '2.1.1.0'; 'ok' }
                Show 'advance 2.2.0.0 after 2.1.9.0' { Assert-ReleaseVersion -Version '2.2.0.0' -Previous '2.1.9.0'; 'ok' }
                Show 'advance 3.0.0.0 after 2.9.9.0' { Assert-ReleaseVersion -Version '3.0.0.0' -Previous '2.9.9.0'; 'ok' }
                Show 'advance without a previous' { Assert-ReleaseVersion -Version '2.1.2.0'; 'ok' }
                Show 'four parts 2.1.1.1' { Assert-ReleaseVersion -Version '2.1.1.1' -Previous '2.1.1.0'; 'ok' }
                Show 'three parts 2.1.2' { Assert-ReleaseVersion -Version '2.1.2' -Previous '2.1.1.0'; 'ok' }
                Show 'same 2.1.1.0' { Assert-ReleaseVersion -Version '2.1.1.0' -Previous '2.1.1.0'; 'ok' }
                Show 'back 2.1.0.0' { Assert-ReleaseVersion -Version '2.1.0.0' -Previous '2.1.1.0'; 'ok' }
                $notes = "Version 2.1.2.0`n-----`nNew:`n- x`n`nVersion 2.1.1.0`n-----`n- y`n`nVersion 2.1.0.0`n-----`n- z`n"
                Show 'previous of 2.1.2.0' { Get-PreviousReleaseVersion -Notes $notes -Version '2.1.2.0' }
                Show 'previous when the notes lack 2.1.3.0' { Get-PreviousReleaseVersion -Notes $notes -Version '2.1.3.0' }
                Show 'previous with one entry' { Get-PreviousReleaseVersion -Notes "Version 2.1.2.0`n" -Version '2.1.2.0' }
                $ErrorActionPreference = 'Continue'
                $tagRepository = Join-Path ([IO.Path]::GetTempPath()) ('rfidgear-tags-' + [guid]::NewGuid().ToString('N'))
                $null = git init -q $tagRepository 2>&1
                $null = git -C $tagRepository -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false commit -q --allow-empty -m first 2>&1
                $null = git -C $tagRepository tag v2.1.1 2>&1
                $ErrorActionPreference = 'Stop'
                $realRoot = $script:RepositoryRoot
                $script:RepositoryRoot = $tagRepository
                Show 'published 2.1.1.0' { Assert-ReleaseNotPublished -Version '2.1.1.0'; 'ok' }
                Show 'published 2.1.1.0 in a trial' { Assert-ReleaseNotPublished -Version '2.1.1.0' -Trial 3>$null; 'ok' }
                Show 'not published 2.1.2.0' { Assert-ReleaseNotPublished -Version '2.1.2.0'; 'ok' }
                # a release made on GitHub is not in the clone before the next fetch: the tag is on origin only
                $ErrorActionPreference = 'Continue'
                $originRepository = Join-Path ([IO.Path]::GetTempPath()) ('rfidgear-origin-' + [guid]::NewGuid().ToString('N'))
                $cloneRepository = Join-Path ([IO.Path]::GetTempPath()) ('rfidgear-clone-' + [guid]::NewGuid().ToString('N'))
                $null = git clone -q --bare $tagRepository $originRepository 2>&1
                $null = git clone -q $originRepository $cloneRepository 2>&1
                $null = git -C $cloneRepository tag -d v2.1.1 2>&1
                $ErrorActionPreference = 'Stop'
                $script:RepositoryRoot = $cloneRepository
                Show 'tag in the clone' { @(git -C $script:RepositoryRoot tag --list v2.1.1).Count }
                Show 'published on origin only 2.1.1.0' { Assert-ReleaseNotPublished -Version '2.1.1.0'; 'ok' }
                Show 'published on origin only 2.1.1.0 in a trial' { Assert-ReleaseNotPublished -Version '2.1.1.0' -Trial 3>$null; 'ok' }
                Show 'free on origin 2.1.2.0' { Assert-ReleaseNotPublished -Version '2.1.2.0'; 'ok' }
                $script:RepositoryRoot = $realRoot
                Remove-Item -LiteralPath $tagRepository, $originRepository, $cloneRepository -Recurse -Force -ErrorAction SilentlyContinue
                Show 'repository' { Get-ReleaseVersion }
                """.Replace("@@COMMON@@", Common().Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal));

            return PowerShellHost.Run(shell, script);
        }

        [Fact]
        public void TheTagHasThreeParts_AndAReleaseMustAdvanceIt_InBothShells()
        {
            var folder = Directory.CreateTempSubdirectory("rfidgear-release-tag-").FullName;
            var repositoryVersion = XDocument.Load(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "RFiDGear.csproj")).Descendants("AssemblyVersion").Single().Value;

            try
            {
                foreach (var shell in PowerShellHost.Shells())
                {
                    var lines = RunCases(shell, folder).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    string Line(string label) => Assert.Single(lines, line => line.StartsWith(label + " =", StringComparison.Ordinal));

                    // The tag is the version without its fourth part; the releases before 2.1.0 were tagged with four.
                    Assert.Equal("tag 2.1.1.0 = v2.1.1", Line("tag 2.1.1.0"));
                    Assert.Equal("tag 2.1.2.0 = v2.1.2", Line("tag 2.1.2.0"));
                    Assert.Equal("tag 2.1.0.0 = v2.1.0", Line("tag 2.1.0.0"));
                    Assert.Equal("tag 3.0.0.0 = v3.0.0", Line("tag 3.0.0.0"));
                    Assert.Equal("tag 2.0.10.0 = v2.0.10.0", Line("tag 2.0.10.0"));
                    Assert.Equal("tag 2.0.4.1 = v2.0.4.1", Line("tag 2.0.4.1"));

                    // A release is x.y.z.0 and a new x.y.z.
                    foreach (var accepted in new[] { "advance 2.1.2.0 after 2.1.1.0", "advance 2.2.0.0 after 2.1.9.0", "advance 3.0.0.0 after 2.9.9.0", "advance without a previous" })
                    {
                        Assert.Equal(accepted + " = ok", Line(accepted));
                    }

                    foreach (var wrongForm in new[] { "four parts 2.1.1.1", "three parts 2.1.2" })
                    {
                        Assert.Contains("ERROR:", Line(wrongForm), StringComparison.Ordinal);
                        Assert.Contains("x.y.z.0", Line(wrongForm), StringComparison.Ordinal);
                    }

                    foreach (var notAdvanced in new[] { "same 2.1.1.0", "back 2.1.0.0" })
                    {
                        Assert.Contains("ERROR:", Line(notAdvanced), StringComparison.Ordinal);
                        Assert.Contains("does not advance the tag", Line(notAdvanced), StringComparison.Ordinal);
                    }

                    Assert.Contains("(v2.1.1)", Line("same 2.1.1.0"), StringComparison.Ordinal);

                    // A version whose tag exists is published: a release of it is refused, a trial says so and goes on.
                    Assert.Contains("ERROR:", Line("published 2.1.1.0"), StringComparison.Ordinal);
                    Assert.Contains("v2.1.1 exists already", Line("published 2.1.1.0"), StringComparison.Ordinal);
                    Assert.Equal("published 2.1.1.0 in a trial = ok", Line("published 2.1.1.0 in a trial"));
                    Assert.Equal("not published 2.1.2.0 = ok", Line("not published 2.1.2.0"));

                    // A release made on GitHub is not in the clone before the next fetch: the tag that is on origin only counts as well.
                    Assert.Equal("tag in the clone = 0", Line("tag in the clone"));
                    Assert.Contains("ERROR:", Line("published on origin only 2.1.1.0"), StringComparison.Ordinal);
                    Assert.Contains("v2.1.1 exists already", Line("published on origin only 2.1.1.0"), StringComparison.Ordinal);
                    Assert.Equal("published on origin only 2.1.1.0 in a trial = ok", Line("published on origin only 2.1.1.0 in a trial"));
                    Assert.Equal("free on origin 2.1.2.0 = ok", Line("free on origin 2.1.2.0"));

                    // The release before: the first version of the notes that is not this one.
                    Assert.Equal("previous of 2.1.2.0 = 2.1.1.0", Line("previous of 2.1.2.0"));
                    Assert.Equal("previous when the notes lack 2.1.3.0 = 2.1.2.0", Line("previous when the notes lack 2.1.3.0"));
                    Assert.Equal("previous with one entry =", Line("previous with one entry").TrimEnd());

                    // The repository itself is always in a state that a release can be made from (this is the guard of Get-ReleaseVersion).
                    Assert.Equal("repository = " + repositoryVersion, Line("repository"));
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void EveryReleaseScript_GoesThroughTheGuard_AndThePackScriptNamesTheTagWithThreeParts()
        {
            var common = Read("RFiDGearBundleSetup", "Release.Common.ps1");

            // Get-ReleaseVersion holds the guard of the form and of the advance (the next lines say who calls it) ...
            var function = common.Substring(common.IndexOf("function Get-ReleaseVersion", StringComparison.Ordinal));
            function = function.Substring(0, function.IndexOf("\nfunction ", 10, StringComparison.Ordinal));
            Assert.Contains("Assert-ReleaseVersion -Version $host_ -Previous (Get-PreviousReleaseVersion", function, StringComparison.Ordinal);

            // ... and so does the step that signs, and the script that runs all of them, before anything is built or signed.
            foreach (var script in new[] { "Make-Release.ps1", "Build-Release.ps1", "Sign-Release.ps1", "Pack-Release.ps1" })
            {
                var source = Read("RFiDGearBundleSetup", script);
                Assert.Contains("Get-ReleaseVersion", source, StringComparison.Ordinal);
                Assert.Contains("Assert-ReleaseNotPublished", source, StringComparison.Ordinal);
            }

            // A trial (the switches that say "this is not a release") only warns; signing has no trial.
            Assert.Contains("Assert-ReleaseNotPublished -Version $version -Trial:$AllowDirty", Read("RFiDGearBundleSetup", "Build-Release.ps1"), StringComparison.Ordinal);
            Assert.Contains("Assert-ReleaseNotPublished -Version $version -Trial:$AllowUnsigned", Read("RFiDGearBundleSetup", "Pack-Release.ps1"), StringComparison.Ordinal);
            Assert.DoesNotContain("-Trial", Read("RFiDGearBundleSetup", "Sign-Release.ps1"), StringComparison.Ordinal);

            // The tag, the title and the changelog link are made from the version by the one function: never "v" + the four-part version.
            var pack = Read("RFiDGearBundleSetup", "Pack-Release.ps1");
            Assert.Contains("$tag = Get-ReleaseTag $version", pack, StringComparison.Ordinal);
            Assert.Contains("$previousTag = Get-ReleaseTag $previous", pack, StringComparison.Ordinal);
            Assert.Contains("compare/$previousTag...$tag", pack, StringComparison.Ordinal);
            Assert.Contains("tag $tag, title 'RFiDGear $tag'", pack, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"compare/v\$|tag v\$version|RFiDGear v\$", pack);
        }
    }
}
