using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using RedCell.Diagnostics.Update;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// What a release is made from: the version of the host, of the setup bundle and of the update manifest are written by
    /// hand in three files, and the installed programs find a new release by that manifest. These tests read the real files of
    /// the repository, so a release cannot be built with a version that differs between them, or with a manifest that the
    /// update check cannot read or would not accept.
    /// </summary>
    public sealed class ReleaseManifestTests
    {
        private static string Read(params string[] path) => File.ReadAllText(Path.Combine(new[] { DotNetTool.RepositoryRoot() }.Concat(path).ToArray()));

        private static string ManifestText => Read("RFiDGear", "update.xml");

        [Fact]
        public void TheVersionOfTheHost_TheBundleAndTheManifest_AreTheSame()
        {
            var host = XDocument.Parse(Read("RFiDGear", "RFiDGear.csproj")).Descendants("AssemblyVersion").Single().Value;
            var bundle = Regex.Match(Read("RFiDGearBundleSetup", "Bundle.wxs"), "<\\?define VersionNumber=\"([0-9.]+)\" \\?>");
            var manifest = new Manifest(ManifestText).Version;

            Assert.True(bundle.Success, "the bundle does not define its VersionNumber");
            Assert.Equal(host, bundle.Groups[1].Value);
            Assert.Equal(host, manifest?.ToString());
        }

        [Fact]
        public void TheManifest_IsStrictXml_AndHasWhatTheUpdateCheckAsksFor()
        {
            // The program reads a manifest that is not well-formed too (it escapes a stray ampersand), but other tools do not.
            Assert.NotNull(XDocument.Parse(ManifestText).Root);

            var manifest = new Manifest(ManifestText);

            Assert.Equal(new[] { "update.zip" }, manifest.Payloads);
            Assert.Equal("https://github.com/c3rebro/RFiDGear/releases/latest/download/update.xml", manifest.RemoteConfigUri);
            Assert.Equal("https://github.com/c3rebro/RFiDGear/releases/latest/download/", manifest.BaseUri);

            // A program offers an update only when the token of the manifest equals its own: a new token would cut every
            // installed version off from this release.
            Assert.Equal("D68EF3A7-E787-4CC4-B020-878BA649B4DC", manifest.SecurityToken);
        }

        [Fact]
        public void TheUpdateText_StartsWithTheNoticeForThe32BitWindows_BeforeTheNotesOfAnyVersion()
        {
            // An installed 2.1.x on a 32-bit Windows is offered 2.2.0 (the updater has no platform logic: one update.zip for everybody) and the
            // bundle cannot install it there. Every installed program shows the whole text in its update dialog, so the warning is the first
            // thing in it, before the usage information and before the heading of any version (the release tools read the headings).
            var text = new Manifest(ManifestText).VersionInfoText;
            var heading = Regex.Match(text, @"(?m)^Version [0-9.]+\s*$");

            Assert.StartsWith("!!! 32-BIT WINDOWS", text.TrimStart(), StringComparison.Ordinal);
            Assert.Contains("64-bit Windows only", text, StringComparison.Ordinal);
            Assert.Contains("64-Bit-Windows", text, StringComparison.Ordinal);
            Assert.True(heading.Success && text.IndexOf("32-BIT WINDOWS", StringComparison.Ordinal) < heading.Index, "the notice has to come before the first version heading");
        }
        [Fact]
        public void TheBundle_LetsTheRFiDGearMsisShowTheirOwnWizard_SoThatTheFolderAndTheLicenseCanBeChosen()
        {
            // The bundle has no page for what the MSI asks: the Welcome and license pages, the install folder, the Start-menu
            // shortcut. A package that does not show its own dialogs is installed silently, with the defaults.
            var packages = XDocument.Parse(Read("RFiDGearBundleSetup", "Bundle.wxs")).Descendants()
                .Where(element => element.Name.LocalName == "MsiPackage" && ((string?)element.Attribute("Id") ?? string.Empty).StartsWith("RFiDGear_", StringComparison.Ordinal))
                .ToList();

            Assert.Equal(new[] { "RFiDGear_x64_de", "RFiDGear_x64_en" }, packages.Select(package => (string)package.Attribute("Id")!).OrderBy(id => id, StringComparer.Ordinal).ToArray());   // 64-bit only, German and English
            Assert.All(packages, package => Assert.Equal("yes", (string?)package.Attribute("DisplayInternalUI")));
        }

        [Fact]
        public void TheSetup_IsFor64BitWindowsOnly_AndTheBundleStopsCleanlyOnA32BitWindows()
        {
            // RFiDGear 2.2 dropped 32-bit support (Windows 11 has no 32-bit edition, and LibLogicalAccess never worked in a 32-bit process).
            // The bundle itself stays a 32-bit exe (the Burn engine, which runs on every Windows and finds the installed 2.1.x bundle) and
            // says so with a condition instead of failing in the chain; the installed version stays as it is.
            var bundle = Read("RFiDGearBundleSetup", "Bundle.wxs");
            var condition = XDocument.Parse(bundle).Descendants().Single(element => element.Name.LocalName == "Condition" && element.Name.NamespaceName.EndsWith("BalExtension", StringComparison.Ordinal));

            Assert.Equal("VersionNT64", condition.Value.Trim());
            Assert.DoesNotContain("x86", string.Concat(XDocument.Parse(bundle).Descendants("{http://schemas.microsoft.com/wix/2006/wi}Chain").Descendants().Attributes().Select(attribute => attribute.Value)), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("win-x86", Read("RFiDGearBundleSetup", "dotnet-runtime.json"), StringComparison.Ordinal);
            // The tracked files of the 32-bit MSI project, not its folder: a checkout that once built the 32-bit MSI keeps the ignored bin and obj
            // folders of it, and the folder would still be there.
            Assert.False(File.Exists(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGearSetup", "RFiDGear_Setup_x86", "RFiDGearSetup_x86.wixproj")));
            Assert.False(File.Exists(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGearSetup", "RFiDGear_Setup_x86", "Product.wxs")));
            Assert.False(File.Exists(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGearBundleSetup", "runtime", "vcredist_x86.exe")));

            // The HID driver 2.3.4.121 of the Omnikey 5422 answers 6E00 to a SELECT that follows a SELECT; Windows' own CCID driver does not.
            // (Built from the numbers: a string like "2.3.4.121" looks like an IP address to the static analysis.)
            var driverVersion = new Version(2, 3, 4, 121).ToString();
            var attributes = string.Concat(XDocument.Parse(bundle).Descendants().Attributes().Select(attribute => attribute.Value));
            Assert.DoesNotContain(driverVersion, attributes, StringComparison.Ordinal);
            Assert.DoesNotContain("5422", attributes, StringComparison.Ordinal);
        }

        [Fact]
        public void TheInstallers_CarryNoExtension_BecauseThePackagesAreADownloadOfTheRelease()
        {
            // The free edition ships without extensions: the Card Check Assistant is attached to the release as a package (.rfext) and
            // the Store edition carries it itself. An extension feature in an MSI would put files into ProgramData\RFiDGear\Extensions
            // again, and the next upgrade would delete them.
            foreach (var architecture in new[] { "x64" })
            {
                var folder = "RFiDGear_Setup_" + architecture;
                var product = Read("RFiDGearSetup", folder, "Product.wxs");
                var project = Read("RFiDGearSetup", folder, "RFiDGearSetup_" + architecture + ".wixproj");

                Assert.DoesNotContain("Feature Id=\"CardCheckAssistant\"", product, StringComparison.Ordinal);
                Assert.DoesNotContain("Feature Id=\"Plugins\"", product, StringComparison.Ordinal);
                Assert.DoesNotContain("RFiDGear.Extensions", product, StringComparison.Ordinal);
                Assert.DoesNotContain("RFiDGear.Extensions", project, StringComparison.Ordinal);
                Assert.DoesNotContain("CardCheckReleaseDir", project, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void TheReleaseScript_StagesTheExtensionPackagesOutsideTheOutputFolder_WhichItDeletesBeforeItCopiesThem()
        {
            // OutDir is deleted and made again after the builds. A staging folder inside it (the folder release of the repository is a
            // possible OutDir) would take the freshly built packages with it, and the copy into OutDir\extension would then fail.
            var script = Read("RFiDGearBundleSetup", "Build-Release.ps1");

            Assert.Matches(@"(?m)^\$extensionWork\s*=\s*Join-Path \(\[System\.IO\.Path\]::GetTempPath\(\)\)", script);
            Assert.DoesNotContain("_extension-work", script, StringComparison.Ordinal);
        }

        [Fact]
        public void TheInstallersShowTheLicenseOfTheRepository_WhichIsMit()
        {
            // The bundle and both MSIs read the one file Resources\license.rtf. It holds the text of LICENSE; the bundle used to show the
            // GNU GPL and the MSI an old license agreement, which said that a fee is due and that derivative works are not allowed.
            string Words(string text) => Regex.Replace(text, @"\s+", " ").Trim();

            var license = Read("LICENSE");
            var plainRtf = Regex.Replace(Read("RFiDGear", "Resources", "license.rtf"), @"\\[a-z]+-?\d* ?|[{}]", " ");

            Assert.StartsWith("MIT License", license.TrimStart(), StringComparison.Ordinal);
            Assert.Contains(Words(license), Words(plainRtf), StringComparison.Ordinal);

            var bundle = Read("RFiDGearBundleSetup", "Bundle.wxs");
            Assert.Contains("Resources\\license.rtf", bundle, StringComparison.Ordinal);
            Assert.DoesNotContain("gpl_v3", bundle, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "Resources", "gpl_v3_license.rtf")));
        }

        [Fact]
        public void TheNewestNotesOfTheManifest_AreThoseOfItsVersion()
        {
            var manifest = new Manifest(ManifestText);
            var newest = Regex.Match(manifest.VersionInfoText, @"^Version ([0-9.]+)\s*$", RegexOptions.Multiline);

            Assert.True(newest.Success, "the notes hold no 'Version x.y.z.w' heading");
            Assert.Equal(manifest.Version!.ToString(), newest.Groups[1].Value);
        }
    }
}
