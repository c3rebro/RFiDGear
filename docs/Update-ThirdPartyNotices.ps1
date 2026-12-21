<#
.SYNOPSIS
Refreshes the notice files of the third-party components that RFiDGear ships (RFiDGear\Licenses\components) and checks that
THIRD-PARTY-NOTICES.txt names exactly what the program ships.

.DESCRIPTION
The program ships NuGet packages (and, in the Store edition, the .NET runtime) whose licenses ask for their notices to travel with the
binaries. THIRD-PARTY-NOTICES.txt is written by hand (what each component is for, its license, where its source is); the files in
Licenses\components are the notice files of the packages, copied unchanged, as RFiDGear\Licenses\components.json lists them. This script
copies them (and the license of RFiDGear itself, RFiDGear-LICENSE.txt, from the file LICENSE) and says what is wrong:

  * a package in RFiDGear.deps.json that has files in the output and is not named "<id> <version>" in THIRD-PARTY-NOTICES.txt (the whole
    name and the whole version: "LibLogicalAccessNetCE.Native 3.7.0" is not "LibLogicalAccessNetCE.Native 3.7.0.2"),
  * the SQL driver of the Card Check Assistant, the .NET runtime that a self-contained publish carries (the version that the SDK bundles),
    and C#/WinRT (the version of WinRT.Runtime.dll in the payload of the Store package) that THIRD-PARTY-NOTICES.txt does not name
    with the version that the build uses,
  * a notice file that is not in the NuGet cache (restore the projects first), or that is not the one of the package.

A test (ThirdPartyNoticesTests) makes the check of the package list in a build, so a new or updated package cannot be merged without a
look at its license.

.PARAMETER DepsJson
RFiDGear.deps.json of a build of the host for the runtime identifier of the Store package (win10-x64): for example from
dotnet publish RFiDGear\RFiDGear.csproj -c Release -r win10-x64 --self-contained -p:Platform=x64 -p:UseRidGraph=true -o <folder>.
Default: the deps.json of the Debug build for x64, which has the packages of the graph but no runtime.

.PARAMETER Check
Only check; copy nothing.

.PARAMETER FetchStatic
Download the license texts that are not part of a package (the "static" entries of components.json) when they are missing.
#>
[CmdletBinding()]
param(
    [string]$DepsJson,
    [switch]$Check,
    [switch]$FetchStatic
)

$ErrorActionPreference = 'Stop'
# the Store build runs this under the strict mode of its own script: the same rules here, in either case
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$licenses = Join-Path $repo 'RFiDGear\Licenses'
$components = Join-Path $licenses 'components'

# The global packages folder that a restore uses: NUGET_PACKAGES, else what NuGet reports (a NuGet.Config may move it), else the default.
function Get-GlobalPackagesFolder {
    if ($env:NUGET_PACKAGES) {
        return $env:NUGET_PACKAGES
    }

    $line = @(dotnet nuget locals global-packages --list 2>$null) | Where-Object { $_ -match 'global-packages:' } | Select-Object -First 1
    if ($line) {
        $folder = ($line -replace '^.*global-packages:\s*', '').Trim()
        if ($folder) {
            return $folder
        }
    }

    return Join-Path $env:USERPROFILE '.nuget\packages'
}

$cache = Get-GlobalPackagesFolder

if (-not $DepsJson) {
    $DepsJson = Get-ChildItem -Path (Join-Path $repo 'RFiDGear\bin\x64\Debug') -Filter 'RFiDGear.deps.json' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $DepsJson -or -not (Test-Path -LiteralPath $DepsJson)) {
    throw 'RFiDGear.deps.json was not found: build the host (dotnet build RFiDGear\RFiDGear.csproj -p:Platform=x64) or pass -DepsJson.'
}

$problems = New-Object System.Collections.Generic.List[string]
$notices = Get-Content -Raw -LiteralPath (Join-Path $licenses 'THIRD-PARTY-NOTICES.txt')

# "<name> <version>" as a whole: not followed by more of a name or a version ("1.2.3-preview" is not "1.2.3-preview.next", and
# "3.7.0" is not "3.7.0.2"; a period that ends a sentence is no part of a version), and not the end of a longer name
function Test-Named([string]$Name, [string]$Version) {
    return [regex]::IsMatch($notices, '(?<![0-9A-Za-z_.\-])' + [regex]::Escape("$Name $Version") + '(?![0-9A-Za-z_\-]|\.[0-9A-Za-z])')
}

# a checkout may convert the line endings of text files (core.autocrlf), the NuGet cache has the files as the packages made them: files are
# the same when their text is
function Get-TextHash([string]$Path) {
    $text = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '') } finally { $sha.Dispose() }
}

# The pin of a static entry: the hash of its address and its text together (text with LF line endings), so that neither a different
# address nor a different text is taken unseen.
function Get-StaticPin([string]$Url, [string]$Path) {
    $text = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Url + "`n" + $text))).Replace('-', '') } finally { $sha.Dispose() }
}

# ---- what the program ships
$deps = Get-Content -Raw -LiteralPath $DepsJson | ConvertFrom-Json
$target = @($deps.targets.PSObject.Properties) | Sort-Object { $_.Name.Length } | Select-Object -Last 1
$shipped = foreach ($library in $target.Value.PSObject.Properties) {
    $names = $library.Value.PSObject.Properties.Name
    # a runtime target counts only for Windows: the setups and the Store package leave out the natives of Linux and macOS
    $windowsAssets = $false
    if ($names -contains 'runtimeTargets') {
        $windowsAssets = @($library.Value.runtimeTargets.PSObject.Properties | Where-Object { $_.Value.PSObject.Properties.Name -contains 'rid' -and $_.Value.rid -like 'win*' }).Count -gt 0
    }

    if ($deps.libraries.($library.Name).type -eq 'package' -and ($names -contains 'runtime' -or $names -contains 'native' -or $windowsAssets)) {
        $id, $version = $library.Name -split '/', 2
        [pscustomobject]@{ Id = $id; Version = $version }
    }
}

foreach ($package in $shipped) {
    if (-not (Test-Named $package.Id $package.Version)) {
        $problems.Add("THIRD-PARTY-NOTICES.txt does not name '$($package.Id) $($package.Version)'.")
    }
}

# ---- what the build uses besides the graph of the host
$cardCheck = Get-Content -Raw -LiteralPath (Join-Path $repo 'RFiDGear.ExtensionLibraries\CardCheck\RFiDGear.ExtensionLibraries.CardCheck.csproj')
$sqlClient = [regex]::Match($cardCheck, 'Include="System\.Data\.SqlClient" Version="([^"]+)"').Groups[1].Value
$sni = [regex]::Match($cardCheck, 'Include="runtime\.win-x64\.runtime\.native\.System\.Data\.SqlClient\.sni" Version="([^"]+)"').Groups[1].Value
$sniX86 = [regex]::Match($cardCheck, 'Include="runtime\.win-x86\.runtime\.native\.System\.Data\.SqlClient\.sni" Version="([^"]+)"').Groups[1].Value
# A self-contained publish names the runtime packs that it carries in its own deps.json (runtimepack.<id>/<version>): those are what is
# packed, whatever SDK is installed here or whatever RuntimeFrameworkVersion the publish was made with. Only a framework-dependent
# input has none, and the version that the SDK bundles is the best there is.
$runtime = $null
$desktop = $null
foreach ($library in $deps.libraries.PSObject.Properties) {
    if ($library.Value.type -eq 'runtimepack') {
        $packId, $packVersion = ($library.Name -replace '^runtimepack\.', '') -split '/', 2
        if ($packId -like 'Microsoft.NETCore.App.Runtime.*') { $runtime = $packVersion }
        elseif ($packId -like 'Microsoft.WindowsDesktop.App.Runtime.*') { $desktop = $packVersion }
    }
}

if (-not $runtime) {
    $runtime = (dotnet msbuild (Join-Path $repo 'RFiDGear\RFiDGear.csproj') -getProperty:BundledNETCoreAppPackageVersion -nologo 2>$null | Select-Object -Last 1)
    if ($runtime) { $runtime = $runtime.Trim() }
}

if (-not $desktop) { $desktop = $runtime }

$cswinrt = $null
$payload = dotnet msbuild (Join-Path $repo 'RFiDGear.Store\RFiDGear.Store.csproj') -p:Configuration=Release -p:Platform=x64 -t:GetStorePayload -getItem:StorePayloadFile -nologo 2>$null | Out-String
if ($payload.Contains('{')) {
    $winrt = ($payload.Substring($payload.IndexOf('{')) | ConvertFrom-Json).Items.StorePayloadFile | Where-Object { $_.FullPath -like '*\WinRT.Runtime.dll' } | Select-Object -First 1
    if ($winrt) { $cswinrt = ((Get-Item -LiteralPath $winrt.FullPath).VersionInfo.FileVersion -split '\.')[0..2] -join '.' }
}

$versions = @{ sqlclient = $sqlClient; sni = $sni; runtime = $runtime; desktop = $desktop; cswinrt = $cswinrt }
$requiredVersions = @(
    @('System.Data.SqlClient', $sqlClient), @('runtime.win-x64.runtime.native.System.Data.SqlClient.sni', $sni),
    @('runtime.win-x86.runtime.native.System.Data.SqlClient.sni', $sniX86),
    @('.NET', $runtime), @('Microsoft.Windows.CsWinRT', $cswinrt))
if ($desktop -ne $runtime) { $requiredVersions += ,@('.NET', $desktop) }
foreach ($required in $requiredVersions) {
    if (-not $required[1]) {
        $problems.Add("The version of '$($required[0])' that the build uses could not be found (build the Store assembly first: dotnet build RFiDGear.Store\RFiDGear.Store.csproj -c Release -p:Platform=x64).")
    }
    elseif (-not (Test-Named $required[0] $required[1])) {
        $problems.Add("THIRD-PARTY-NOTICES.txt does not name '$($required[0]) $($required[1])', the version that the build uses.")
    }
}

# The x86 package of the native SQL driver (the x86 extension package carries its sni.dll) has the notice files that the manifest takes
# from the x64 one: the same text, or the notices would have to name them apart.
foreach ($file in @('dotnet_library_license.txt', 'ThirdPartyNotices.txt')) {
    $x64File = if ($sni) { Join-Path $cache (Join-Path 'runtime.win-x64.runtime.native.system.data.sqlclient.sni' (Join-Path $sni $file)) } else { $null }
    $x86File = if ($sniX86) { Join-Path $cache (Join-Path 'runtime.win-x86.runtime.native.system.data.sqlclient.sni' (Join-Path $sniX86 $file)) } else { $null }
    if (-not $x64File -or -not $x86File -or -not (Test-Path -LiteralPath $x64File) -or -not (Test-Path -LiteralPath $x86File)) {
        $problems.Add("The notice file '$file' of the x64 or of the x86 package of the native SQL driver is not in the NuGet cache (restore the projects first).")
    }
    elseif ((Get-TextHash $x64File) -ne (Get-TextHash $x86File)) {
        $problems.Add("The notice file '$file' of the x86 package of the native SQL driver differs from the one of the x64 package: the notices have to name both.")
    }
}

# ---- the notice files
$manifest = Get-Content -Raw -LiteralPath (Join-Path $licenses 'components.json') | ConvertFrom-Json
if (-not $Check) {
    New-Item -ItemType Directory -Force -Path $components | Out-Null
}

foreach ($entry in $manifest.components) {
    $target = Join-Path $components $entry.to

    if ($entry.PSObject.Properties.Name -contains 'static') {
        # an address that names the version of the component: an update of the component must lead to a look at this entry
        if ($entry.PSObject.Properties.Name -contains 'version') {
            $expected = $versions[$entry.version]
            if (-not $expected -or -not [regex]::IsMatch($entry.static, '/v?' + [regex]::Escape($expected) + '[./]')) {
                $problems.Add("The address of components\$($entry.to) does not name the version $expected that the build uses ($($entry.version)): $($entry.static)")
            }
        }

        # The address and the text are pinned together by one hash (Get-StaticPin). Changing the address of an entry, or the text at an
        # address, is therefore never accepted unseen: the check fails, a different text is reported with its hash, and it replaces the file
        # only after that hash has been pinned in components.json on purpose.
        $pinned = if ($entry.PSObject.Properties.Name -contains 'sha256') { [string]$entry.sha256 } else { '' }
        if (-not $pinned) {
            $problems.Add("The static entry components\$($entry.to) has no sha256 (the pin: the hash of its address and of the text that it copies).")
            continue
        }

        $current = if (Test-Path -LiteralPath $target) { Get-StaticPin $entry.static $target } else { $null }
        if ($current -eq $pinned) {
            continue
        }

        if (-not ($FetchStatic -and -not $Check)) {
            $what = if ($current) { 'is not the address and text that components.json pins' } else { 'is missing' }
            $problems.Add("components\$($entry.to) $what (a copy of $($entry.static); pass -FetchStatic to download it).")
            continue
        }

        $download = [IO.Path]::GetTempFileName()
        try {
            Invoke-WebRequest -Uri $entry.static -OutFile $download -UseBasicParsing -TimeoutSec 60
            $downloaded = Get-StaticPin $entry.static $download
            if ($downloaded -eq $pinned) {
                Copy-Item -LiteralPath $download -Destination $target -Force
                '{0}  <-  {1}' -f $entry.to, $entry.static
            }
            else {
                $problems.Add("The text at $($entry.static) has the pin $downloaded (hash of address and text), not the pinned $pinned. Look at it; if it is the right notice, pin that hash in components.json and run this again.")
            }
        }
        finally {
            Remove-Item -LiteralPath $download -Force -ErrorAction SilentlyContinue
        }

        continue
    }

    $version = if ($entry.version -eq 'graph') { ($shipped | Where-Object { $_.Id -eq $entry.package } | Select-Object -First 1).Version } else { $versions[$entry.version] }
    $source = if ($version) { Join-Path $cache (Join-Path $entry.package.ToLowerInvariant() (Join-Path $version $entry.file)) } else { $null }
    if (-not $source -or -not (Test-Path -LiteralPath $source)) {
        $problems.Add("The notice file '$($entry.file)' of $($entry.package) $version is not in the NuGet cache (restore the projects first).")
        continue
    }

    if ($Check) {
        if (-not (Test-Path -LiteralPath $target) -or (Get-TextHash $target) -ne (Get-TextHash $source)) {
            $problems.Add("components\$($entry.to) is not the notice file of $($entry.package) $version.")
        }
    }
    else {
        Copy-Item -LiteralPath $source -Destination $target -Force
        '{0}  <-  {1} {2}' -f $entry.to, $entry.package, $version
    }
}

# every file of the folder is one that the manifest lists
$listed = @($manifest.components | ForEach-Object { $_.to })
foreach ($file in (Get-ChildItem -LiteralPath $components -File -ErrorAction SilentlyContinue)) {
    if ($listed -notcontains $file.Name) {
        $problems.Add("components\$($file.Name) is not in components.json.")
    }
}

# ---- the license of RFiDGear itself: the Store package has no license page of a setup, so the text travels in the folder
$own = Join-Path $licenses 'RFiDGear-LICENSE.txt'
if ($Check) {
    if (-not (Test-Path -LiteralPath $own) -or (Get-TextHash $own) -ne (Get-TextHash (Join-Path $repo 'LICENSE'))) {
        $problems.Add('Licenses\RFiDGear-LICENSE.txt is not the file LICENSE of the repository.')
    }
}
else {
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $own -Force
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Warning $_ }
    throw "$($problems.Count) problem(s) with the third-party notices."
}

Write-Output ("Packages with files in the output: {0}, and the SQL driver, .NET {1} and C#/WinRT {2}: all of them are named in THIRD-PARTY-NOTICES.txt." -f @($shipped).Count, $runtime, $cswinrt)
