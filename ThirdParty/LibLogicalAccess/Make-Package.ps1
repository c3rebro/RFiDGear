<#
.SYNOPSIS
  Makes the NuGet package LibLogicalAccessNetCE.Native with the patched mifareultralightcards.dll.

.DESCRIPTION
  RFiDGear uses the native libraries of LibLogicalAccess 3.7.0 (NuGet package
  LibLogicalAccessNetCE.Native 3.7.0.2). Two defects of the NFC Type 2 service are in one file of
  that package, mifareultralightcards.dll. The package that this script writes is the package
  3.7.0.2 with exactly these changes:

    - runtimes\win10-x64\native\mifareultralightcards.dll and
      runtimes\win10-x86\native\mifareultralightcards.dll are the given files;
    - the version in the nuspec (and in the package metadata) is the given version;
    - the signature of the package (.signature.p7s) is dropped, because it would no longer fit;
    - the Linux files (runtimes\linux-*) are dropped: RFiDGear runs on Windows only.

  Every other file is copied byte for byte. The script checks that, and that the two dlls are
  built for the right platform, and writes SHA256SUMS.txt next to the package. See README.md.

.PARAMETER X64Dll
  mifareultralightcards.dll built for x64.

.PARAMETER X86Dll
  mifareultralightcards.dll built for x86.

.PARAMETER OriginalPackage
  The original package LibLogicalAccessNetCE.Native.3.7.0.2.nupkg. Default: the one in the NuGet
  cache of the user (restore the program once to have it there).

.PARAMETER Version
  The version of the package that is written.

.PARAMETER OutputFolder
  Where the package and SHA256SUMS.txt are written. Default: the folder "packages" next to this
  script, which is the feed of nuget.config.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $X64Dll,
    [Parameter(Mandatory)] [string] $X86Dll,
    [string] $OriginalPackage = (Join-Path $env:USERPROFILE '.nuget\packages\liblogicalaccessnetce.native\3.7.0.2\liblogicalaccessnetce.native.3.7.0.2.nupkg'),
    [string] $Version = '3.7.0.3-rfidgear.1',
    [string] $OutputFolder = (Join-Path $PSScriptRoot 'packages')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$OriginalVersion = '3.7.0.2'
$PackageId = 'LibLogicalAccessNetCE.Native'
$replacements = [ordered]@{
    'runtimes/win10-x64/native/mifareultralightcards.dll' = (Resolve-Path -LiteralPath $X64Dll).Path
    'runtimes/win10-x86/native/mifareultralightcards.dll' = (Resolve-Path -LiteralPath $X86Dll).Path
}

function Get-MachineType([string] $path) {
    # The machine field of the PE header: 0x8664 is x64, 0x014C is x86.
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 0x40 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { throw "$path is not a PE file." }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    return [BitConverter]::ToUInt16($bytes, $peOffset + 4)
}

if ((Get-MachineType $replacements['runtimes/win10-x64/native/mifareultralightcards.dll']) -ne 0x8664) { throw 'X64Dll is not an x64 dll.' }
if ((Get-MachineType $replacements['runtimes/win10-x86/native/mifareultralightcards.dll']) -ne 0x014C) { throw 'X86Dll is not an x86 dll.' }
if (-not (Test-Path -LiteralPath $OriginalPackage)) { throw "The original package is missing: $OriginalPackage (restore RFiDGear with the version $OriginalVersion once, or pass -OriginalPackage)." }

New-Item -ItemType Directory -Force -Path $OutputFolder | Out-Null
$target = Join-Path (Resolve-Path -LiteralPath $OutputFolder).Path "$PackageId.$Version.nupkg"
if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }

$source = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $OriginalPackage).Path)
$kept = 0; $dropped = New-Object System.Collections.Generic.List[string]; $replaced = 0; $rewritten = New-Object System.Collections.Generic.List[string]
try {
    $out = [IO.Compression.ZipFile]::Open($target, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $source.Entries) {
            $name = $entry.FullName
            if ($name -eq '.signature.p7s' -or $name -like 'runtimes/linux-*') { $dropped.Add($name); continue }

            $newEntry = $out.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $newEntry.LastWriteTime = $entry.LastWriteTime
            $stream = $newEntry.Open()
            try {
                if ($replacements.Contains($name)) {
                    $bytes = [IO.File]::ReadAllBytes($replacements[$name])
                    $stream.Write($bytes, 0, $bytes.Length)
                    $replaced++
                }
                elseif ($name -like '*.nuspec' -or $name -like 'package/services/metadata/core-properties/*.psmdcp') {
                    # The version is the only thing that changes in the metadata.
                    $reader = New-Object IO.StreamReader($entry.Open(), [Text.Encoding]::UTF8)
                    $text = $reader.ReadToEnd(); $reader.Dispose()
                    $updated = $text.Replace("<version>$OriginalVersion</version>", "<version>$Version</version>")
                    if ($updated -eq $text) { throw "The version $OriginalVersion is not in $name." }
                    $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($updated)
                    $stream.Write($bytes, 0, $bytes.Length)
                    $rewritten.Add($name)
                }
                else {
                    $in = $entry.Open()
                    try { $in.CopyTo($stream) } finally { $in.Dispose() }
                    $kept++
                }
            }
            finally { $stream.Dispose() }
        }
    }
    finally { $out.Dispose() }
}
finally { $source.Dispose() }

if ($replaced -ne $replacements.Count) { Remove-Item -LiteralPath $target -Force; throw "Only $replaced of $($replacements.Count) dlls were found in the original package." }

# Check: every file of the original package that is not meant to change is the same file.
$check = [IO.Compression.ZipFile]::OpenRead($target)
$orig = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $OriginalPackage).Path)
try {
    $sha = [Security.Cryptography.SHA256]::Create()
    function Get-EntryHash($archive, $name) {
        $s = $archive.GetEntry($name).Open()
        try { return [BitConverter]::ToString($sha.ComputeHash($s)) } finally { $s.Dispose() }
    }
    $different = New-Object System.Collections.Generic.List[string]
    foreach ($entry in $orig.Entries) {
        if ($dropped.Contains($entry.FullName)) { continue }
        $copy = $check.GetEntry($entry.FullName)
        if ($null -eq $copy) { throw "$($entry.FullName) is missing in the new package." }
        if ((Get-EntryHash $orig $entry.FullName) -ne (Get-EntryHash $check $entry.FullName)) { $different.Add($entry.FullName) }
    }
    $expected = @($replacements.Keys) + @($rewritten)
    $unexpected = @($different | Where-Object { $expected -notcontains $_ })
    if ($unexpected.Count -gt 0) { throw "These files differ from the original and should not: $($unexpected -join ', ')" }
}
finally { $check.Dispose(); $orig.Dispose() }

$lines = @(
    "# SHA-256 of the files of $PackageId $Version (made by Make-Package.ps1)",
    "# The original package ${OriginalVersion}: $((Get-FileHash -Algorithm SHA256 -LiteralPath $OriginalPackage).Hash)  $(Split-Path $OriginalPackage -Leaf)"
)
foreach ($key in $replacements.Keys) {
    $lines += ('{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath $replacements[$key]).Hash, $key)
}
$lines += ('{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash, (Split-Path $target -Leaf))
Set-Content -LiteralPath (Join-Path (Split-Path $target -Parent) 'SHA256SUMS.txt') -Value $lines -Encoding ascii

Write-Host "Written: $target"
Write-Host ("  copied unchanged: {0} files, replaced: {1} dlls, metadata rewritten: {2}, dropped: {3}" -f $kept, $replaced, $rewritten.Count, $dropped.Count)
$lines | ForEach-Object { Write-Host "  $_" }
