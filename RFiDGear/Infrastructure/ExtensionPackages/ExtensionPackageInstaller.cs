#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RFiDGear.Infrastructure.ExtensionPackages
{
    /// <summary>Who the Authenticode signature of a file names, and whether the signature holds.</summary>
    /// <param name="Name">The name of the signer, as the certificate gives it.</param>
    /// <param name="SignatureValid">
    /// Whether the signature was checked by the operating system and holds: it belongs to the content of the file and the
    /// certificate chains to a root that this PC trusts. When it does not, the file may have been changed after it was signed.
    /// </param>
    internal sealed record SignerInfo(string Name, bool SignatureValid);

    /// <summary>
    /// A package that is unpacked, checked and ready to be moved into place: what the person is asked about before it is.
    /// It owns a folder that is removed by <see cref="ExtensionPackageInstaller.Discard"/> or moved by
    /// <see cref="ExtensionPackageInstaller.Commit"/>.
    /// </summary>
    /// <param name="Manifest">What the package says about itself.</param>
    /// <param name="StagingFolder">The folder the files were written to.</param>
    /// <param name="InstalledVersion">The version of the extension that is used now (the machine-wide or the user's, the higher); <c>null</c> when it is not installed.</param>
    /// <param name="Signer">Who signed the extension's assembly; <c>null</c> when it is not signed.</param>
    internal sealed record StagedExtension(ExtensionPackageManifest Manifest, string StagingFolder, Version? InstalledVersion, SignerInfo? Signer);

    /// <summary>An extension that was installed for the current user from a package, as the uninstall lists it.</summary>
    /// <param name="Id">The id of the extension: the name of its assembly.</param>
    /// <param name="Version">The newest version that is installed for the user; <c>null</c> when the name of its folder is no version.</param>
    /// <param name="AlsoForAllUsers">Whether a copy of the extension is installed for all users (in the folder of the program) as well: that one stays when this one goes.</param>
    internal sealed record InstalledExtension(string Id, Version? Version, bool AlsoForAllUsers);

    /// <summary>What an uninstall came to.</summary>
    internal enum ExtensionRemoval
    {
        /// <summary>Every version of the extension is marked: it is removed when RFiDGear starts the next time, and it works until then.</summary>
        Marked = 0,

        /// <summary>The user has no such extension installed (nothing was changed).</summary>
        NotInstalled = 1,

        /// <summary>No version folder could be marked (the folder cannot be written): nothing was changed and the extension stays.</summary>
        CannotWrite = 2,

        /// <summary>Some version folders are marked and some could not be: the marked versions go at the next start, the others stay and are used then.</summary>
        Partly = 3,
    }

    /// <summary>What preparing a package came to: the staged extension, or the one reason it cannot be installed.</summary>
    /// <param name="Staged">The staged extension; <c>null</c> when there is a problem.</param>
    /// <param name="Problem">Why not; <c>null</c> when there is a staged extension.</param>
    internal sealed record PrepareResult(StagedExtension? Staged, ExtensionPackageProblem? Problem);

    /// <summary>
    /// Installs an extension package for the user, in two steps so that the person can look before anything is in place:
    /// <see cref="Prepare(string)"/> reads the package, checks it against this RFiDGear and the extension that is installed,
    /// and unpacks it into a staging folder; <see cref="Commit"/> moves that folder to its version folder, in one rename.
    /// Nothing else is written, nothing is executed, and an existing version folder is never touched: the extension that RFiDGear
    /// has loaded is a file that is open, and a new version is used from the next start.
    /// </summary>
    internal sealed class ExtensionPackageInstaller
    {
        private readonly string _userRoot;
        private readonly string _machineFolder;
        private readonly Version _hostVersion;
        private readonly Func<string, Version?> _versionOf;
        private readonly Func<string, SignerInfo?> _signerOf;
        private readonly string _hostPlatform;

        /// <summary>Creates the installer.</summary>
        /// <param name="userRoot">The user's root for installed extensions.</param>
        /// <param name="machineFolder">The machine-wide extensions folder, to know which version is installed there.</param>
        /// <param name="hostVersion">The version of this RFiDGear.</param>
        /// <param name="versionOf">Reads the file version of an assembly; the file's own by default.</param>
        /// <param name="signerOf">Reads who signed a file; the Authenticode signature of the file by default.</param>
        /// <param name="hostPlatform">The platform of this RFiDGear (<c>x64</c>); that of the running process by default.</param>
        /// <exception cref="ArgumentException"><paramref name="userRoot"/> is blank.</exception>
        public ExtensionPackageInstaller(
            string userRoot,
            string machineFolder,
            Version hostVersion,
            Func<string, Version?>? versionOf = null,
            Func<string, SignerInfo?>? signerOf = null,
            string? hostPlatform = null)
        {
            if (string.IsNullOrWhiteSpace(userRoot))
            {
                throw new ArgumentException("There is no folder to install to.", nameof(userRoot));
            }

            _userRoot = userRoot;
            _machineFolder = machineFolder ?? string.Empty;
            _hostVersion = hostVersion ?? throw new ArgumentNullException(nameof(hostVersion));
            _versionOf = versionOf ?? ExtensionPackageLayout.FileVersionOf;
            _signerOf = signerOf ?? ReadSigner;
            _hostPlatform = string.IsNullOrWhiteSpace(hostPlatform) ? RuntimeInformation.ProcessArchitecture.ToString() : hostPlatform!;
        }

        /// <summary>Reads a package from a file and prepares it.</summary>
        /// <param name="packagePath">The package.</param>
        /// <returns>The staged extension, or why it cannot be installed.</returns>
        public PrepareResult Prepare(string packagePath)
        {
            var read = ExtensionPackageReader.Read(packagePath);
            return read.Package == null ? new PrepareResult(null, read.Problem) : Prepare(read.Package);
        }

        /// <summary>Checks a package that was read against this RFiDGear and what is installed, and unpacks it.</summary>
        /// <param name="package">The package.</param>
        /// <returns>The staged extension, or why it cannot be installed.</returns>
        public PrepareResult Prepare(ExtensionPackage package)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            var manifest = package.Manifest;
            if (manifest.MinHostVersion != null && Normalized(manifest.MinHostVersion) > Normalized(_hostVersion))
            {
                return new PrepareResult(null, ExtensionPackageProblem.HostTooOld);
            }

            if (!FitsThisPlatform(manifest.Platform))
            {
                return new PrepareResult(null, ExtensionPackageProblem.WrongPlatform);
            }

            var installed = InstalledVersion(manifest.Id);
            if (installed != null && Normalized(manifest.Version) <= Normalized(installed))
            {
                return new PrepareResult(null, Normalized(manifest.Version) == Normalized(installed) ? ExtensionPackageProblem.AlreadyInstalled : ExtensionPackageProblem.NotNewer);
            }

            var staging = Path.Combine(_userRoot, ExtensionPackageLayout.StagingFolderName, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                foreach (var file in package.Files)
                {
                    // The names were checked as plain file names when the manifest was read; this is the second look.
                    if (!string.Equals(Path.GetFileName(file.Name), file.Name, StringComparison.Ordinal))
                    {
                        TryDeleteFolder(staging);
                        return new PrepareResult(null, ExtensionPackageProblem.BadFileName);
                    }

                    File.WriteAllBytes(Path.Combine(staging, file.Name), file.Content);
                }

                var main = Path.Combine(staging, manifest.MainAssemblyName);
                var fileVersion = _versionOf(main);
                if (fileVersion == null || Normalized(fileVersion) != Normalized(manifest.Version))
                {
                    TryDeleteFolder(staging);
                    return new PrepareResult(null, ExtensionPackageProblem.VersionMismatch);
                }

                return new PrepareResult(new StagedExtension(manifest, staging, installed, _signerOf(main)), null);
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                TryDeleteFolder(staging);
                return new PrepareResult(null, ExtensionPackageProblem.CannotWrite);
            }
        }

        /// <summary>Moves a staged extension into its version folder. The extension is used from the next start of RFiDGear.</summary>
        /// <param name="staged">What <see cref="Prepare(string)"/> made.</param>
        /// <returns><c>null</c> when it is installed; else why not (the staging folder is removed either way).</returns>
        public ExtensionPackageProblem? Commit(StagedExtension staged)
        {
            if (staged == null)
            {
                throw new ArgumentNullException(nameof(staged));
            }

            var target = ExtensionPackageLayout.VersionFolder(_userRoot, staged.Manifest.Id, staged.Manifest.Version);
            try
            {
                if (Directory.Exists(target))
                {
                    Discard(staged);
                    return ExtensionPackageProblem.AlreadyInstalled;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(staged.StagingFolder, target);
                return null;
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                Discard(staged);
                return ExtensionPackageProblem.CannotWrite;
            }
        }

        /// <summary>Removes a staged extension that is not going to be installed.</summary>
        /// <param name="staged">What <see cref="Prepare(string)"/> made.</param>
        public void Discard(StagedExtension staged)
        {
            if (staged == null)
            {
                throw new ArgumentNullException(nameof(staged));
            }

            TryDeleteFolder(staged.StagingFolder);
        }

        /// <summary>
        /// Lists the extensions that were installed for the current user from a package and are not marked for removal. The ones in the
        /// folder of the program (for all users) are not listed: this user cannot remove them.
        /// </summary>
        /// <returns>The extensions, ordered by id; empty when none is installed.</returns>
        public IReadOnlyList<InstalledExtension> ListInstalled()
        {
            var list = new List<InstalledExtension>();

            if (!Directory.Exists(_userRoot))
            {
                return list;
            }

            try
            {
                foreach (var extensionFolder in Directory.EnumerateDirectories(_userRoot).OrderBy(folder => Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase))
                {
                    var id = Path.GetFileName(extensionFolder);
                    if (!id.StartsWith(ExtensionPackageLayout.ExtensionNamePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        var versions = Directory.EnumerateDirectories(extensionFolder)
                            .Where(folder => File.Exists(Path.Combine(folder, id + ".dll")) && !File.Exists(Path.Combine(folder, ExtensionPackageLayout.RemovedMarkerFileName)))
                            .Select(folder => Version.TryParse(Path.GetFileName(folder), out var version) ? version : null)
                            .ToList();

                        if (versions.Count == 0)
                        {
                            continue;
                        }

                        var machineCopy = !string.IsNullOrWhiteSpace(_machineFolder) && File.Exists(Path.Combine(_machineFolder, id + ".dll"));
                        list.Add(new InstalledExtension(id, versions.Where(version => version != null).OrderByDescending(version => version).FirstOrDefault(), machineCopy));
                    }
                    catch (Exception ex) when (IsFileProblem(ex))
                    {
                        // An extension whose folder cannot be read is not offered; the ones after it are.
                    }
                }
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // What cannot be listed is not offered.
            }

            return list;
        }

        /// <summary>
        /// Uninstalls an extension that was installed for the current user: every version folder of it is marked
        /// (<see cref="ExtensionPackageLayout.RemovedMarkerFileName"/>), so that no version is chosen from the next start on and the
        /// start-up tidying removes the folders before anything is loaded. Nothing is deleted now: the extension that is loaded has its
        /// files open, and a folder that was deleted half way must never look like an extension that works. The extension keeps
        /// working until RFiDGear is restarted. The settings that the extension keeps in its own folder are not touched.
        /// </summary>
        /// <param name="id">The id of the extension, as <see cref="ListInstalled"/> gave it.</param>
        /// <returns>What came of it.</returns>
        public ExtensionRemoval Uninstall(string id)
        {
            // An id is a name of a folder in the user's root and nothing else: no path, no way out of the root.
            if (string.IsNullOrWhiteSpace(id)
                || !string.Equals(id, Path.GetFileName(id), StringComparison.Ordinal)
                || !id.StartsWith(ExtensionPackageLayout.ExtensionNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return ExtensionRemoval.NotInstalled;
            }

            var extensionFolder = Path.Combine(_userRoot, id);
            if (!Directory.Exists(extensionFolder))
            {
                return ExtensionRemoval.NotInstalled;
            }

            // A link (a junction or a symbolic link) leads out of the user's root: nothing is written behind it.
            if (IsReparsePoint(extensionFolder))
            {
                return ExtensionRemoval.CannotWrite;
            }

            var marked = 0;
            var failed = 0;

            try
            {
                foreach (var versionFolder in Directory.EnumerateDirectories(extensionFolder).ToList())
                {
                    if (IsReparsePoint(versionFolder))
                    {
                        failed++;

                        continue;
                    }

                    try
                    {
                        File.WriteAllBytes(Path.Combine(versionFolder, ExtensionPackageLayout.RemovedMarkerFileName), Array.Empty<byte>());
                        marked++;
                    }
                    catch (Exception ex) when (IsFileProblem(ex))
                    {
                        failed++;
                    }
                }
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // The folders could not be listed; what was marked until then is marked.
                failed++;
            }

            if (marked == 0 && failed == 0)
            {
                return ExtensionRemoval.NotInstalled;
            }

            if (failed == 0)
            {
                return ExtensionRemoval.Marked;
            }

            return marked == 0 ? ExtensionRemoval.CannotWrite : ExtensionRemoval.Partly;
        }

        /// <summary>Gets the version of an extension that is used now: the higher of the machine-wide and the user's copy.</summary>
        /// <param name="id">The id of the extension.</param>
        /// <returns>The version; <c>null</c> when it is not installed.</returns>
        public Version? InstalledVersion(string id)
        {
            var selection = ExtensionSelector.Select(MefHelper.GetExtensionAssemblyPaths(_machineFolder), _userRoot, _versionOf);
            return ExtensionSelector.VersionOfInstalled(selection, id);
        }

        /// <summary>
        /// Tidies the user's root before anything in it is loaded. What a package that was cut short left in the staging folder
        /// goes, but only what is old: another RFiDGear that was started while this one shows the question about an installation
        /// (it exits at once, but it composes first) must not take away the folder of the installation that is being asked
        /// about. Of each extension the newest few versions that work are kept (the one that is used and the one before it, to go
        /// back to by hand), and the versions that failed to load go, because they are not chosen again and a failed version
        /// must not push a working one out. It never fails; what cannot be removed stays.
        /// </summary>
        /// <param name="userRoot">The user's root for installed extensions.</param>
        /// <param name="keep">How many working versions of each extension stay.</param>
        /// <param name="utcNow">The present time; the clock by default.</param>
        internal static void Tidy(string? userRoot, int keep = 2, DateTime? utcNow = null)
        {
            if (string.IsNullOrWhiteSpace(userRoot) || !Directory.Exists(userRoot))
            {
                return;
            }

            try
            {
                TidyStaging(userRoot!, utcNow ?? DateTime.UtcNow);
                foreach (var extensionFolder in Directory.EnumerateDirectories(userRoot!).ToList())
                {
                    if (Path.GetFileName(extensionFolder).StartsWith(ExtensionPackageLayout.ExtensionNamePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        TidyVersions(extensionFolder, Math.Max(keep, 1));
                    }
                }
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // A folder that cannot be listed stays as it is.
            }
        }

        // The staging folders that are older than a day: nobody is still asking about those.
        private static void TidyStaging(string userRoot, DateTime utcNow)
        {
            var staging = Path.Combine(userRoot, ExtensionPackageLayout.StagingFolderName);
            if (!Directory.Exists(staging))
            {
                return;
            }

            foreach (var leftover in Directory.EnumerateDirectories(staging).ToList())
            {
                if (utcNow - Directory.GetLastWriteTimeUtc(leftover) > ExtensionPackageLayout.StagingMaxAge)
                {
                    TryDeleteFolder(leftover);
                }
            }
        }

        private static void TidyVersions(string extensionFolder, int keep)
        {
            // The versions that an uninstall marked go first, and the folder of the extension with them when nothing else is in it. The
            // marker is the last thing that is deleted: a folder whose files are open (another RFiDGear is running) keeps it and is tried
            // again at the next start, and is never taken for an extension that works.
            // A link (a junction or a symbolic link) is never followed: what it points to is not ours to delete, so a marked folder
            // that is a link, or that is in a folder that is one, is left as it is (it is not used either, because it is marked).
            if (!IsReparsePoint(extensionFolder))
            {
                foreach (var marked in Directory.EnumerateDirectories(extensionFolder).Where(folder => !IsReparsePoint(folder) && File.Exists(Path.Combine(folder, ExtensionPackageLayout.RemovedMarkerFileName))).ToList())
                {
                    DeleteMarkedFolder(marked);
                }
            }

            if (!Directory.EnumerateFileSystemEntries(extensionFolder).Any())
            {
                TryDeleteFolder(extensionFolder);

                return;
            }

            var versions = Directory.EnumerateDirectories(extensionFolder)
                .Where(folder => !File.Exists(Path.Combine(folder, ExtensionPackageLayout.RemovedMarkerFileName)))
                .Select(folder => (Folder: folder, Version: Version.TryParse(Path.GetFileName(folder), out var version) ? version : null))
                .Where(entry => entry.Version != null)
                .OrderByDescending(entry => entry.Version)
                .ToList();

            var working = versions.Where(entry => !File.Exists(Path.Combine(entry.Folder, ExtensionPackageLayout.FailedMarkerFileName))).ToList();

            // The newest few, and the newest that is known to have loaded: an update that was installed and not tried yet may be the
            // newest, and two of them before a restart must not take the last version that worked with them.
            var kept = working.Take(keep).ToList();
            var knownToWork = working.FirstOrDefault(entry => File.Exists(Path.Combine(entry.Folder, ExtensionPackageLayout.LoadedMarkerFileName)));
            if (knownToWork.Folder != null && !kept.Contains(knownToWork))
            {
                kept.Add(knownToWork);
            }

            foreach (var gone in versions.Except(kept))
            {
                TryDeleteFolder(gone.Folder);
            }
        }

        // A package made for no platform or for AnyCPU has nothing native in it and works in both; one made for a platform (x64) carries
        // native files (the SQL driver's sni.dll) that load only into a process of that platform. The version check would let the
        // wrong one in and then refuse the right one as "installed already".
        private bool FitsThisPlatform(string platform) =>
            string.IsNullOrWhiteSpace(platform)
            || string.Equals(platform, "AnyCPU", StringComparison.OrdinalIgnoreCase)
            || string.Equals(platform, _hostPlatform, StringComparison.OrdinalIgnoreCase);

        private static Version Normalized(Version version) => ExtensionPackageLayout.Normalize(version);

        private static bool IsFileProblem(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

        // Deletes the files of a version that an uninstall marked, the marker last, and the folder when nothing is left. What cannot be
        // deleted (a file that is open) stays with its marker.
        private static void DeleteMarkedFolder(string folder)
        {
            var marker = Path.Combine(folder, ExtensionPackageLayout.RemovedMarkerFileName);
            var everythingElseGone = true;

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder).Where(path => !string.Equals(path, marker, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    try
                    {
                        if (Directory.Exists(entry))
                        {
                            // A link inside the folder is taken away itself and not followed (the framework does that); a test pins it.
                            Directory.Delete(entry, recursive: true);
                        }
                        else
                        {
                            File.Delete(entry);
                        }
                    }
                    catch (Exception ex) when (IsFileProblem(ex))
                    {
                        everythingElseGone = false;
                    }
                }

                if (everythingElseGone && !Directory.EnumerateFileSystemEntries(folder).Any(path => !string.Equals(path, marker, StringComparison.OrdinalIgnoreCase)))
                {
                    File.Delete(marker);

                    try
                    {
                        Directory.Delete(folder);
                    }
                    catch (Exception ex) when (IsFileProblem(ex))
                    {
                        // The empty folder stays: the mark comes back, so that the next start tries again and nobody takes the
                        // folder for a version that is installed (a reinstall of it would answer "installed already").
                        RestoreMarker(marker);
                    }
                }
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // The marker stays with what is left; the next start tries again.
            }
        }

        // Says whether a folder is a link (a junction or a symbolic link). What cannot be looked at counts as one: it is not touched.
        private static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                return true;
            }
        }

        private static void RestoreMarker(string marker)
        {
            try
            {
                File.WriteAllBytes(marker, Array.Empty<byte>());
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // Nothing more can be done here; the folder is empty and the next start looks at it again as a folder without a mark.
            }
        }

        private static void TryDeleteFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // A folder that cannot be removed (something holds a file in it) is tidied at the next start.
            }
        }

        // Who signed the file, for the person who is asked, and whether the signature holds (checked by the operating system, as it
        // does for a signed program). The installation does not rest on it: an unsigned package can be installed after the question.
        internal static SignerInfo? ReadSigner(string path)
        {
            try
            {
                var check = AuthenticodeVerifier.Check(path);
                if (check == SignatureCheck.Unsigned)
                {
                    return null;
                }

                return new SignerInfo(NameOfSigner(path), check == SignatureCheck.Valid);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
            {
                // A file that cannot be checked is not shown as signed.
                return null;
            }
        }

        // The name in the certificate of the signature, or "?" when it cannot be read (a signature that does not hold may be one).
        private static string NameOfSigner(string path)
        {
            try
            {
                using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
                var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
                return string.IsNullOrWhiteSpace(name) ? certificate.Subject : name;
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException or NotSupportedException)
            {
                return "?";
            }
        }
    }
}
