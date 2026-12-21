<#
.SYNOPSIS
Builds the Store package and signs it with a test certificate of yours, so that it can be installed on this PC.

.DESCRIPTION
Asks for the certificate (the .pfx file) and for its password, which is typed hidden. Both go into the environment variables that
Build-StorePackage.ps1 reads (RFIDGEAR_SIGN_PFX, RFIDGEAR_SIGN_PASSWORD) for this run only: nothing is written to a file, and the
variables are put back as they were when the script ends.

Before the build, which takes a while, it checks what a typing error would otherwise show only at the end: the certificate file
opens with the password, it has a private key, it is valid now, and it is meant for code signing. It tells you if this PC does not
trust it (Windows then installs nothing that it signed). Then it shows what it is going to make and asks once. When the package is
made it offers to install it for your user.

The package is for a test on this machine and is made with -TestIdentity: it has the identity Placeholder.RFiDGear whatever
store-identity.json says (the identity of the app of the Store), so any certificate will do, and a test package and the app from
the Store never replace each other on a PC. Its publisher is taken from the certificate (Windows refuses a package whose publisher
is not the subject of the certificate that signed it). Nothing is uploaded: the Store signs a package that is uploaded, and needs
none; for the package to upload run Build-StorePackage.ps1 without -Sign.

With -ExtensionPackage the package also holds the extensions whose packages (.rfext) are given, as Build-StorePackage.ps1 does: they
are looked at before the question, so a package that is not as it must be is found before the build, and the summary lists them. The
notices of those extensions are handed over with -ExtensionNotice (a file for each, see Build-StorePackage.ps1) and are looked at the
same way: an extension without one is found before the build.

.PARAMETER Certificate
The .pfx file. Asked for when it is not given; Enter takes the value of RFIDGEAR_SIGN_PFX if that is set.

.PARAMETER Password
The password of the certificate, as a SecureString. Asked for (hidden) when it is not given.

.PARAMETER OutputFolder
Where the package is written. Default: RFiDGear.Store\bin\package.

.PARAMETER ExtensionPackage
The package (.rfext) of a further extension, or a folder of them (see Build-StorePackage.ps1). RFIDGEAR_STORE_EXTENSIONS is read when
the parameter is not given.

.PARAMETER ExtensionNotice
The notice file (.txt) of a further extension, or a folder of them (see Build-StorePackage.ps1). RFIDGEAR_STORE_EXTENSION_NOTICES is read
when the parameter is not given.

.PARAMETER CheckOnly
Ask for everything and check it, then stop before the build. A way to try the certificate and the password.
#>
[CmdletBinding()]
param(
    [string]$Certificate,
    [securestring]$Password,
    [string]$OutputFolder,
    [string[]]$ExtensionPackage,
    [string[]]$ExtensionNotice,
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\RFiDGearBundleSetup\Release.Common.ps1')
. (Join-Path $PSScriptRoot 'StoreCertificate.ps1')
. (Join-Path $PSScriptRoot 'StoreExtensions.ps1')

if (-not $OutputFolder) {
    $OutputFolder = Join-Path $script:RepositoryRoot 'RFiDGear.Store\bin\package'
}

$OutputFolder = Resolve-FullPath $OutputFolder

# ---- the certificate and its password
if (-not $Certificate) {
    $default = $env:RFIDGEAR_SIGN_PFX
    $question = 'Test certificate (.pfx file)'
    if ($default) {
        $question += " [$default]"
    }

    $Certificate = Read-Host $question
    if (-not $Certificate) {
        $Certificate = $default
    }
}

if (-not $Certificate) {
    throw 'No certificate given.'
}

# A path that was dragged into the window comes with quotes.
$pfx = Resolve-FullPath $Certificate.Trim().Trim('"')
if (-not (Test-Path -LiteralPath $pfx -PathType Leaf)) {
    throw "The certificate file does not exist: '$pfx'."
}

if (-not $Password) {
    $Password = Read-Host 'Password of the certificate (not shown)' -AsSecureString
}

if ($Password.Length -eq 0) {
    throw 'No password given.'
}

try {
    $opened = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfx, $Password)
}
catch {
    throw 'The certificate could not be opened: the password is wrong, or the file is not a .pfx.'
}

try {
    $check = Test-StoreSigningCertificate -Certificate $opened

    if ($check.Problems.Count -gt 0) {
        throw ($check.Problems -join ' ')
    }

    $subject = $opened.Subject
    $validTo = $opened.NotAfter.ToString('yyyy-MM-dd')
}
finally {
    $opened.Dispose()
}

# ---- the packages of further extensions: looked at before the question, like the certificate
$extensionPaths = @()
$extensionPackages = @()
$requestedPackages = @(Get-StoreExtensionPackageRequest -Path $ExtensionPackage)
if ($requestedPackages.Count -gt 0) {
    $storeVersion = [version](Get-StoreVersion)
    $extensionPaths = @(Resolve-StoreExtensionPackagePath -Path $requestedPackages -NotUnder (Join-Path $OutputFolder 'work'))
    $extensionPackages = @($extensionPaths | ForEach-Object { Read-StoreExtensionPackage -Path $_ -HostVersion $storeVersion })
    [void](Get-StoreExtensionPlan -Package $extensionPackages)
}

# ---- their notices: looked at at the same time, so that an extension without a notice file is found before the build
$requestedNotices = @(Get-StoreExtensionNoticeRequest -Path $ExtensionNotice)
$noticePaths = @(Resolve-StoreExtensionNoticePath -Path $requestedNotices -NotUnder (Join-Path $OutputFolder 'work'))
$noticePlan = Get-StoreExtensionNoticePlan -Extension $extensionPackages -Notice @($noticePaths | ForEach-Object { Read-StoreExtensionNotice -Path $_ })

Write-Output ''
Write-Output "Certificate  $subject (valid until $validTo)"
Write-Output "Package      $StoreTestIdentityName (the test identity), publisher $subject (taken from the certificate)"
Write-Output "Result       $OutputFolder"
foreach ($extension in $extensionPackages) {
    Write-Output "Extension    $($extension.Id) $($extension.Version) ($($extension.Name))"
}
foreach ($notice in $noticePlan.Files) {
    Write-Output "Notice       $($notice.Name) (extension $($notice.Extension))"
}

foreach ($warning in $check.Warnings) {
    Write-Warning $warning
}

Write-Output ''

if ($CheckOnly) {
    Write-Output 'Everything is in order. Nothing was built (-CheckOnly).'
    return
}

$answer = Read-Host 'Build and sign the package now? It takes a few minutes. [y/N]'
if ($answer -notmatch '^(y|yes|j|ja)$') {
    Write-Output 'Cancelled, nothing was done.'
    return
}

# ---- build and sign
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
try {
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

$built = $null

# The packages that were looked at above, as full paths (Build-StorePackage.ps1 looks at them again: it is a script of its own). They are
# splatted on the line that calls it, next to -Sign -PassThru -TestIdentity, which a test pins.
$extensionArguments = @{}
if ($extensionPaths.Count -gt 0) {
    $extensionArguments['ExtensionPackage'] = $extensionPaths
}
if ($noticePaths.Count -gt 0) {
    $extensionArguments['ExtensionNotice'] = $noticePaths
}
$savedPfx = $env:RFIDGEAR_SIGN_PFX
$savedPassword = $env:RFIDGEAR_SIGN_PASSWORD
$env:RFIDGEAR_SIGN_PFX = $pfx
$env:RFIDGEAR_SIGN_PASSWORD = $plain
try {
    # -PassThru hands back the file of the package that this run made: what is offered for installation is that file, never the
    # newest .msix of the folder (a package of another build may be there).
    & (Join-Path $PSScriptRoot 'Build-StorePackage.ps1') -OutputFolder $OutputFolder -Sign -PassThru -TestIdentity @extensionArguments | ForEach-Object {
        if ($_ -is [System.IO.FileInfo]) {
            $built = $_
        }
        else {
            $_
        }
    }
}
finally {
    $env:RFIDGEAR_SIGN_PFX = $savedPfx
    $env:RFIDGEAR_SIGN_PASSWORD = $savedPassword
    $plain = $null
}

# ---- install
if (-not $built) {
    throw 'No package was made.'
}

Write-Output ''
$answer = Read-Host 'Install the package for your user now? A test package of the same name that is installed is replaced. [y/N]'
if ($answer -notmatch '^(y|yes|j|ja)$') {
    Write-Output "Not installed. To install it later: Add-AppxPackage -Path '$($built.FullName)'"
    return
}

# The Appx cmdlets are the ones of Windows PowerShell; the path goes through an environment variable, so that nothing in it needs quoting.
$env:RFIDGEAR_MSIX_PATH = $built.FullName
try {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command 'try { Add-AppxPackage -Path $env:RFIDGEAR_MSIX_PATH -ForceUpdateFromAnyVersion -ErrorAction Stop; ''Installed.'' } catch { ''Not installed: '' + $_.Exception.Message; exit 1 }'
    $installed = ($LASTEXITCODE -eq 0)
}
finally {
    Remove-Item Env:\RFIDGEAR_MSIX_PATH -ErrorAction SilentlyContinue
}

if ($installed) {
    Write-Output "To remove it again: Get-AppxPackage -Name $StoreTestIdentityName | Remove-AppxPackage"
}
else {
    # A caller (the batch file, a script) has to be able to tell a failed install from a good run.
    throw "The package was built and signed, but it was not installed (see above). It is here: '$($built.FullName)'."
}
