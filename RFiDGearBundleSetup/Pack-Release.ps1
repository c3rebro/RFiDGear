<#
.SYNOPSIS
Makes the files of a release that are uploaded to GitHub: RFiDGearBundleSetup.exe, update.zip (the bundle in a zip, which is what
an installed RFiDGear downloads) and update.xml, the two extension packages (.rfext, the Card Check Assistant for x64 and for x86),
and the notes of the release.

.DESCRIPTION
Checks that the bundle is signed and of the version of this commit, that update.zip holds exactly the bundle under the name the
update check starts, and that update.xml is the manifest of this version. The tag of the release is the version without its fourth
part (2.1.2.0 is v2.1.2); the script stops when the version is not x.y.z.0, does not advance it, or is published already (its tag exists;
a trial with -AllowUnsigned only says so). Writes
OutDir\upload\:
  RFiDGearBundleSetup.exe, update.zip, update.xml, the two .rfext packages, release-notes.md (the text for the GitHub release),
  SHA256SUMS.txt

.PARAMETER Bundle
The signed RFiDGearBundleSetup.exe (from Sign-Release.ps1).

.PARAMETER OutDir
The folder of the release (the one Build-Release.ps1 wrote). Default: release\<version> in the repository.

.PARAMETER AllowUnsigned
Pack a bundle without a valid signature. Only for a trial: Windows warns about such a bundle.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Bundle,
    [string]$OutDir,
    [switch]$AllowUnsigned
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Release.Common.ps1')
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repo = $script:RepositoryRoot
$version = Get-ReleaseVersion
Assert-ReleaseNotPublished -Version $version -Trial:$AllowUnsigned
if (-not $OutDir) {
    $OutDir = Join-Path $repo "release\$version"
}

$OutDir = Resolve-FullPath $OutDir

$Bundle = (Resolve-Path -LiteralPath $Bundle).Path

$signature = Get-AuthenticodeSignature -LiteralPath $Bundle
if ($signature.Status -ne 'Valid') {
    if (-not $AllowUnsigned) {
        throw "The bundle has no valid signature ($($signature.Status)). Sign it with Sign-Release.ps1, or pass -AllowUnsigned for a trial."
    }

    Write-Warning "The bundle is not signed ($($signature.Status))."
}

$bundleVersion = (Get-Item -LiteralPath $Bundle).VersionInfo.FileVersion
if ($bundleVersion -ne $version) {
    throw "The bundle has the version $bundleVersion, this commit is $version."
}

$upload = Join-Path $OutDir 'upload'
if (Test-Path -LiteralPath $upload) {
    Remove-Item -LiteralPath $upload -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $upload | Out-Null

# The update check extracts update.zip and starts RFiDGearBundleSetup.exe from it: that is the only entry, under that name.
Copy-Item -LiteralPath $Bundle -Destination (Join-Path $upload 'RFiDGearBundleSetup.exe')
$zip = Join-Path $upload 'update.zip'
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $Bundle, 'RFiDGearBundleSetup.exe', [IO.Compression.CompressionLevel]::Optimal)
}
finally {
    $archive.Dispose()
}

$check = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($check.Entries.Count -ne 1 -or $check.Entries[0].FullName -ne 'RFiDGearBundleSetup.exe') {
        throw 'update.zip does not hold exactly RFiDGearBundleSetup.exe.'
    }

    $stream = $check.Entries[0].Open()
    try {
        $inside = ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $stream.Dispose()
    }
}
finally {
    $check.Dispose()
}

if ($inside -ne (Get-FileSha256 $Bundle)) {
    throw 'The bundle inside update.zip is not the bundle that was given.'
}

Copy-Item -LiteralPath (Join-Path $repo 'RFiDGear\update.xml') -Destination (Join-Path $upload 'update.xml')

# The extension packages (.rfext) of the Card Check Assistant, one for each platform (the database driver library is native, so a
# package fits one platform only). They are attached to the release as they are: the updater does not fetch them, a person
# installs them with File > Install extension update... A zip cannot carry an Authenticode signature, so SHA256SUMS.txt is what
# a person compares them with.
$extensionFolder = Join-Path $OutDir 'extension'
foreach ($platform in 'x64', 'x86') {
    $found = @(Get-ChildItem -LiteralPath $extensionFolder -Filter "*-$platform.rfext" -File -ErrorAction SilentlyContinue)
    if ($found.Count -ne 1) {
        throw "Expected exactly one extension package for $platform in '$extensionFolder' (Build-Release.ps1 makes it), found $($found.Count)."
    }

    $package = [IO.Compression.ZipFile]::OpenRead($found[0].FullName)
    try {
        $entry = $package.GetEntry('extension.json')
        if (-not $entry) {
            throw "'$($found[0].Name)' has no extension.json."
        }

        $reader = New-Object IO.StreamReader($entry.Open())
        try {
            $manifest = $reader.ReadToEnd() | ConvertFrom-Json
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $package.Dispose()
    }

    if ($manifest.id -notlike 'RFiDGear.Extensions.*' -or $manifest.platform -ne $platform) {
        throw "'$($found[0].Name)' is not an extension package for $platform (id '$($manifest.id)', platform '$($manifest.platform)')."
    }

    Copy-Item -LiteralPath $found[0].FullName -Destination $upload
}

# The notes of the GitHub release are the newest entry of the manifest.
$info = ([xml](Get-Content -Raw -LiteralPath (Join-Path $upload 'update.xml'))).Manifest.VersionInfoText
$entries = [regex]::Matches($info, '(?m)^Version ([0-9.]+)\s*$')
if ($entries.Count -lt 2 -or $entries[0].Groups[1].Value -ne $version) {
    throw "The notes of update.xml do not start with 'Version $version'."
}

$newestLines = ($info.Substring($entries[0].Index, $entries[1].Index - $entries[0].Index) -replace '\r', '').Trim() -split "`n" | Where-Object { $_ -notmatch '^-{10,}\s*$' }
$newest = $newestLines -join "`n"
$previous = $entries[1].Groups[1].Value
$tag = Get-ReleaseTag $version
$previousTag = Get-ReleaseTag $previous
$notes = $newest + "`n`n**Full Changelog**: https://github.com/c3rebro/RFiDGear/compare/$previousTag...$tag`n"
[IO.File]::WriteAllText((Join-Path $upload 'release-notes.md'), $notes, (New-Object Text.UTF8Encoding($false)))

$sums = Get-ChildItem -LiteralPath $upload -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | ForEach-Object { '{0}  {1}' -f (Get-FileSha256 $_.FullName), $_.Name }
Set-Content -LiteralPath (Join-Path $upload 'SHA256SUMS.txt') -Value $sums

Write-Output "Release $version, files to upload in $upload"
Get-ChildItem -LiteralPath $upload -File | ForEach-Object { '  {0,12:N0}  {1}' -f $_.Length, $_.Name }
Write-Output ''
Write-Output "GitHub release: tag $tag, title 'RFiDGear $tag', text from release-notes.md; upload RFiDGearBundleSetup.exe, update.zip and update.xml (the updater needs these three) and the two .rfext packages. SHA256SUMS.txt is what the packages are compared with."
