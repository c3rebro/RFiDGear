<#
.SYNOPSIS
Builds the installers of a release: the x64 MSI (in German and English) and the setup bundle. Nothing is signed.

.DESCRIPTION
Builds the host in Release for x64 (RFiDGear 2.2 and later is 64-bit only), the MSI project and the bundle, from a clean build,
and puts the result into OutDir. The setup carries no extension. The Card Check Assistant is built only to make its package
(.rfext) for x64, which is attached to the release as a download (Pack-Release.ps1):
  OutDir\unsigned\RFiDGearBundleSetup.exe   the bundle, to be signed (Sign-Release.ps1) and then packed (Pack-Release.ps1)
  OutDir\msi\                               the two MSIs, for the record (they are inside the bundle)
  OutDir\extension\                         the Card Check Assistant package for x64
  OutDir\update.xml                         the manifest of this commit
  OutDir\SHA256SUMS-unsigned.txt

It stops when the version differs between RFiDGear.csproj, Bundle.wxs and update.xml, when it is not x.y.z.0 or does not advance
past the release before it, when the working tree has changes (use
-AllowDirty for a trial), when the tag of the version exists already (a trial only says so), and when an MSI does not carry the version or still has an extension feature. It never copies
anything into a real RFiDGear installation (the deploy step of the extension builds is switched off).

Needs: the .NET SDK, the WiX Toolset 3.14, Visual Studio 2026 (or later) with MSBuild, and a network connection the first time
(the .NET Desktop Runtime installers that go into the bundle are downloaded and checked by Get-DotNetRuntime.ps1).

.PARAMETER OutDir
The folder for the result. Default: release\<version> in the repository (git-ignored).

.PARAMETER AllowDirty
Build although the working tree has uncommitted changes. The result is not a release.
#>
[CmdletBinding()]
param(
    [string]$OutDir,
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Release.Common.ps1')

$repo = $script:RepositoryRoot
$version = Get-ReleaseVersion
Assert-ReleaseNotPublished -Version $version -Trial:$AllowDirty
Write-Output "Release $version"

$commit = (git -C $repo rev-parse --short HEAD).Trim()
$dirty = @(git -C $repo status --porcelain).Count -gt 0
if ($dirty -and -not $AllowDirty) {
    throw 'The working tree has uncommitted changes. Commit them, or pass -AllowDirty for a trial that is not a release.'
}

Write-Output "Commit $commit$(if ($dirty) { ' (with uncommitted changes)' })"

if (-not $OutDir) {
    $OutDir = Join-Path $repo "release\$version"
}

$OutDir = Resolve-FullPath $OutDir

$msbuild = Get-MSBuildPath
[void](Get-WixToolPath)

# The deploy step of the extension builds copies into a real RFiDGear when asked to: it is off here, whatever the machine says.
$noDeploy = '-p:DeployExtensionsToRFiDGear=false'

# The package (.rfext) of the Card Check Assistant is written into a folder of this run and asked for by name: the build of an
# extension makes its package by default, but a failure of that step is only a warning unless the package is asked for. The
# folder is in the temporary folder of the user, so that it is outside any OutDir: OutDir is deleted and made again below (also
# when it is the folder release of the repository, or one that holds this one), and the packages are copied into it afterwards.
$extensionWork = Join-Path ([System.IO.Path]::GetTempPath()) ('RFiDGear-extension-work-' + [guid]::NewGuid().ToString('N'))
$extensionPackages = [ordered]@{}

foreach ($platform in 'x64') {
    # The MSI project harvests the whole output folder of the host, and the package takes every library of the output folder of
    # the extension, so that nothing of an earlier build (a file that is not built any more, one that was copied in by hand)
    # may be left in them.
    foreach ($folder in "RFiDGear\bin\$platform\Release", "RFiDGear.Extensions\CardCheckAssistant\bin\$platform\Release", "RFiDGearSetup\RFiDGear_Setup_$platform\bin\$platform\Release") {
        Remove-Item -LiteralPath (Join-Path $repo $folder) -Recurse -Force -ErrorAction SilentlyContinue
    }

    Invoke-Step "dotnet build RFiDGear ($platform)" { dotnet build (Join-Path $repo 'RFiDGear\RFiDGear.csproj') -c Release "-p:Platform=$platform" $noDeploy --no-incremental -nologo -v:m }

    $packageFolder = Join-Path $extensionWork $platform
    Invoke-Step "Card Check Assistant package ($platform)" { dotnet build (Join-Path $repo 'RFiDGear.Extensions\CardCheckAssistant') -c Release "-p:Platform=$platform" -p:PackExtension=true "-p:ExtensionPackageFolder=$packageFolder" $noDeploy --no-incremental -nologo -v:m }
    $made = @(Get-ChildItem -LiteralPath $packageFolder -Filter "*-$platform.rfext" -File -ErrorAction SilentlyContinue)
    if ($made.Count -ne 1) {
        throw "The build of the Card Check Assistant made $($made.Count) packages (.rfext) for $platform in its own folder; exactly one was expected."
    }

    $extensionPackages[$platform] = $made[0].FullName

    Invoke-Step "MSI $platform (German and English)" { & $msbuild (Join-Path $repo "RFiDGearSetup\RFiDGear_Setup_$platform\RFiDGearSetup_$platform.wixproj") -t:Rebuild -p:Configuration=Release "-p:Platform=$platform" -nologo -v:m }
}

Remove-Item -LiteralPath (Join-Path $repo 'RFiDGearBundleSetup\bin\Release') -Recurse -Force -ErrorAction SilentlyContinue

# The bundle project starts Windows PowerShell (Get-DotNetRuntime.ps1). Started from PowerShell 7 it would inherit the module
# path of PowerShell 7 and could not find its own modules (Get-FileHash), so it gets the path of the system and the user.
$savedModulePath = $env:PSModulePath
$env:PSModulePath = (@([Environment]::GetEnvironmentVariable('PSModulePath', 'User'), [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')) | Where-Object { $_ }) -join ';'
try {
    # The bundle is built as x86: that is the platform of the Burn engine, a 32-bit exe that runs on every Windows and finds an installed
    # 2.1.x bundle (same upgrade code). It chains x64 packages only and stops on a 32-bit Windows (Bundle.wxs).
    Invoke-Step 'bundle' { & $msbuild (Join-Path $repo 'RFiDGearBundleSetup\RFiDGearBundleSetup.wixproj') -t:Rebuild -p:Configuration=Release -p:Platform=x86 -nologo -v:m }
}
finally {
    $env:PSModulePath = $savedModulePath
}

# ---- what came out, and whether it is what it should be
$bundle = Join-Path $repo 'RFiDGearBundleSetup\bin\Release\RFiDGearBundleSetup.exe'
if (-not (Test-Path -LiteralPath $bundle)) {
    throw "The bundle was not built: '$bundle'."
}

if (Test-Path -LiteralPath $OutDir) {
    Remove-Item -LiteralPath $OutDir -Recurse -Force
}

$msiFolder = Join-Path $OutDir 'msi'
$extensionFolder = Join-Path $OutDir 'extension'
New-Item -ItemType Directory -Force -Path (Join-Path $OutDir 'unsigned'), $msiFolder, $extensionFolder | Out-Null

foreach ($platform in $extensionPackages.Keys) {
    Copy-Item -LiteralPath $extensionPackages[$platform] -Destination $extensionFolder
}

Remove-Item -LiteralPath $extensionWork -Recurse -Force -ErrorAction SilentlyContinue

foreach ($platform in 'x64') {
    foreach ($culture in 'de-de', 'en-us') {
        $source = Join-Path $repo "RFiDGearSetup\RFiDGear_Setup_$platform\bin\$platform\Release\$culture\RFiDGear_Setup_$platform.msi"
        if (-not (Test-Path -LiteralPath $source)) {
            throw "The MSI is missing: '$source'."
        }

        $msiVersion = Get-MsiProperty $source 'ProductVersion'
        if ($msiVersion -ne $version) {
            throw "'$source' has the version $msiVersion, not $version."
        }

        # The setup carries no extension any more: an MSI that still has one of the two features would put files into
        # %ProgramData%\RFiDGear\Extensions again.
        $features = @(Get-MsiFeature $source)
        foreach ($gone in 'CardCheckAssistant', 'Plugins') {
            if ($features -contains $gone) {
                throw "'$source' still has the feature ${gone}: the setup carries no extension any more."
            }
        }

        Copy-Item -LiteralPath $source -Destination (Join-Path $msiFolder "RFiDGear_Setup_${platform}_$culture.msi")
    }
}

$bundleVersion = (Get-Item -LiteralPath $bundle).VersionInfo.FileVersion
if ($bundleVersion -ne $version) {
    throw "The bundle has the version $bundleVersion, not $version."
}

Copy-Item -LiteralPath $bundle -Destination (Join-Path $OutDir 'unsigned\RFiDGearBundleSetup.exe')
Copy-Item -LiteralPath (Join-Path $repo 'RFiDGear\update.xml') -Destination (Join-Path $OutDir 'update.xml')

$sums = Get-ChildItem -LiteralPath $OutDir -Recurse -File | Where-Object { $_.Name -ne 'SHA256SUMS-unsigned.txt' } | ForEach-Object {
    '{0}  {1}' -f (Get-FileSha256 $_.FullName), $_.FullName.Substring($OutDir.Length).TrimStart('\')
}
Set-Content -LiteralPath (Join-Path $OutDir 'SHA256SUMS-unsigned.txt') -Value $sums

Write-Output ''
Write-Output "Built release $version from commit $commit into $OutDir"
Get-ChildItem -LiteralPath $OutDir -Recurse -File | ForEach-Object { '  {0,12:N0}  {1}' -f $_.Length, $_.FullName.Substring($OutDir.Length).TrimStart('\') }
Write-Output ''
Write-Output 'Next: sign the bundle (the certificate is not in the repository):'
Write-Output '  $env:RFIDGEAR_SIGN_PFX = "<path of your .pfx>"; $env:RFIDGEAR_SIGN_PASSWORD = "<its password>"'
Write-Output "  .\RFiDGearBundleSetup\Sign-Release.ps1 -Bundle `"$OutDir\unsigned\RFiDGearBundleSetup.exe`" -OutFile `"$OutDir\signed\RFiDGearBundleSetup.exe`""
Write-Output 'then pack what is uploaded:'
Write-Output "  .\RFiDGearBundleSetup\Pack-Release.ps1 -Bundle `"$OutDir\signed\RFiDGearBundleSetup.exe`" -OutDir `"$OutDir`""
