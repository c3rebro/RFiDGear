---
title: LibLogicalAccess natives with two fixes
---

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
  `E1 10 3E 00` into `E1 10 3F 00` for good. `eraseNDEF()` zeroes that page,
  which clears nothing there, so the message stays
  ([issue 233](https://github.com/liblogicalaccess/liblogicalaccess/issues/233),
  [pull request 235](https://github.com/liblogicalaccess/liblogicalaccess/pull/235)).

The package in `packages` is the package 3.7.0.2 with these changes and no
others:

- `runtimes\win10-x64\native\mifareultralightcards.dll` is built from the source
  below.
- The version is `3.7.0.3-rfidgear.2`. It has to be above 3.7.0.2, which the
  wrapper asks for; NuGet reports a lower version as a downgrade.
- The signature of the package (`.signature.p7s`) is dropped, because it would
  not fit any more.
- The Linux files (`runtimes\linux-*`) and the 32-bit files
  (`runtimes\win10-x86`) are dropped: RFiDGear runs on 64-bit Windows only. The
  32-bit files could not be used anyway, see below.
- Every other file is the file of the original package, byte for byte.
  `Make-Package.ps1` checks that.

`nuget.config` in the root of the repository takes this one package from the
folder `packages` and everything else from nuget.org.

RFiDGear itself does not call the two functions. The package is there so that
the program does not ship a library with a known endless loop and a known
irreversible write, and for the extensions and tools that use the NFC service.

**Source:**

The changed source is
<https://github.com/c3rebro/liblogicalaccess>, branch
`rfidgear/3.7.0-ndef-fixes`, commit `0808a70a2b85f3cd85058ffebe2416f114a4a468`.
It is the tag 3.7.0 of
<https://github.com/liblogicalaccess/liblogicalaccess> and three commits (the
two fixes of the pull requests above, with the tests; the second one is two
commits: it also makes `eraseNDEF()` erase the message and leave the Lock Control
and Memory Control TLVs alone). The library is LGPL 3.0;
`RFiDGear\Licenses\THIRD-PARTY-NOTICES.txt` says what is changed and
where the source is.

**How the dll was built:**

On Windows with Visual Studio 2022 (MSVC 19.44), Conan 2 and the profile
`profiles\x64_msvc_release` of the tag, with the recipe `conanfile.py` of the
tag (Boost 1.88.0, OpenSSL 3.6.0, zlib 1.3.1, nlohmann/json 3.12.0, as the
original package; PKCS#11 and RFIDEAS support off, Boost built without the
libraries that LibLogicalAccess does not use):

```text
conan install . -of <folder> -pr:h=profiles/x64_msvc_release `
  -pr:b=profiles/x64_msvc_release --build=missing `
  -o "&:LLA_BUILD_PKCS=False" -o "&:LLA_BUILD_RFIDEAS=False" `
  -o "boost/*:without_<library>=True" ...
cmake --preset conan-default
cmake --build <folder>\build --config Release --target mifareultralightcards
```

The original file was built with MSVC 14.51. A dll built with the older toolset
does not need a newer Visual C++ runtime than it does. It imports only symbols
that the shipped `logicalaccess.dll` and `llacommon.dll` export, and has the
same exports and runtime dependencies as the shipped `mifareultralightcards.dll`.

The two unit tests of the pull requests (`test_nfctag2cardservice` and
`test_nfctag2capabilitycontainer`) pass on the 3.7.0 base with the fixes, and
the first one hangs without them.

The dll was run through the wrapper with the shipped libraries on a real NTAG215
on an OMNIKEY 5422CL (Microsoft CCID driver): with the original dll
`readNDEF()` never returns (it uses a whole CPU core), with this one it returns.
The endless loop was seen on an SCM SCL3711 as well.

The repaired `eraseNDEF()` was run on the same tag and reader, with every write
guarded (page 3 and the pages from 130 up were refused before they were sent,
and every page was put back afterwards). With a Lock Control and a Memory
Control TLV in front of the message, the erase wrote only the two pages that
hold the message TLV and left the control TLVs and the capability container
alone; a second erase wrote nothing. The first version of the repair, which
wrote to page 4 in every case, had been run on an SCL3711 only.

On the OMNIKEY the chip type had to be set to `MifareUltralight` before
connecting. LibLogicalAccess takes the type from the card name byte of the ATR
(`ATRParser::atr_x_to_type`: 03 is an Ultralight, 3A an Ultralight C, ...). The
OMNIKEY puts 3D into the ATR of an NTAG215, which is not in that table, so
LibLogicalAccess gives an unknown chip without an NFC service, with the HID and
with the Microsoft driver alike. The SCL3711 puts 03 into the ATR of the same
tag and needs no forcing. So the type depends on the reader (what it writes
into the ATR), not on the driver or on this change.

**Why there is no 32-bit half:**

The file `runtimes\win10-x86\native\LibLogicalAccessNet.native.dll` (the native
side of the .NET wrapper) is a **64-bit** file in the original package 3.7.0.2,
and also in 3.6.0, 3.7.0.1 and 3.8.0 on nuget.org. A 32-bit process that uses the
wrapper stops with a `BadImageFormatException`, so LibLogicalAccess has never
worked in a 32-bit RFiDGear, and RFiDGear 2.2 dropped 32-bit support. It is
reported as issue 4 of `liblogicalaccess/liblogicalaccess-swig`, where that dll
is built.

**Making the package again:**

```text
pwsh ThirdParty\LibLogicalAccess\Make-Package.ps1 `
  -X64Dll <x64 mifareultralightcards.dll>
```

It reads the original package from the NuGet cache (restore the program with
3.7.0.2 once, or pass `-OriginalPackage`), writes the package and
`SHA256SUMS.txt` into `packages`, and stops when any other file differs.

**A package with other content needs another version.** NuGet keeps every
version it has restored in `%USERPROFILE%\.nuget\packages`, and it will use that
copy whatever the file in `packages` says.

**Where the fixes stand in the project:**

Both pull requests are merged into the `develop` branch of
<https://github.com/liblogicalaccess/liblogicalaccess> (234 and 235 on
2026-12-22). A third one, for NDEF messages of 255 bytes and more (237,
2026-12-23), is merged as well and is not part of this build. No release has
them yet; the latest, 3.8.1, is from 2026-10-06. RFiDGear replaces this package
when a release that has them is out (3.9.0 is expected).

**When the project has released the fixes:**

Delete this folder and `nuget.config`, put the version of
`LibLogicalAccessNetCE.Native` in `RFiDGear\RFiDGear.csproj` back to the
released one, and change `THIRD-PARTY-NOTICES.txt`.
