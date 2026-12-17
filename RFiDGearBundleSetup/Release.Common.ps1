# Shared helpers of Build-Release.ps1, Sign-Release.ps1 and Pack-Release.ps1 (dot-sourced; nothing runs here).
Set-StrictMode -Version Latest

$script:RepositoryRoot = Split-Path -Parent $PSScriptRoot

# The full path of a path that may be relative to the folder the script is run in, and may not exist yet.
function Resolve-FullPath {
    param([string]$Path)

    return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
}

# Runs a native command and stops the script when it ends with an error code.
function Invoke-Step {
    param([string]$Title, [scriptblock]$Command)

    Write-Output "== $Title"
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Title failed (exit code $LASTEXITCODE)."
    }
}

# The three places that carry the version of a release, by hand: the host (and with it the MSIs and the update check), the
# bundle, and the update manifest. The release is built only when they agree.
# The tag of a release has three parts: the version 2.1.2.0 is the tag v2.1.2. The fourth part of the version of the program is always 0
# (the MSI and the bundle want four parts, and the Store keeps the fourth for itself), so what advances from one release to the next is
# x.y.z. The releases before 2.1.0 were tagged with four parts (v2.0.10.0), and so is every version of that time that is asked for.
function Get-ReleaseTag {
    param([Parameter(Mandatory)][string]$Version)

    if ([version]$Version -lt [version]'2.1.0.0' -or $Version -notmatch '^(\d+\.\d+\.\d+)\.0$') {
        return 'v' + $Version
    }

    return 'v' + $Matches[1]
}

# The version of the release before the one that is made: the first version in the notes of update.xml that is not this one.
function Get-PreviousReleaseVersion {
    param([string]$Notes, [Parameter(Mandatory)][string]$Version)

    foreach ($entry in [regex]::Matches($Notes, '(?m)^Version ([0-9.]+)\s*$')) {
        if ($entry.Groups[1].Value -ne $Version) {
            return $entry.Groups[1].Value
        }
    }

    return $null
}

# A release advances the tag: its version is x.y.z.0 and is higher than the version of the release before it.
function Assert-ReleaseVersion {
    param([Parameter(Mandatory)][string]$Version, [string]$Previous)

    if ($Version -notmatch '^\d+\.\d+\.\d+\.0$') {
        throw "The version $Version is not of the form x.y.z.0. The tag of a release has three parts (v2.1.2); the fourth part of the version stays 0 (the Store keeps it for itself)."
    }

    if ($Previous -and [version]$Version -le [version]$Previous) {
        throw "The version $Version does not advance the tag: the release before it is $Previous ($(Get-ReleaseTag $Previous)). A release is a new x.y.z."
    }
}

# Whether a release of this version exists already: its tag is in this clone, or on the remote origin when that can be asked (a release made
# on GitHub is not in the clone before the next fetch). No answer from the remote is "no". A version that is published has to be raised before
# another release is made, or the files of the new one would be for the old tag.
function Test-ReleaseTagPublished {
    param([Parameter(Mandatory)][string]$Version)

    $tag = Get-ReleaseTag $Version
    if (@(git -C $script:RepositoryRoot tag --list $tag).Count -gt 0) {
        return $true
    }

    $before = $env:GIT_TERMINAL_PROMPT
    $env:GIT_TERMINAL_PROMPT = '0'
    try {
        $null = git -C $script:RepositoryRoot ls-remote --exit-code --tags origin "refs/tags/$tag" 2>$null
        return ($LASTEXITCODE -eq 0)
    }
    catch {
        return $false
    }
    finally {
        $env:GIT_TERMINAL_PROMPT = $before
    }
}

# Stops when the version is published already; a trial only says so. The scripts that make the files of a release call it with the version
# that Get-ReleaseVersion gave.
function Assert-ReleaseNotPublished {
    param([Parameter(Mandatory)][string]$Version, [switch]$Trial)

    if (-not (Test-ReleaseTagPublished $Version)) {
        return
    }

    $message = "The tag $(Get-ReleaseTag $Version) exists already: the version $Version is published. Raise the version (RFiDGear.csproj, Bundle.wxs and update.xml) and write its notes, or the files of this release would be for the old tag."
    if ($Trial) {
        Write-Warning "$message This is a trial, so it goes on."
        return
    }

    throw $message
}

function Get-ReleaseVersion {
    $csproj = [xml](Get-Content -Raw -LiteralPath (Join-Path $script:RepositoryRoot 'RFiDGear\RFiDGear.csproj'))
    $host_ = $csproj.SelectSingleNode('//AssemblyVersion').InnerText

    $bundleText = Get-Content -Raw -LiteralPath (Join-Path $script:RepositoryRoot 'RFiDGearBundleSetup\Bundle.wxs')
    $match = [regex]::Match($bundleText, '<\?define VersionNumber="([0-9.]+)" \?>')
    if (-not $match.Success) {
        throw 'Bundle.wxs does not define VersionNumber.'
    }

    $bundle = $match.Groups[1].Value
    $manifestFile = [xml](Get-Content -Raw -LiteralPath (Join-Path $script:RepositoryRoot 'RFiDGear\update.xml'))
    $manifest = $manifestFile.Manifest.version

    if ($host_ -ne $bundle -or $host_ -ne $manifest) {
        throw "The versions differ: RFiDGear.csproj $host_, Bundle.wxs $bundle, update.xml $manifest."
    }

    Assert-ReleaseVersion -Version $host_ -Previous (Get-PreviousReleaseVersion -Notes $manifestFile.Manifest.VersionInfoText -Version $host_)

    return $host_
}

# A property of an MSI (ProductVersion, ...), read through the Windows Installer.
function Get-MsiProperty {
    param([string]$Msi, [string]$Name)

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @((Resolve-Path -LiteralPath $Msi).Path, 0))
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = '$Name'"))
    $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $value = $null
    if ($null -ne $record) {
        $value = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    }

    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null

    return $value
}

# The names of the features of an MSI.
function Get-MsiFeature {
    param([string]$Msi)

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @((Resolve-Path -LiteralPath $Msi).Path, 0))
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @('SELECT `Feature` FROM `Feature`'))
    $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
    $names = @()
    while ($true) {
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if ($null -eq $record) {
            break
        }

        $names += $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    }

    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null

    return $names
}

# The folder of the WiX 3 tools (heat, insignia, ...).
function Get-WixToolPath {
    $path = Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.14\bin'
    if (-not (Test-Path -LiteralPath (Join-Path $path 'heat.exe'))) {
        throw "The WiX Toolset 3.14 is not installed ('$path' has no heat.exe)."
    }

    return $path
}

# The MSBuild of Visual Studio that builds the WiX projects (they need the one of Visual Studio 2026 or later, because the
# bundle references the host project, which is an SDK 10 project).
function Get-MSBuildPath {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        if ($found) {
            return $found
        }
    }

    $fallback = 'C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe'
    if (Test-Path -LiteralPath $fallback) {
        return $fallback
    }

    throw 'No MSBuild of Visual Studio was found.'
}

function Get-FileSha256 {
    param([string]$Path)

    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
