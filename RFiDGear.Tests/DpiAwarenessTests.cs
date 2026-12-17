using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The program is per-monitor DPI aware (version 2): its window is drawn at the scaling of the monitor it is on, and again when it is moved
    /// to a monitor with another scaling. Without the entry in the manifest of the exe a WPF program is system DPI aware, which Windows scales up
    /// (blurred) on every monitor other than the main one, and which the Windows App Certification Kit warns about.
    /// </summary>
    public sealed class DpiAwarenessTests
    {
        private static readonly XNamespace Legacy = "http://schemas.microsoft.com/SMI/2005/WindowsSettings";
        private static readonly XNamespace Modern = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";

        private static string ManifestFile() => Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "Properties", "app.manifest");

        [Fact]
        public void TheManifestSource_DeclaresPerMonitorV2_AndPerMonitorForTheBuildsThatDoNotKnowIt()
        {
            // Parsed as XML, so a template that is only commented out does not count.
            var settings = Assert.Single(XDocument.Load(ManifestFile()).Descendants().Where(element => element.Name.LocalName == "windowsSettings"));

            // Windows takes the first value of dpiAwareness that it knows; the old element is for the Windows 10 builds before 1703.
            Assert.Equal("PerMonitorV2,PerMonitor", (string?)settings.Element(Modern + "dpiAwareness"));
            Assert.Equal("true/pm", (string?)settings.Element(Legacy + "dpiAware"));
        }

        [Fact]
        public void TheProject_UsesThatManifest()
        {
            var project = XDocument.Load(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "RFiDGear.csproj"));

            Assert.Equal(@"Properties\app.manifest", Assert.Single(project.Descendants("ApplicationManifest")).Value);
        }

        [Fact]
        public void TheBuiltProgram_CarriesTheEntryInTheManifestInsideItsFile()
        {
            // The apphost that the build makes next to RFiDGear.dll: the manifest is a resource of this file, which is what Windows reads.
            var exe = Path.Combine(Path.GetDirectoryName(typeof(App).Assembly.Location)!, "RFiDGear.exe");
            Assert.True(File.Exists(exe), "RFiDGear.exe is not next to RFiDGear.dll: " + exe);

            var manifest = ManifestResource.Read(exe);

            Assert.Contains("PerMonitorV2", manifest, StringComparison.Ordinal);
            Assert.Matches(@"<dpiAwareness[^>]*>PerMonitorV2,PerMonitor</dpiAwareness>", manifest);
        }

        /// <summary>Reads the manifest resource (type 24, id 1) of an executable without running it.</summary>
        private static class ManifestResource
        {
            private const uint LoadLibraryAsDataFile = 0x2;
            private const int ManifestType = 24;
            private const int ManifestId = 1;

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern IntPtr LoadLibraryEx(string file, IntPtr unused, uint flags);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LockResource(IntPtr resource);

            [DllImport("kernel32.dll")]
            private static extern uint SizeofResource(IntPtr module, IntPtr resource);

            [DllImport("kernel32.dll")]
            private static extern bool FreeLibrary(IntPtr module);

            internal static string Read(string path)
            {
                var module = LoadLibraryEx(path, IntPtr.Zero, LoadLibraryAsDataFile);
                Assert.NotEqual(IntPtr.Zero, module);

                try
                {
                    var resource = FindResource(module, (IntPtr)ManifestId, (IntPtr)ManifestType);
                    Assert.NotEqual(IntPtr.Zero, resource);

                    var bytes = new byte[SizeofResource(module, resource)];
                    Marshal.Copy(LockResource(LoadResource(module, resource)), bytes, 0, bytes.Length);

                    return Encoding.UTF8.GetString(bytes);
                }
                finally
                {
                    FreeLibrary(module);
                }
            }
        }
    }
}
