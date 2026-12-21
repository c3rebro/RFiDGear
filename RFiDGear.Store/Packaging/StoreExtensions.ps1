# Shared by Build-StorePackage.ps1 and Make-StorePackage.ps1 (dot-sourced; nothing runs here).
#
# The Store edition loads extensions only from the folder Extensions next to the program, and it loads no code that was added after
# the Store signed the package: every extension that belongs to the Store edition is part of the package. The Card Check Assistant is
# built by Build-StorePackage.ps1 itself. The packages (.rfext) of other extensions, which a private repository builds, are handed to
# it with -ExtensionPackage, and go into the same flat folder. A package carries no notice files, and the Store edition cannot get any
# later, so the notices of a further extension are handed over with -ExtensionNotice and go into Licenses\extensions of the package.
#
# A package is looked at the way RFiDGear looks at one when a person installs it (ExtensionPackageManifest.cs and
# ExtensionPackageReader.cs: the names, the files that the archive holds, the hash of each), and in three more things that the
# installer of the program does at install time and the Store path never would: the platform has to be the one of the package (x64),
# the oldest RFiDGear that the package names must not be newer than this one, and the file version of the assembly of the extension
# has to be the version that the manifest says (RFiDGear refuses a package at install if it is not). Nothing in a package is executed.
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# The rules of the reader of packages of RFiDGear itself; a test compares them with the ones in the program.
$StoreExtensionIdPattern = '^RFiDGear\.Extensions\.[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*$'
$StoreExtensionFileNamePattern = '^[A-Za-z0-9][A-Za-z0-9_.\-]{0,127}$'
$StoreExtensionHashPattern = '^[0-9a-fA-F]{64}$'
$StoreExtensionPlatformPattern = '^[A-Za-z0-9]{1,16}$'
$StoreExtensionMaxFiles = 64
$StoreExtensionMaxFileBytes = 64MB
$StoreExtensionMaxTotalBytes = 256MB
$StoreExtensionMaxArchiveBytes = 257MB
$StoreExtensionPrefix = 'RFiDGear.Extensions'
$StoreExtensionManifestName = 'extension.json'

# The notice files of further extensions (-ExtensionNotice): plain text, named after the extension, in the folder Licenses\extensions.
$StoreExtensionNoticeFileNamePattern = '^[A-Za-z0-9][A-Za-z0-9_.\-]{0,127}\.txt$'
$StoreExtensionNoticeMaxBytes = 2MB
$StoreExtensionNoticeFolder = 'Licenses\extensions'

# The assemblies that RFiDGear owns: an extension must not carry a copy of one (two copies of the contract types are two sets of
# types). It is the list of ExtensionPackageManifest.HostOwnedAssemblies and of RejectPrivateCopiesOfHostAssemblies; a test compares it.
$StoreHostOwnedAssemblies = @(
    'RFiDGear',
    'RFiDGear.Contracts',
    'RFiDGear.ExtensionSdk',
    'RFiDGear.Bridge.Contracts',
    'System.ComponentModel.Composition',
    'GemBox.Pdf',
    'Serilog',
    'SkiaSharp',
    'HarfBuzzSharp',
    'Newtonsoft.Json'
)

# The version of the package is the version of the program. The Store keeps the fourth part for itself: it must be 0.
function Get-StoreVersion {
    $csproj = [xml](Get-Content -Raw -LiteralPath (Join-Path $script:RepositoryRoot 'RFiDGear\RFiDGear.csproj'))
    $version = $csproj.SelectSingleNode('//AssemblyVersion').InnerText

    if ($version -notmatch '^\d+\.\d+\.\d+\.0$') {
        throw "The version '$version' of RFiDGear.csproj is not usable for the Store: it must have four parts and end in .0."
    }

    return $version
}

# What the person is told when a package is refused: which package, and why.
function Format-StoreExtensionError {
    param([string]$Package, [string]$Reason)

    return "The extension package '$Package' cannot go into the Store package: $Reason"
}

# The paths of the packages that were asked for: the parameter, or else the environment variable RFIDGEAR_STORE_EXTENSIONS (paths
# separated by semicolons), like the certificate of Build-StorePackage.ps1 that comes from RFIDGEAR_SIGN_PFX.
function Get-StoreExtensionPackageRequest {
    [CmdletBinding()]
    [OutputType([object[]])]
    param([string[]]$Path)

    $given = @($Path | Where-Object { $_ -and $_.Trim() })
    if ($given.Count -gt 0) {
        return $given
    }

    if ($env:RFIDGEAR_STORE_EXTENSIONS) {
        return @($env:RFIDGEAR_STORE_EXTENSIONS -split ';' | Where-Object { $_.Trim() })
    }

    return @()
}

# Turns what was asked for (files, or folders of *.rfext files) into full paths of files, each once. A package inside the folder that
# the build clears (NotUnder) is refused: the build deletes it before it reads it.
function Resolve-StoreExtensionPackagePath {
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)][string[]]$Path,
        [string]$NotUnder
    )

    $files = New-Object System.Collections.Generic.List[string]

    foreach ($entry in $Path) {
        $text = $entry.Trim().Trim('"')
        if (-not $text) {
            continue
        }

        if (-not (Test-Path -LiteralPath $text)) {
            throw "The extension package path '$text' does not exist."
        }

        $item = Get-Item -LiteralPath $text
        if ($item.PSIsContainer) {
            $inside = @(Get-ChildItem -LiteralPath $item.FullName -File | Where-Object { $_.Extension -ieq '.rfext' } | Sort-Object Name)
            if ($inside.Count -eq 0) {
                throw "The folder '$text' holds no extension package (*.rfext)."
            }

            foreach ($file in $inside) {
                $files.Add($file.FullName)
            }
        }
        else {
            if ($item.Extension -ine '.rfext') {
                throw "'$text' is not an extension package (.rfext)."
            }

            $files.Add($item.FullName)
        }
    }

    $seen = @{}
    $unique = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        if (-not $seen.ContainsKey($file.ToLowerInvariant())) {
            $seen[$file.ToLowerInvariant()] = $true
            $unique.Add($file)
        }
    }

    if ($NotUnder) {
        $root = [System.IO.Path]::GetFullPath($NotUnder).TrimEnd('\') + '\'
        foreach ($file in $unique) {
            if ($file.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "The extension package '$file' is inside '$root', the work folder of the build, which is cleared before it is read and again at the end. Keep the package somewhere else."
            }
        }
    }

    return $unique.ToArray()
}

function Get-StoreBytesHash {
    param([byte[]]$Bytes)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [System.BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

# A value of the JSON document, or nothing when the document does not have it (strict mode throws on a property that is not there).
function Get-StoreJsonValue {
    param($Object, [string]$Name)

    if ($null -eq $Object) {
        return
    }

    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) {
        return
    }

    return $property.Value
}

# A version as RFiDGear reads it: four parts, so that 1.1.0 (what a person writes) and 1.1.0.0 (what a file says) are the same.
# $null when the text is no version.
function ConvertTo-StoreExtensionVersion {
    param($Text)

    if ($Text -isnot [string] -or [string]::IsNullOrWhiteSpace($Text)) {
        return $null
    }

    $parsed = $null
    if (-not [System.Version]::TryParse($Text.Trim(), [ref]$parsed)) {
        return $null
    }

    return New-Object System.Version($parsed.Major, $parsed.Minor, [Math]::Max($parsed.Build, 0), [Math]::Max($parsed.Revision, 0))
}

# Reads an entry of the archive up to a limit; $null when it is longer (the size that an archive declares is not believed).
function Read-StoreArchiveEntry {
    param($Entry, [long]$Limit)

    $source = $Entry.Open()
    $target = New-Object System.IO.MemoryStream
    try {
        $buffer = New-Object byte[] 81920
        $total = 0L
        while (($count = $source.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $total += $count
            if ($total -gt $Limit) {
                return $null
            }

            $target.Write($buffer, 0, $count)
        }

        return , $target.ToArray()
    }
    finally {
        $source.Dispose()
        $target.Dispose()
    }
}

# Why a file name of a package is not usable, or $null: only a plain name of a .dll or .pdb file, none of the assemblies that RFiDGear
# owns, and no assembly that is named like an extension other than the one of the package (the program would load it as one).
function Get-StoreExtensionFileNameProblem {
    param([string]$Name, [string]$ExtensionId)

    if ($Name -cnotmatch $StoreExtensionFileNamePattern -or $Name.Contains('..') -or $Name -notmatch '\.(dll|pdb)$' -or $Name -ieq $StoreExtensionManifestName) {
        return "'$Name' is not a plain name of a .dll or .pdb file."
    }

    $assembly = $Name.Substring(0, $Name.LastIndexOf('.'))
    if ($StoreHostOwnedAssemblies -contains $assembly) {
        return "'$Name' is an assembly that RFiDGear owns; an extension must not carry a copy of it."
    }

    if ($assembly.StartsWith($StoreExtensionPrefix, [System.StringComparison]::OrdinalIgnoreCase) -and $assembly -ine $ExtensionId) {
        return "'$Name' is named like another extension, and RFiDGear would load it as one."
    }

    return $null
}

# Reads a package into memory and checks it (see the top of this file). Throws a message that names the package and the reason.
# Returns the package: its id, version, the SHA-256 of the file and each file with its bytes. Nothing is written to disk.
function Read-StoreExtensionPackage {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][version]$HostVersion
    )

    $name = Split-Path -Leaf $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw (Format-StoreExtensionError $name 'the file does not exist.')
    }

    # The size of the file is looked at before it is read (padding makes an archive of any size): the limit of the program's reader.
    if ((Get-Item -LiteralPath $Path).Length -gt $StoreExtensionMaxArchiveBytes) {
        throw (Format-StoreExtensionError $name 'the file is larger than 257 MB.')
    }

    # The file is read once: the hash that is shown and the files that are written are the ones of these bytes.
    $packageBytes = [System.IO.File]::ReadAllBytes($Path)
    $packageHash = Get-StoreBytesHash $packageBytes
    $memory = [System.IO.MemoryStream]::new($packageBytes)
    $archive = $null

    try {
        try {
            $archive = [System.IO.Compression.ZipArchive]::new($memory, [System.IO.Compression.ZipArchiveMode]::Read)
        }
        catch {
            throw (Format-StoreExtensionError $name 'it is not a zip archive.')
        }

        $entries = @($archive.Entries)
        if ($entries.Count -gt ($StoreExtensionMaxFiles + 1)) {
            throw (Format-StoreExtensionError $name "it holds more than $StoreExtensionMaxFiles files.")
        }

        # A package is flat, like the folder it goes into: a name with a folder in it is never looked at further. The sizes that the
        # archive declares are looked at before anything is read (the files are held in memory), the same limits as the program's reader.
        $total = 0L
        foreach ($entry in $entries) {
            if ($entry.FullName.Length -eq 0 -or $entry.FullName.IndexOfAny([char[]]@('/', '\')) -ge 0) {
                throw (Format-StoreExtensionError $name "it has an entry that is not a plain file name ('$($entry.FullName)').")
            }

            if ($entry.Length -gt $StoreExtensionMaxFileBytes) {
                throw (Format-StoreExtensionError $name "the file '$($entry.FullName)' is larger than 64 MB.")
            }

            $total += $entry.Length
            if ($total -gt $StoreExtensionMaxTotalBytes) {
                throw (Format-StoreExtensionError $name 'its files are larger than 256 MB together.')
            }
        }

        $manifestEntries = @($entries | Where-Object { $_.FullName -ieq $StoreExtensionManifestName })
        if ($manifestEntries.Count -ne 1 -or $manifestEntries[0].Length -gt 65536) {
            throw (Format-StoreExtensionError $name 'it has no extension.json at the top (or more than one, or a very long one).')
        }

        $manifestBytes = Read-StoreArchiveEntry $manifestEntries[0] 65536
        if ($null -eq $manifestBytes) {
            throw (Format-StoreExtensionError $name 'extension.json is too long.')
        }

        # A byte order mark in front of the JSON (some tools write one) is not part of the text.
        $text = [System.Text.UTF8Encoding]::new($false, $false).GetString($manifestBytes).TrimStart([char]0xFEFF)
        try {
            $document = ConvertFrom-Json -InputObject $text
        }
        catch {
            throw (Format-StoreExtensionError $name 'extension.json is not valid JSON.')
        }

        if ($document -isnot [System.Management.Automation.PSCustomObject]) {
            throw (Format-StoreExtensionError $name 'extension.json is not a JSON object.')
        }

        $schema = Get-StoreJsonValue $document 'schema'
        if (-not (($schema -is [int] -or $schema -is [long]) -and $schema -eq 1)) {
            throw (Format-StoreExtensionError $name "extension.json has the schema '$schema'; this build reads the schema 1.")
        }

        $id = Get-StoreJsonValue $document 'id'
        if ($id -isnot [string] -or $id -cnotmatch $StoreExtensionIdPattern) {
            throw (Format-StoreExtensionError $name 'the id is not of the form RFiDGear.Extensions.<Name>.')
        }

        $displayName = Get-StoreJsonValue $document 'displayName'
        if ($displayName -isnot [string] -or [string]::IsNullOrWhiteSpace($displayName) -or $displayName.Length -gt 100) {
            throw (Format-StoreExtensionError $name 'the displayName is missing or longer than 100 characters.')
        }

        $notes = Get-StoreJsonValue $document 'notes'
        if ($null -ne $notes -and ($notes -isnot [string] -or $notes.Length -gt 1000)) {
            throw (Format-StoreExtensionError $name 'the notes are not a text of at most 1000 characters.')
        }

        $version = ConvertTo-StoreExtensionVersion (Get-StoreJsonValue $document 'version')
        if ($null -eq $version) {
            throw (Format-StoreExtensionError $name 'the version is not a version number.')
        }

        # No platform, or AnyCPU, means that nothing in the package is native. The Store package is x64.
        $platform = Get-StoreJsonValue $document 'platform'
        if ($null -ne $platform -and $platform -isnot [string]) {
            throw (Format-StoreExtensionError $name 'the platform is not a text.')
        }

        $platform = if ($null -eq $platform) { '' } else { $platform.Trim() }
        if ($platform -and $platform -cnotmatch $StoreExtensionPlatformPattern) {
            throw (Format-StoreExtensionError $name "the platform '$platform' is not a platform name.")
        }

        if ($platform -and $platform -ine 'x64' -and $platform -ine 'AnyCPU') {
            throw (Format-StoreExtensionError $name "it is made for the platform '$platform', and the Store package is x64.")
        }

        $minHost = Get-StoreJsonValue $document 'minHostVersion'
        if ($null -ne $minHost -and -not ($minHost -is [string] -and [string]::IsNullOrWhiteSpace($minHost))) {
            $minHostVersion = ConvertTo-StoreExtensionVersion $minHost
            if ($null -eq $minHostVersion) {
                throw (Format-StoreExtensionError $name 'the minHostVersion is not a version number.')
            }

            if ($minHostVersion -gt $HostVersion) {
                throw (Format-StoreExtensionError $name "it needs RFiDGear $minHostVersion or later, and this Store package is $HostVersion.")
            }
        }

        $listed = @(Get-StoreJsonValue $document 'files')
        if ($listed.Count -lt 1 -or $listed.Count -gt $StoreExtensionMaxFiles) {
            throw (Format-StoreExtensionError $name "it lists no file, or more than $StoreExtensionMaxFiles.")
        }

        $files = New-Object System.Collections.Generic.List[object]
        foreach ($item in $listed) {
            $fileName = Get-StoreJsonValue $item 'name'
            $fileHash = Get-StoreJsonValue $item 'sha256'
            if ($fileName -isnot [string] -or $fileHash -isnot [string] -or $fileHash -notmatch $StoreExtensionHashPattern) {
                throw (Format-StoreExtensionError $name 'a file of the list has no name, or no SHA-256 of 64 hexadecimal digits.')
            }

            $problem = Get-StoreExtensionFileNameProblem $fileName $id
            if ($problem) {
                throw (Format-StoreExtensionError $name $problem)
            }

            $files.Add([pscustomobject]@{ Name = $fileName; Sha256 = $fileHash.ToLowerInvariant(); Bytes = $null })
        }

        $names = @($files | ForEach-Object { $_.Name.ToLowerInvariant() })
        if (@($names | Select-Object -Unique).Count -ne $names.Count) {
            throw (Format-StoreExtensionError $name 'it lists a file twice (the names are not case sensitive).')
        }

        $mainName = $id + '.dll'
        if ($names -notcontains $mainName.ToLowerInvariant()) {
            throw (Format-StoreExtensionError $name "it does not list the assembly of the extension, $mainName.")
        }

        # The archive holds exactly the files that the manifest lists, each once.
        $archiveFiles = @($entries | Where-Object { $_ -ne $manifestEntries[0] })
        $archiveNames = @($archiveFiles | ForEach-Object { $_.FullName.ToLowerInvariant() })
        if (@($archiveNames | Select-Object -Unique).Count -ne $archiveNames.Count -or
            @($archiveNames | Where-Object { $names -notcontains $_ }).Count -gt 0 -or
            @($names | Where-Object { $archiveNames -notcontains $_ }).Count -gt 0) {
            throw (Format-StoreExtensionError $name 'the files in the archive are not the files that extension.json lists.')
        }

        foreach ($file in $files) {
            $entry = $archiveFiles | Where-Object { $_.FullName -ieq $file.Name } | Select-Object -First 1
            $bytes = Read-StoreArchiveEntry $entry $StoreExtensionMaxFileBytes
            if ($null -eq $bytes) {
                throw (Format-StoreExtensionError $name "the file '$($file.Name)' is larger than 64 MB.")
            }

            if ((Get-StoreBytesHash $bytes) -ne $file.Sha256) {
                throw (Format-StoreExtensionError $name "the file '$($file.Name)' is not the one that extension.json lists (the SHA-256 differs).")
            }

            $file.Bytes = $bytes
        }

        # RFiDGear refuses a package at install if the file version of the assembly is not the version of the manifest. The Store
        # path does not go through the installer, so the same is looked at here.
        $main = $files | Where-Object { $_.Name -ieq $mainName } | Select-Object -First 1
        $temporary = Join-Path ([System.IO.Path]::GetTempPath()) ([System.Guid]::NewGuid().ToString('N') + '.dll')
        try {
            [System.IO.File]::WriteAllBytes($temporary, $main.Bytes)
            $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($temporary)
            $fileVersion = New-Object System.Version($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
        }
        finally {
            Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
        }

        # A file without a version resource reads as 0.0.0.0, which the program treats as no version (its installer refuses it).
        if ($fileVersion -eq (New-Object System.Version(0, 0, 0, 0))) {
            throw (Format-StoreExtensionError $name "$mainName has no file version.")
        }

        if ($fileVersion -ne $version) {
            throw (Format-StoreExtensionError $name "the file version of $mainName is $fileVersion, and extension.json says $version.")
        }

        return [pscustomobject]@{
            Path        = $Path
            Name        = $name
            Sha256      = $packageHash
            Id          = $id
            DisplayName = $displayName.Trim()
            Version     = $version
            Platform    = $platform
            Files       = $files.ToArray()
        }
    }
    finally {
        if ($archive) {
            $archive.Dispose()
        }

        $memory.Dispose()
    }
}

# What goes into the folder Extensions of the package: the files of all packages, each once. An extension twice is refused, and so is
# a file name twice with different content: RFiDGear loads one assembly of a name, so both extensions could not have what they were
# built with (the library of the Card Check Assistant has the assembly version 1.0.0.0 in every build). The same file twice, with the
# same content (a library that two extensions share), is written once.
function Get-StoreExtensionPlan {
    [CmdletBinding()]
    param([Parameter(Mandatory)][object[]]$Package)

    $ids = @{}
    $owners = @{}
    $planned = New-Object System.Collections.Generic.List[object]

    foreach ($item in $Package) {
        $idKey = $item.Id.ToLowerInvariant()
        if ($ids.ContainsKey($idKey)) {
            throw "Two packages carry the extension $($item.Id): '$($ids[$idKey])' and '$($item.Name)'. Pass each extension once."
        }

        $ids[$idKey] = $item.Name

        foreach ($file in $item.Files) {
            $fileKey = $file.Name.ToLowerInvariant()
            if ($owners.ContainsKey($fileKey)) {
                $first = $owners[$fileKey]
                if ($first.Sha256 -ne $file.Sha256) {
                    throw "The file '$($file.Name)' is in '$($first.Package)' and in '$($item.Name)' with different content. RFiDGear loads one assembly of a name, so both cannot go into the Extensions folder: build both extensions against the same version of it."
                }

                continue
            }

            $owners[$fileKey] = [pscustomobject]@{ Package = $item.Name; Sha256 = $file.Sha256 }
            $planned.Add([pscustomobject]@{ Name = $file.Name; Sha256 = $file.Sha256; Bytes = $file.Bytes; Package = $item.Name })
        }
    }

    return [pscustomobject]@{ Extensions = @($Package); Files = $planned.ToArray() }
}

# Writes the files of the plan into the folder. The names were checked as plain file names, never taken from the archive unchecked.
function Write-StoreExtensionPlan {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Plan,
        [Parameter(Mandatory)][string]$Destination
    )

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null

    foreach ($file in $Plan.Files) {
        [System.IO.File]::WriteAllBytes((Join-Path $Destination $file.Name), $file.Bytes)
    }
}

# The libraries of the plan as the paths that the finished package folder has to hold (the symbols are not required).
function Get-StoreExtensionRequiredFile {
    [CmdletBinding()]
    [OutputType([object[]])]
    param([Parameter(Mandatory)]$Plan)

    return @($Plan.Files | Where-Object { $_.Name -like '*.dll' } | ForEach-Object { 'Extensions\' + $_.Name })
}

# ---- the notices of the further extensions
#
# The notices of the libraries that a package (.rfext) brings cannot travel in the package: its manifest lists libraries and symbols and
# nothing else. The notices of the Card Check Assistant are in THIRD-PARTY-NOTICES.txt, which ships with the program. The notices of an
# extension that a private repository builds are handed to the Store build with -ExtensionNotice (a file for each extension, named after
# it: <id>.txt, or <id>-<anything>.txt) and go into Licenses\extensions of the package, which THIRD-PARTY-NOTICES.txt says. An extension
# without a notice file is refused, and so is a notice file that belongs to no extension that was passed.

# What the person is told when a notice file is refused: which file, and why.
function Format-StoreExtensionNoticeError {
    param([string]$File, [string]$Reason)

    return "The notice file '$File' cannot go into the Store package: $Reason"
}

# The paths of the notice files that were asked for: the parameter, or else the environment variable RFIDGEAR_STORE_EXTENSION_NOTICES
# (paths separated by semicolons), like the packages of RFIDGEAR_STORE_EXTENSIONS.
function Get-StoreExtensionNoticeRequest {
    [CmdletBinding()]
    [OutputType([object[]])]
    param([string[]]$Path)

    $given = @($Path | Where-Object { $_ -and $_.Trim() })
    if ($given.Count -gt 0) {
        return $given
    }

    if ($env:RFIDGEAR_STORE_EXTENSION_NOTICES) {
        return @($env:RFIDGEAR_STORE_EXTENSION_NOTICES -split ';' | Where-Object { $_.Trim() })
    }

    return @()
}

# Turns what was asked for (files, or folders of *.txt files) into full paths of files, each once. A file inside the folder that the
# build clears (NotUnder) is refused: the build deletes it before it reads it.
function Resolve-StoreExtensionNoticePath {
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [string[]]$Path = @(),
        [string]$NotUnder
    )

    $files = New-Object System.Collections.Generic.List[string]

    foreach ($entry in $Path) {
        $text = $entry.Trim().Trim('"')
        if (-not $text) {
            continue
        }

        if (-not (Test-Path -LiteralPath $text)) {
            throw "The notice path '$text' does not exist."
        }

        $item = Get-Item -LiteralPath $text
        if ($item.PSIsContainer) {
            $inside = @(Get-ChildItem -LiteralPath $item.FullName -File | Where-Object { $_.Extension -ieq '.txt' } | Sort-Object Name)
            if ($inside.Count -eq 0) {
                throw "The folder '$text' holds no notice file (*.txt)."
            }

            foreach ($file in $inside) {
                $files.Add($file.FullName)
            }
        }
        else {
            if ($item.Extension -ine '.txt') {
                throw "'$text' is not a notice file (.txt)."
            }

            $files.Add($item.FullName)
        }
    }

    $seen = @{}
    $unique = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        if (-not $seen.ContainsKey($file.ToLowerInvariant())) {
            $seen[$file.ToLowerInvariant()] = $true
            $unique.Add($file)
        }
    }

    if ($NotUnder) {
        $root = [System.IO.Path]::GetFullPath($NotUnder).TrimEnd('\') + '\'
        foreach ($file in $unique) {
            if ($file.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "The notice file '$file' is inside '$root', the work folder of the build, which is cleared before it is read and again at the end. Keep the file somewhere else."
            }
        }
    }

    return $unique.ToArray()
}

# Reads one notice file into memory and checks that it is a text file that can be shipped: a plain name, not empty, not larger than the
# limit, valid UTF-8 without a zero byte, and with something in it besides white space. The bytes that are written are these bytes.
function Read-StoreExtensionNotice {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)

    $item = Get-Item -LiteralPath $Path
    $name = $item.Name

    if ($name -notmatch $StoreExtensionNoticeFileNamePattern) {
        throw (Format-StoreExtensionNoticeError $name 'the name is not a plain file name of letters, digits, dots, hyphens and underscores that ends in .txt.')
    }

    if ($item.Length -eq 0) {
        throw (Format-StoreExtensionNoticeError $name 'the file is empty.')
    }

    if ($item.Length -gt $StoreExtensionNoticeMaxBytes) {
        throw (Format-StoreExtensionNoticeError $name "the file is larger than $($StoreExtensionNoticeMaxBytes / 1MB) MB.")
    }

    $bytes = [System.IO.File]::ReadAllBytes($item.FullName)
    if ([Array]::IndexOf($bytes, [byte]0) -ge 0) {
        throw (Format-StoreExtensionNoticeError $name 'the file has a zero byte: it is not a text file.')
    }

    try {
        $content = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($bytes)
    }
    catch {
        throw (Format-StoreExtensionNoticeError $name 'the file is not valid UTF-8 text.')
    }

    if (-not $content.Trim().Trim([char]0xFEFF).Trim()) {
        throw (Format-StoreExtensionNoticeError $name 'the file has no text in it.')
    }

    return [pscustomobject]@{
        Path   = $item.FullName
        Name   = $name
        Bytes  = $bytes
        Sha256 = Get-StoreBytesHash $bytes
    }
}

# Which extension a notice file belongs to, and what goes into the package: the files, each once. A file belongs to the extension whose
# id is its name (without .txt) or the start of it, followed by a hyphen. A file that belongs to none of the extensions that were passed
# is refused (the notices of the Card Check Assistant are in THIRD-PARTY-NOTICES.txt), and so is an extension without a file. The same
# name twice with different content is refused; with the same content it is written once.
function Get-StoreExtensionNoticePlan {
    [CmdletBinding()]
    param(
        [object[]]$Notice = @(),
        [object[]]$Extension = @()
    )

    $byName = @{}
    $covered = @{}
    $planned = New-Object System.Collections.Generic.List[object]
    $ids = (@($Extension | ForEach-Object { $_.Id }) -join ', ')

    foreach ($file in $Notice) {
        $key = $file.Name.ToLowerInvariant()
        if ($byName.ContainsKey($key)) {
            if ($byName[$key].Sha256 -ne $file.Sha256) {
                throw (Format-StoreExtensionNoticeError $file.Name "two files of this name have different content: '$($byName[$key].Path)' and '$($file.Path)'.")
            }

            continue
        }

        $base = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        $owner = $null
        foreach ($candidate in $Extension) {
            if ($base -ieq $candidate.Id -or $base.StartsWith($candidate.Id + '-', [System.StringComparison]::OrdinalIgnoreCase)) {
                $owner = $candidate
                break
            }
        }

        if (-not $owner) {
            $known = if ($ids) { "the extensions that were passed are: $ids" } else { 'no extension was passed with -ExtensionPackage' }
            throw (Format-StoreExtensionNoticeError $file.Name "it belongs to none of the extensions that were passed (its name has to be the id of an extension, or the id, a hyphen and anything, then .txt; $known). The notices of the Card Check Assistant are in THIRD-PARTY-NOTICES.txt.")
        }

        $byName[$key] = $file
        $covered[$owner.Id.ToLowerInvariant()] = $true
        $planned.Add([pscustomobject]@{ Name = $file.Name; Sha256 = $file.Sha256; Bytes = $file.Bytes; Extension = $owner.Id })
    }

    foreach ($candidate in $Extension) {
        if (-not $covered.ContainsKey($candidate.Id.ToLowerInvariant())) {
            throw "The extension $($candidate.Id) ('$($candidate.Name)') has no notice file. A package (.rfext) cannot carry the notices of its libraries, and the Store package has to: pass them with -ExtensionNotice, in a file named $($candidate.Id)-NOTICES.txt (or $($candidate.Id).txt)."
        }
    }

    return [pscustomobject]@{ Files = $planned.ToArray() }
}

# Writes the files of the plan into the folder. The names were checked as plain file names.
function Write-StoreExtensionNoticePlan {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Plan,
        [Parameter(Mandatory)][string]$Destination
    )

    if (@($Plan.Files).Count -eq 0) {
        return
    }

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null

    foreach ($file in $Plan.Files) {
        [System.IO.File]::WriteAllBytes((Join-Path $Destination $file.Name), $file.Bytes)
    }
}

# The notice files of the plan as the paths that the finished package folder has to hold.
function Get-StoreExtensionNoticeRequiredFile {
    [CmdletBinding()]
    [OutputType([object[]])]
    param([Parameter(Mandatory)]$Plan)

    return @($Plan.Files | ForEach-Object { $StoreExtensionNoticeFolder + '\' + $_.Name })
}