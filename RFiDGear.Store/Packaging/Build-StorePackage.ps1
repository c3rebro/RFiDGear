<#
.SYNOPSIS
Builds the MSIX package of the Microsoft Store edition of RFiDGear (x64, self-contained).

.DESCRIPTION
The package carries the program with its own .NET runtime (a Store package cannot install the runtime), the assembly that talks
to the Store (RFiDGear.Store.dll and the two assemblies of the Windows SDK projection it calls through), and the Card Check
Assistant in the folder Extensions, and every further extension whose package (.rfext) is passed with -ExtensionPackage, with the
notices of that extension in Licenses\extensions (-ExtensionNotice). It carries no driver of any reader: a package cannot install
one, and the Store edition does not offer to.

The steps: look at the packages that were passed, publish the program, build the Store assembly, build the Card Check Assistant,
collect all of it and of the packages in one folder, check that nothing is in it that must not be, write the manifest and the logos, and pack the folder with
makeappx. The Store signs the package it receives, so an upload needs no signature. A package for a test on this machine does:
set RFIDGEAR_SIGN_PFX and RFIDGEAR_SIGN_PASSWORD and pass -Sign (Make-StorePackage.bat asks for the two and does all of this).

The identity (name, publisher) is in store-identity.json: the package that is built from it is the one to upload. With -TestIdentity,
or while the placeholders are still in the file, the package has the identity Placeholder.RFiDGear, is named -test.msix and the
script says that it cannot be uploaded. Windows refuses a signed package whose publisher is not the subject of the certificate: a
test package takes the publisher from the certificate that signs it, and a package with the identity of the file has to match it
(the certificate is looked at, and refused if it does not match, before anything is built).

.PARAMETER OutputFolder
Where the package is written. Default: RFiDGear.Store\bin\package.

.PARAMETER Sign
Signs the package with the certificate of RFIDGEAR_SIGN_PFX (password in RFIDGEAR_SIGN_PASSWORD), so that it can be installed on a
PC that trusts the certificate. The Store does not need a signature.

.PARAMETER TestIdentity
Makes a package for a test on this machine, whatever store-identity.json says: the identity is Placeholder.RFiDGear (another package
family than the app of the Store, so the two never replace each other on a PC), the publisher is taken from the certificate of
-Sign, so that any certificate can sign it, and the package is named -test.msix. It cannot be uploaded to the Store.

.PARAMETER ExtensionPackage
The package (.rfext) of a further extension, or a folder of them. The Store edition loads no extension that was added after the Store
signed the package, so an extension that belongs to it is built into the package: a private repository builds its extension and hands
the package over here. Several paths may be given, and the environment variable RFIDGEAR_STORE_EXTENSIONS (paths separated by
semicolons) is read when the parameter is not. Every package is looked at before anything is deleted or built (StoreExtensions.ps1:
the rules of the reader of packages of RFiDGear itself, the platform x64, the oldest RFiDGear that it names, the file version of the
extension against its manifest), and the script stops with a message that names the package when one is not as it must be, when two
carry the same extension, or when two carry a file of the same name with different content. The id, the version and the SHA-256 of
every extension are shown at the end. Without it the package holds the Card Check Assistant only.

.PARAMETER ExtensionNotice
The notice file (.txt) of a further extension, or a folder of them: the licenses of the libraries that the extension brings. A package
(.rfext) cannot carry them, and the Store package has to, so they are handed over here and go into Licenses\extensions next to
THIRD-PARTY-NOTICES.txt, which says that they are there (the notices of the Card Check Assistant are in that file itself). A file is
named after its extension: <id>.txt or <id>-<anything>.txt, for example RFiDGear.Extensions.Nfc-NOTICES.txt. Several paths may be given,
and the environment variable RFIDGEAR_STORE_EXTENSION_NOTICES (paths separated by semicolons) is read when the parameter is not. They are
looked at together with the packages, before anything is deleted or built: an extension without a notice file stops the script, and so
does a file that belongs to no extension that was passed, one that is empty, larger than 2 MB, not UTF-8 text, or has a name that is no
plain file name, and two files of the same name with different content.

.PARAMETER PassThru
Hands back the file of the package (a FileInfo) as the last thing it writes, so that a caller uses the package that this run made
and not the newest file of the folder.

.PARAMETER MakeAppx
makeappx.exe. Default: the newest of the Windows SDK.

.PARAMETER SignTool
signtool.exe, used with -Sign. Default: the newest of the Windows SDK.

.PARAMETER TimestampUrl
The time stamp server for -Sign.
#>
[CmdletBinding()]
param(
    [string]$OutputFolder,
    [switch]$Sign,
    [switch]$TestIdentity,
    [string[]]$ExtensionPackage,
    [string[]]$ExtensionNotice,
    [switch]$PassThru,
    [string]$MakeAppx,
    [string]$SignTool,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\RFiDGearBundleSetup\Release.Common.ps1')
. (Join-Path $PSScriptRoot 'StoreCertificate.ps1')
. (Join-Path $PSScriptRoot 'StoreExtensions.ps1')

Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$Platform = 'x64'

# What must never be in the package: a driver (a package cannot install one, and the policy of the Store is against it), an
# installer, the files of the self-update, and the natives of other platforms.
$ForbiddenFiles = @('*.sys', '*.inf', '*.cat', '*.msi', 'pnputil.exe', 'update.xml', 'update.zip', 'RFiDGearBundleSetup.exe')
$ForbiddenFolders = @('drivers', 'runtimes\linux-x64', 'runtimes\osx-x64', 'runtimes\win-x86', 'runtimes\win-arm64')

function Get-StoreIdentity {
    $path = Join-Path $PSScriptRoot 'store-identity.json'
    $identity = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json

    foreach ($key in 'name', 'publisher', 'publisherDisplayName') {
        if ([string]::IsNullOrWhiteSpace($identity.$key)) {
            throw "store-identity.json has no value for '$key'."
        }
    }

    return $identity
}

# The newest tool of the Windows SDK (makeappx.exe, signtool.exe).
function Find-WindowsKitTool {
    param([string]$Name)

    $found = Get-ChildItem -Path (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin\*\x64\$Name") -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName

    if (-not $found) {
        throw "$Name was not found in the Windows SDK; pass its path."
    }

    return $found
}

# A logo of the package, made from the icon of the program.
function Export-StoreAsset {
    param([string]$Icon, [string]$Path, [int]$Size)

    $source = New-Object System.Drawing.Icon($Icon, 256, 256)
    $original = $source.ToBitmap()
    $bitmap = New-Object System.Drawing.Bitmap($Size, $Size)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)

    try {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.DrawImage($original, 0, 0, $Size, $Size)
        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
        $original.Dispose()
        $source.Dispose()
    }
}

# Stops the script when the folder that is going to be packed holds something that must not be in a Store package.
function Assert-StageLayout {
    param([string]$Stage, [string[]]$ExtensionFile = @())

    $problems = @()

    foreach ($pattern in $ForbiddenFiles) {
        # @() because a search that finds nothing must add nothing (adding $null would add an element).
        $problems += @(Get-ChildItem -LiteralPath $Stage -Recurse -File -Filter $pattern | ForEach-Object { $_.FullName.Substring($Stage.Length + 1) })
    }

    foreach ($folder in $ForbiddenFolders) {
        if (Test-Path -LiteralPath (Join-Path $Stage $folder)) {
            $problems += $folder
        }
    }

    # The Card Check Assistant is named here although the plan of the extensions has it as well: a plan that lost it is caught.
    $required = @('RFiDGear.exe', 'RFiDGear.dll', 'coreclr.dll', 'pcscreaders.dll', 'RFiDGear.Store.dll', 'Microsoft.Windows.SDK.NET.dll',
        'WinRT.Runtime.dll', 'RFiDGear_en.chm', 'RFiDGear_de.chm', 'Extensions\RFiDGear.Extensions.CardCheckAssistant.dll',
        'Extensions\sni.dll', 'Extensions\System.Data.SqlClient.dll', 'AppxManifest.xml',
        'Licenses\THIRD-PARTY-NOTICES.txt', 'Licenses\RFiDGear-LICENSE.txt', 'Licenses\LGPL-3.0.txt', 'Licenses\GPL-3.0.txt',
        'Licenses\Apache-2.0.txt', 'Licenses\components.json', 'Licenses\components\DotNet-Runtime-THIRD-PARTY-NOTICES.txt') + $ExtensionFile

    # Every notice file that the index names (the list that docs\Update-ThirdPartyNotices.ps1 copies) has to be in the package, so that a
    # package with some of them missing is not made.
    $index = Join-Path $Stage 'Licenses\components.json'
    if (Test-Path -LiteralPath $index) {
        $required += @((Get-Content -Raw -LiteralPath $index | ConvertFrom-Json).components | ForEach-Object { 'Licenses\components\' + $_.to })
    }

    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Stage $file))) {
            $problems += "missing: $file"
        }
    }

    if ($problems.Count -gt 0) {
        throw ("The package folder is not as it must be:`n  " + ($problems -join "`n  "))
    }
}

$identity = Get-StoreIdentity
$version = Get-StoreVersion

# A package for a test on this machine has the test identity, whatever the file says: the publisher in the file is one that a
# certificate of one's own cannot have as its subject, and the package must not be the app of the Store on that PC.
if ($TestIdentity) {
    $identity = [pscustomobject]@{ name = $StoreTestIdentityName; publisher = 'CN=Placeholder'; publisherDisplayName = 'Placeholder' }
}

$isPlaceholder = $identity.name -like 'Placeholder.*'

# With -Sign the certificate is looked at before anything is built: a wrong password or a certificate that is not valid would
# otherwise show after minutes. The manifest names the publisher, and Windows refuses a package whose signature has a certificate
# with another subject. So a package for a test, whose identity is only a placeholder, takes the publisher from the certificate; a
# package with a real identity has to match it (the Store signs what is uploaded, so only a package for a test is signed).
$publisher = $identity.publisher
$publisherDisplayName = $identity.publisherDisplayName

if ($Sign) {
    if (-not $env:RFIDGEAR_SIGN_PFX -or -not (Test-Path -LiteralPath $env:RFIDGEAR_SIGN_PFX)) {
        throw 'Set RFIDGEAR_SIGN_PFX to the path of a .pfx file (a test certificate), and RFIDGEAR_SIGN_PASSWORD to its password.'
    }

    try {
        $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($env:RFIDGEAR_SIGN_PFX, [string]$env:RFIDGEAR_SIGN_PASSWORD)
    }
    catch {
        throw 'The certificate could not be opened: the password is wrong, or the file is not a .pfx.'
    }

    try {
        $check = Test-StoreSigningCertificate -Certificate $certificate

        if ($check.Problems.Count -gt 0) {
            throw ($check.Problems -join ' ')
        }

        foreach ($warning in $check.Warnings) {
            Write-Warning $warning
        }

        if ($isPlaceholder) {
            $publisher = $certificate.Subject
            $publisherDisplayName = $certificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
        }
        elseif ($identity.publisher -ne $certificate.Subject) {
            throw "The publisher of the package ('$($identity.publisher)', from store-identity.json) is not the subject of the certificate ('$($certificate.Subject)'): Windows refuses a package whose signature has another subject. The Store signs a package that is uploaded, so sign only a package for a test, with a certificate whose subject is the publisher of Partner Center, or pass -TestIdentity to make a package for a test that any certificate can sign."
        }
    }
    finally {
        $certificate.Dispose()
    }
}

if (-not $OutputFolder) {
    $OutputFolder = Join-Path $script:RepositoryRoot 'RFiDGear.Store\bin\package'
}

$OutputFolder = Resolve-FullPath $OutputFolder
$suffix = if ($isPlaceholder) { '-test' } else { '' }
$package = Join-Path $OutputFolder "RFiDGear-$version-$Platform$suffix.msix"
$work = Join-Path $OutputFolder 'work'
$stage = Join-Path $work 'stage'

if (-not $MakeAppx) {
    $MakeAppx = Find-WindowsKitTool 'makeappx.exe'
}

# The packages of further extensions are looked at before anything is deleted or built: a package that is not as it must be would
# otherwise show after minutes. They are read into memory, so the files that are written are the ones that were checked, and a package
# inside the work folder (cleared below) is refused. The collisions among them are looked at now as well; the Card Check Assistant,
# which is built below, goes through the same check with them.
$suppliedExtensions = @()
$requestedPackages = @(Get-StoreExtensionPackageRequest -Path $ExtensionPackage)
if ($requestedPackages.Count -gt 0) {
    $suppliedExtensions = @(Resolve-StoreExtensionPackagePath -Path $requestedPackages -NotUnder $work | ForEach-Object { Read-StoreExtensionPackage -Path $_ -HostVersion ([version]$version) })
    [void](Get-StoreExtensionPlan -Package $suppliedExtensions)
}

# Their notices (the licenses of the libraries that they bring) are looked at in the same place and for the same reason. Every extension
# that was passed needs a file, and every file has to belong to one of them: a package carries no notices, so without this a Store
# package could ship an extension whose libraries nobody was told about.
$requestedNotices = @(Get-StoreExtensionNoticeRequest -Path $ExtensionNotice)
$noticePlan = Get-StoreExtensionNoticePlan -Extension $suppliedExtensions -Notice @(Resolve-StoreExtensionNoticePath -Path $requestedNotices -NotUnder $work | ForEach-Object { Read-StoreExtensionNotice -Path $_ })

if (Test-Path -LiteralPath $work) {
    Remove-Item -LiteralPath $work -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $stage | Out-Null

$hostProject = Join-Path $script:RepositoryRoot 'RFiDGear\RFiDGear.csproj'
$storeProject = Join-Path $script:RepositoryRoot 'RFiDGear.Store\RFiDGear.Store.csproj'
$extensionProject = Join-Path $script:RepositoryRoot 'RFiDGear.Extensions\CardCheckAssistant\RFiDGear.Extensions.CardCheckAssistant.csproj'

# The runtime identifier is the old one (win10-x64) on purpose: the natives of LibLogicalAccess are filed under it in their NuGet
# package, and a publish for win-x64 leaves all 46 of them out, which would leave the PC/SC reader dead. The old runtime
# identifiers are known to the SDK only with the old runtime identifier graph, which is switched on for every project of the build.
Invoke-Step 'publish the program (self-contained, x64)' {
    dotnet publish $hostProject -c Release -r win10-x64 --self-contained true -p:Platform=$Platform -p:UseRidGraph=true -o (Join-Path $work 'host') --nologo -v:minimal
}

Invoke-Step 'build the Store assembly' {
    dotnet build $storeProject -c Release -p:Platform=$Platform --nologo -v:minimal
}

# The package (.rfext) of the Card Check Assistant is written into a folder of this run, and asked for by name: the build of an
# extension makes its package by default, but a failure of that step is only a warning unless the package is asked for, and the
# build would then succeed and leave an old package of an earlier build in the folder where this script looks.
$extensionPackages = Join-Path $work 'extension'

# The package takes every library of the output folder of the extension (PackExtension.targets): nothing of an earlier build may be
# left in it (a library that is not built any more, one that was copied in by hand), so the folder is cleared and the build is not
# incremental, as Build-Release.ps1 does. The deploy step of the extension build copies into a real RFiDGear when the machine says
# so (deploy.local.props, RFIDGEAR_DEPLOY_EXTENSIONS): it is off here, whatever the machine says.
$extensionOutput = Join-Path (Split-Path -Parent $extensionProject) "bin\$Platform\Release"
Remove-Item -LiteralPath $extensionOutput -Recurse -Force -ErrorAction SilentlyContinue

Invoke-Step 'build the Card Check Assistant' {
    dotnet build $extensionProject -c Release -p:Platform=$Platform -p:PackExtension=true "-p:ExtensionPackageFolder=$extensionPackages" -p:DeployExtensionsToRFiDGear=false --no-incremental --nologo -v:minimal
}

Write-Output '== collect the files'
Get-ChildItem -LiteralPath (Join-Path $work 'host') -Force | Where-Object { $_.Extension -ne '.pdb' } | Copy-Item -Destination $stage -Recurse -Force

$payloadJson = & dotnet msbuild $storeProject -p:Configuration=Release -p:Platform=$Platform -t:GetStorePayload -getItem:StorePayloadFile -nologo
if ($LASTEXITCODE -ne 0) {
    throw "The payload of the Store assembly could not be read (exit code $LASTEXITCODE)."
}

foreach ($item in ($payloadJson | ConvertFrom-Json).Items.StorePayloadFile) {
    Copy-Item -LiteralPath $item.FullPath -Destination $stage -Force
}

# Not named $extensionPackage: variable names are not case sensitive, and that is the parameter (a [string[]]), which would turn the
# files into their paths.
$assistantPackage = @(Get-ChildItem -LiteralPath $extensionPackages -Filter "*-$Platform.rfext")

if ($assistantPackage.Count -ne 1) {
    throw "The build of the Card Check Assistant made $($assistantPackage.Count) packages (.rfext) for Release in its own folder; exactly one was expected."
}

# The Card Check Assistant goes through the same checks as every other extension, and the files of all of them are written together
# (two extensions with a file of the same name and different content are refused here, with the names of both packages).
$assistant = Read-StoreExtensionPackage -Path $assistantPackage[0].FullName -HostVersion ([version]$version)
$extensionPlan = Get-StoreExtensionPlan -Package (@($assistant) + $suppliedExtensions)
Write-StoreExtensionPlan -Plan $extensionPlan -Destination (Join-Path $stage 'Extensions')
Write-StoreExtensionNoticePlan -Plan $noticePlan -Destination (Join-Path $stage $StoreExtensionNoticeFolder)

Write-Output '== logos and manifest'
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null
$icon = Join-Path $script:RepositoryRoot 'RFiDGear\Resources\logo.ico'
Export-StoreAsset -Icon $icon -Path (Join-Path $assets 'Square44x44Logo.png') -Size 44
Export-StoreAsset -Icon $icon -Path (Join-Path $assets 'Square150x150Logo.png') -Size 150
Export-StoreAsset -Icon $icon -Path (Join-Path $assets 'StoreLogo.png') -Size 50

$manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.template.xml')
$values = @{
    IdentityName         = $identity.name
    Publisher            = $publisher
    PublisherDisplayName = $publisherDisplayName
    Version              = $version
}

foreach ($key in $values.Keys) {
    $manifest = $manifest.Replace("{{$key}}", [System.Security.SecurityElement]::Escape($values[$key]))
}

if ($manifest -match '\{\{') {
    throw 'The manifest still has a {{value}} that was not filled in.'
}

[xml]$manifest | Out-Null
[System.IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

Assert-StageLayout -Stage $stage -ExtensionFile (@(Get-StoreExtensionRequiredFile -Plan $extensionPlan) + @(Get-StoreExtensionNoticeRequiredFile -Plan $noticePlan))

# The notices say which packages, which runtime and which C#/WinRT the package carries. Assert-StageLayout only sees that their files are
# there; this looks at what the publish above really made (an SDK that rolls forward carries another runtime than the one the notices
# name). It stops the build before the package is made, with the list of what to look at (docs/Update-ThirdPartyNotices.ps1).
Write-Output '== check the third-party notices against this build'
& (Join-Path $script:RepositoryRoot 'docs\Update-ThirdPartyNotices.ps1') -Check -DepsJson (Join-Path $work 'host\RFiDGear.deps.json')

Invoke-Step 'pack the folder (makeappx)' {
    & $MakeAppx pack /d $stage /p $package /o
}

if ($Sign) {
    if (-not $env:RFIDGEAR_SIGN_PFX -or -not (Test-Path -LiteralPath $env:RFIDGEAR_SIGN_PFX)) {
        throw 'Set RFIDGEAR_SIGN_PFX to the path of a .pfx file (a test certificate whose subject is the publisher of the manifest), and RFIDGEAR_SIGN_PASSWORD to its password.'
    }

    if (-not $SignTool) {
        $SignTool = Find-WindowsKitTool 'signtool.exe'
    }

    $timestampServer = $TimestampUrl

    Invoke-Step 'sign the package' {
        & $SignTool sign /f $env:RFIDGEAR_SIGN_PFX /p $env:RFIDGEAR_SIGN_PASSWORD /fd SHA256 /tr $timestampServer /td SHA256 $package
    }

    Write-Output "Signed for the publisher: $publisher"
}

Remove-Item -LiteralPath $work -Recurse -Force

$info = Get-Item -LiteralPath $package
Write-Output "Package: $($info.FullName)"
Write-Output ("Size: {0:N1} MB, version {1}, SHA-256 {2}" -f ($info.Length / 1MB), $version, (Get-FileSha256 $package))

foreach ($extension in $extensionPlan.Extensions) {
    Write-Output ("Extension: {0} {1}, package {2}, SHA-256 {3}" -f $extension.Id, $extension.Version, $extension.Name, $extension.Sha256)
}

# Licenses\THIRD-PARTY-NOTICES.txt covers the program and the Card Check Assistant; the notices of every other extension are the files
# of Licenses\extensions, which the plan made sure of (an extension without one stops the build before it starts).
foreach ($notice in $noticePlan.Files) {
    Write-Output ("Notice: {0} (extension {1}), SHA-256 {2}" -f $notice.Name, $notice.Extension, $notice.Sha256)
}

if ($isPlaceholder) {
    Write-Warning 'This package has the placeholder identity (-TestIdentity, or the placeholders are still in store-identity.json): it is for a test on this machine and cannot be uploaded to the Store.'
}

if ($PassThru) {
    $info
}
