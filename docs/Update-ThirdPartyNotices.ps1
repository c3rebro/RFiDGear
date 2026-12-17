<#
.SYNOPSIS
Refreshes the notice files of the third-party components that RFiDGear ships (RFiDGear\Licenses\components) from the NuGet cache, and
checks that RFiDGear\Licenses\THIRD-PARTY-NOTICES.txt names every package that the program ships, with its version.

.DESCRIPTION
The program ships NuGet packages (and, in the Store edition, the .NET runtime) whose licenses ask for their notices to travel with the
binaries. THIRD-PARTY-NOTICES.txt is written by hand (what each component is for, its license, where its source is); the files in
Licenses\components are the notice files of the packages, copied unchanged. This script copies them and says what is missing:

  * a package in RFiDGear.deps.json that has files in the output and is not named "<id> <version>" in THIRD-PARTY-NOTICES.txt,
  * a package whose notice file it knows and that is not in the NuGet cache (restore the project first).

A test (ThirdPartyNoticesTests) makes the same check of the package list in a build, so a new or updated package cannot be merged without
a look at its license.

.PARAMETER DepsJson
RFiDGear.deps.json of a build of the host. Default: the one of the Debug build for x64 (build the host first).

.PARAMETER Check
Only check; copy nothing.
#>
[CmdletBinding()]
param(
    [string]$DepsJson,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$licenses = Join-Path $repo 'RFiDGear\Licenses'
$components = Join-Path $licenses 'components'
$cache = Join-Path $env:USERPROFILE '.nuget\packages'

if (-not $DepsJson) {
    $DepsJson = Get-ChildItem -Path (Join-Path $repo 'RFiDGear\bin\x64\Debug') -Filter 'RFiDGear.deps.json' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $DepsJson -or -not (Test-Path -LiteralPath $DepsJson)) {
    throw 'RFiDGear.deps.json was not found: build the host (dotnet build RFiDGear\RFiDGear.csproj -p:Platform=x64) or pass -DepsJson.'
}

$deps = Get-Content -Raw -LiteralPath $DepsJson | ConvertFrom-Json
$target = @($deps.targets.PSObject.Properties) | Sort-Object { $_.Name.Length } | Select-Object -Last 1
$shipped = foreach ($library in $target.Value.PSObject.Properties) {
    $names = $library.Value.PSObject.Properties.Name
    if ($deps.libraries.($library.Name).type -eq 'package' -and ($names -contains 'runtime' -or $names -contains 'native' -or $names -contains 'runtimeTargets')) {
        $id, $version = $library.Name -split '/', 2
        [pscustomobject]@{ Id = $id; Version = $version }
    }
}

$problems = New-Object System.Collections.Generic.List[string]
$notices = Get-Content -Raw -LiteralPath (Join-Path $licenses 'THIRD-PARTY-NOTICES.txt')
foreach ($package in $shipped) {
    if (-not $notices.Contains("$($package.Id) $($package.Version)")) {
        $problems.Add("THIRD-PARTY-NOTICES.txt does not name '$($package.Id) $($package.Version)'.")
    }
}

# the version of a package that the program does not take through its own graph (the SQL driver of the Card Check Assistant, the runtime packs
# of the Store package, the projection of the Windows runtime): the one that the project asks for, else the newest of the cache
function Get-CachedVersion([string]$Id, [string]$Prefix) {
    $folder = Join-Path $cache $Id.ToLowerInvariant()
    if (-not (Test-Path -LiteralPath $folder)) { return $null }
    $candidates = Get-ChildItem -LiteralPath $folder -Directory | Where-Object { $_.Name -like "$Prefix*" }
    $best = $candidates | Sort-Object { [version]($_.Name -replace '[-+].*', '') } | Select-Object -Last 1
    if ($best) { return $best.Name }
    return $null
}

# A checkout may convert the line endings of text files (core.autocrlf), the NuGet cache has the files as the packages made them:
# files are the same when their text is.
function Get-TextHash([string]$Path) {
    $text = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))) } finally { $sha.Dispose() }
}

$cardCheck = Get-Content -Raw -LiteralPath (Join-Path $repo 'RFiDGear.ExtensionLibraries\CardCheck\RFiDGear.ExtensionLibraries.CardCheck.csproj')
$sqlClient = [regex]::Match($cardCheck, 'Include="System\.Data\.SqlClient" Version="([^"]+)"').Groups[1].Value
$sni = [regex]::Match($cardCheck, 'Include="runtime\.win-x64\.runtime\.native\.System\.Data\.SqlClient\.sni" Version="([^"]+)"').Groups[1].Value

function Get-ShippedVersion([string]$Id) {
    $found = $shipped | Where-Object { $_.Id -eq $Id } | Select-Object -First 1
    if ($found) { return $found.Version }
    return $null
}

# target name = package id, version (from the graph, or fixed), file in the package
$map = @(
    @{ To = 'BouncyCastle.Cryptography-LICENSE.md'; Id = 'BouncyCastle.Cryptography'; File = 'LICENSE.md' },
    @{ To = 'CommunityToolkit.Mvvm-LICENSE.md'; Id = 'CommunityToolkit.Mvvm'; File = 'License.md' },
    @{ To = 'CommunityToolkit.Mvvm-ThirdPartyNotices.txt'; Id = 'CommunityToolkit.Mvvm'; File = 'ThirdPartyNotices.txt' },
    @{ To = 'Elatec.NET-LICENSE.txt'; Id = 'Elatec.NET'; File = 'LICENSE' },
    @{ To = 'GemBox.Pdf-EULA.txt'; Id = 'GemBox.Pdf'; File = 'licenses\EULA.txt' },
    @{ To = 'Newtonsoft.Json-LICENSE.md'; Id = 'Newtonsoft.Json'; File = 'LICENSE.md' },
    @{ To = 'Pkcs11Interop-NOTICE.txt'; Id = 'Pkcs11Interop'; File = 'NOTICE.txt' },
    @{ To = 'SkiaSharp-LICENSE.txt'; Id = 'SkiaSharp'; File = 'LICENSE.txt' },
    @{ To = 'SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt'; Id = 'SkiaSharp'; File = 'THIRD-PARTY-NOTICES.txt' },
    @{ To = 'Nerdbank.MessagePack-THIRD-PARTY-NOTICES.txt'; Id = 'Nerdbank.MessagePack'; File = 'THIRD-PARTY-NOTICES.TXT' },
    @{ To = 'Nerdbank.Streams-NOTICE.txt'; Id = 'Nerdbank.Streams'; File = 'NOTICE' },
    @{ To = 'StreamJsonRpc-NOTICE.txt'; Id = 'StreamJsonRpc'; File = 'NOTICE' },
    @{ To = 'Microsoft.VisualStudio.Threading-NOTICE.txt'; Id = 'Microsoft.VisualStudio.Threading.Only'; File = 'NOTICE' },
    @{ To = 'Microsoft.VisualStudio.Validation-NOTICE.txt'; Id = 'Microsoft.VisualStudio.Validation'; File = 'NOTICE' },
    @{ To = 'Microsoft.Extensions-THIRD-PARTY-NOTICES.txt'; Id = 'Microsoft.Extensions.Logging'; File = 'THIRD-PARTY-NOTICES.TXT' },
    @{ To = 'System.IO.Ports-THIRD-PARTY-NOTICES.txt'; Id = 'System.IO.Ports'; File = 'THIRD-PARTY-NOTICES.TXT' },
    @{ To = 'System.Runtime.WindowsRuntime-THIRD-PARTY-NOTICES.txt'; Id = 'System.Runtime.WindowsRuntime'; File = 'THIRD-PARTY-NOTICES.TXT' },
    @{ To = 'DotNet-LICENSE.txt'; Id = 'System.IO.Ports'; File = 'LICENSE.TXT' },
    @{ To = 'DotNet-Runtime-THIRD-PARTY-NOTICES.txt'; Id = 'Microsoft.NETCore.App.Runtime.win-x64'; File = 'THIRD-PARTY-NOTICES.TXT'; Version = (Get-CachedVersion 'Microsoft.NETCore.App.Runtime.win-x64' '10.') },
    @{ To = 'DotNet-Desktop-Runtime-LICENSE.txt'; Id = 'Microsoft.WindowsDesktop.App.Runtime.win-x64'; File = 'LICENSE'; Version = (Get-CachedVersion 'Microsoft.WindowsDesktop.App.Runtime.win-x64' '10.') },
    @{ To = 'Microsoft.Windows.CsWinRT-LICENSE.txt'; Id = 'Microsoft.Windows.CsWinRT'; File = 'LICENSE'; Version = (Get-CachedVersion 'Microsoft.Windows.CsWinRT' '2.') },
    @{ To = 'Microsoft.Windows.CsWinRT-NOTICE.txt'; Id = 'Microsoft.Windows.CsWinRT'; File = 'NOTICE.txt'; Version = (Get-CachedVersion 'Microsoft.Windows.CsWinRT' '2.') },
    @{ To = 'System.Data.SqlClient-LICENSE.txt'; Id = 'System.Data.SqlClient'; File = 'LICENSE.TXT'; Version = $sqlClient },
    @{ To = 'SqlClient-SNI-dotnet_library_license.txt'; Id = 'runtime.win-x64.runtime.native.System.Data.SqlClient.sni'; File = 'dotnet_library_license.txt'; Version = $sni },
    @{ To = 'SqlClient-SNI-ThirdPartyNotices.txt'; Id = 'runtime.win-x64.runtime.native.System.Data.SqlClient.sni'; File = 'ThirdPartyNotices.txt'; Version = $sni }
)

if (-not $Check) {
    New-Item -ItemType Directory -Force -Path $components | Out-Null
}

foreach ($entry in $map) {
    $version = if ($entry.Version) { $entry.Version } else { Get-ShippedVersion $entry.Id }
    $source = if ($version) { Join-Path $cache (Join-Path $entry.Id.ToLowerInvariant() (Join-Path $version $entry.File)) } else { $null }
    if (-not $source -or -not (Test-Path -LiteralPath $source)) {
        $problems.Add("The notice file '$($entry.File)' of $($entry.Id) $version is not in the NuGet cache (restore the projects first).")
        continue
    }

    $target = Join-Path $components $entry.To
    if ($Check) {
        if (-not (Test-Path -LiteralPath $target) -or (Get-TextHash $target) -ne (Get-TextHash $source)) {
            $problems.Add("components\$($entry.To) is not the notice file of $($entry.Id) $version.")
        }
    }
    else {
        Copy-Item -LiteralPath $source -Destination $target -Force
        '{0}  <-  {1} {2}' -f $entry.To, $entry.Id, $version
    }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Warning $_ }
    throw "$($problems.Count) problem(s) with the third-party notices."
}

Write-Output ("Packages with files in the output: {0}; all of them are named in THIRD-PARTY-NOTICES.txt." -f @($shipped).Count)
