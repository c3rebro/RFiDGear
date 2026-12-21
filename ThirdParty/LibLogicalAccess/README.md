# LibLogicalAccess natives with two fixes

RFiDGear reads and writes cards on PC/SC readers through LibLogicalAccess 3.7.0
(the NuGet packages `LibLogicalAccessNetCE` 3.7.0 and
`LibLogicalAccessNetCE.Native` 3.7.0.2). The NFC Type 2 service of that library
has two defects, both in one file of the native package,
`mifareultralightcards.dll`:

- `NFCTag2CardService::readNDEF()` never returns on a tag with a data area. It
  keeps one CPU core at 100%
  ([issue 232](https://github.com/liblogicalaccess/liblogicalaccess/issues/232),
  [pull request 234](https://github.com/liblogicalaccess/liblogicalaccess/pull/234)).
- `NFCTag2CardService::writeNDEF()` writes a computed capability container into
  page 3 of the tag, which is one-time programmable. On an NTAG215 this turns
  `E1 10 3E 00` into `E1 10 3F 00` for good
  ([issue 233](https://github.com/liblogicalaccess/liblogicalaccess/issues/233),
  [pull request 235](https://github.com/liblogicalaccess/liblogicalaccess/pull/235)).

The package in `packages` is the package 3.7.0.2 with these changes and no
others:

- `runtimes\win10-x64\native\mifareultralightcards.dll` and
  `runtimes\win10-x86\native\mifareultralightcards.dll` are built from the
  source below.
- The version is `3.7.0.3-rfidgear.1`. It has to be above 3.7.0.2, which the
  wrapper asks for; NuGet reports a lower version as a downgrade.
- The signature of the package (`.signature.p7s`) is dropped, because it would
  not fit any more, and so are the Linux files (`runtimes\linux-*`).
- Every other file is the file of the original package, byte for byte.
  `Make-Package.ps1` checks that.

`nuget.config` in the root of the repository takes this one package from the
folder `packages` and everything else from nuget.org.

RFiDGear itself does not call the two functions. The package is there so that
the program does not ship a library with a known endless loop and a known
irreversible write, and for the extensions and tools that use the NFC service.

## Source

The changed source is
<https://github.com/c3rebro/liblogicalaccess>, branch
`rfidgear/3.7.0-ndef-fixes`, commit `01af7576ddbae268540181ed1e9e5adb4f0f2b6d`.
It is the tag 3.7.0 of
<https://github.com/liblogicalaccess/liblogicalaccess> and two commits (the
same two fixes as the pull requests above, with the tests). The library is
LGPL 3.0; `RFiDGear\Licenses\THIRD-PARTY-NOTICES.txt` says what is changed and
where the source is.

## How the two dlls were built

On Windows with Visual Studio 2022 (MSVC 19.44), Conan 2 and the profiles of the
tag: `profiles\x64_msvc_release` and `profiles\x86_msvc_release`, with the
recipe `conanfile.py` of the tag (Boost 1.88.0, OpenSSL 3.6.0, zlib 1.3.1,
nlohmann/json 3.12.0, as the original package; PKCS#11 and RFIDEAS support off,
Boost built without the libraries that LibLogicalAccess does not use):

```text
conan install . -of <folder> -pr:h=profiles/<arch>_msvc_release `
  -pr:b=profiles/x64_msvc_release --build=missing `
  -o "&:LLA_BUILD_PKCS=False" -o "&:LLA_BUILD_RFIDEAS=False" `
  -o "boost/*:without_<library>=True" ...
cmake --preset conan-default
cmake --build <folder>\build --config Release --target mifareultralightcards
```

The original files were built with MSVC 14.51. A dll built with the older
toolset does not need a newer Visual C++ runtime than they do.

The two unit tests of the pull requests (`test_nfctag2cardservice` and
`test_nfctag2capabilitycontainer`) pass on the 3.7.0 base with the fixes, and
the first one hangs without them. On a real NTAG215 (SCM SCL3711 reader),
`readNDEF()` returns and `writeNDEF()` keeps page 3.

## The 32-bit half cannot be loaded, with or without this change

The file `runtimes\win10-x86\native\LibLogicalAccessNet.native.dll` (the native
side of the .NET wrapper) is a **64-bit** file in the original package 3.7.0.2,
and also in 3.7.0.1 and 3.8.0 on nuget.org. A 32-bit process that uses the
wrapper stops with a `BadImageFormatException`, so LibLogicalAccess has never
worked in a 32-bit RFiDGear. This package copies that file unchanged.

The 32-bit `mifareultralightcards.dll` was built and checked like the 64-bit
one (same imports, exports and runtime dependencies as the shipped file, and
both unit tests pass as a 32-bit program), but it was never run through the
wrapper, because nothing can be run through it in 32 bits.

The 64-bit half was run through the wrapper with the shipped libraries on a real
NTAG215 on an OMNIKEY 5422CL (Microsoft CCID driver): with the original dll
`readNDEF()` never returns (it uses a whole CPU core), with this one it returns.
The endless loop was seen on an SCM SCL3711 as well.

On the OMNIKEY the chip type had to be set to `MifareUltralight` before
connecting. LibLogicalAccess takes the type from the card name byte of the ATR
(`ATRParser::atr_x_to_type`: 03 is an Ultralight, 3A an Ultralight C, ...). The
OMNIKEY puts 3D into the ATR of an NTAG215, which is not in that table, so
LibLogicalAccess gives an unknown chip without an NFC service, with the HID and
with the Microsoft driver alike. The SCL3711 puts 03 into the ATR of the same
tag and needs no forcing. So the type depends on the reader (what it writes
into the ATR), not on the driver or on this change.

## Making the package again

```text
pwsh ThirdParty\LibLogicalAccess\Make-Package.ps1 `
  -X64Dll <x64 mifareultralightcards.dll> `
  -X86Dll <x86 mifareultralightcards.dll>
```

It reads the original package from the NuGet cache (restore the program with
3.7.0.2 once, or pass `-OriginalPackage`), writes the package and
`SHA256SUMS.txt` into `packages`, and stops when any other file differs.

**A package with other content needs another version.** NuGet keeps every
version it has restored in `%USERPROFILE%\.nuget\packages`, and it will use that
copy whatever the file in `packages` says.

## When the project has released the fixes

Delete this folder and `nuget.config`, put the version of
`LibLogicalAccessNetCE.Native` in `RFiDGear\RFiDGear.csproj` back to the
released one, and change `THIRD-PARTY-NOTICES.txt`.
