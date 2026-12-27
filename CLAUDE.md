# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with
code in this repository.

## What This Project Is

RFIDGear is a .NET 10 WPF desktop application for MIFARE chip encoding and batch
processing, targeting 64-bit Windows (x64). It supports Elatec TWN4 readers and
PC/SC compatible readers (via LibLogicalAccess).

## Build & Test Commands

```powershell
# Build (Debug or Release)
dotnet build RFiDGear.sln -c Debug
dotnet build RFiDGear.sln -c Release

# Run all tests
dotnet test RFiDGear.Tests/RFiDGear.Tests.csproj

# Run a single test
dotnet test RFiDGear.Tests/RFiDGear.Tests.csproj --filter "FullyQualifiedName~MyTestClass.MyTestMethod"
```

After a build, the extensions can be copied to
`%ProgramData%\RFiDGear\Extensions`:

```powershell
dotnet build RFiDGear.Extensions/CardCheckAssistant `
  -p:DeployExtensionsToRFiDGear=true
```

The environment variable `RFIDGEAR_DEPLOY_EXTENSIONS=true` or a git-ignored
`RFiDGear.Extensions/deploy.local.props` turn it on for every build. It is off
by default on purpose: tests, clean checkouts and mutation runs also build the
extensions and must not write into a real RFiDGear. See
`RFiDGear.Extensions/DeployToRFiDGear.targets`.

Every build of an extension also writes its installable package (`.rfext`) to
`bin\package` of the project and ends with a message that names the file. That
is on by default, unlike the deploy step, because the file stays inside the
project's `bin` folder; `-p:PackExtension=false` turns it off. The name has
the version and the platform, and a configuration other than Release adds its
name (`...-1.1.0-x64-Debug.rfext`), so that a Debug build never replaces the
package that is shipped. See `RFiDGear.Extensions/PackExtension.targets`.

Everything targets .NET 10: the host (`RFiDGear`), the test projects, the
sample plugin, the extension contract (`RFiDGear.Contracts`,
`RFiDGear.ExtensionSdk`) and `CardCheckAssistant` as `net10.0-windows` (written
`net10.0-windows7.0` in some projects, which is the same), and the sample CLI
and the `CardCheck` library as plain `net10.0`. The contract assemblies keep
their assembly version `1.0.0.0`, so an extension that was built earlier against
`net8.0` keeps binding to them: `RFiDGear.Tests/Fixtures/LegacyExtensions`
holds prebuilt `net8.0` extensions, and the tests load them in the host. The one
exception is `RFiDGear.Store` (the Store edition, below), on
`net10.0-windows10.0.19041.0`; the host does not reference it.
`global.json` pins the SDK to
10.0.x, because a newer preview SDK on the machine would otherwise be picked
up. Visual Studio 2022 cannot target `net10.0`; use Visual Studio 2026 or the
`dotnet` CLI. Tests require the
`EnableWindowsTargeting` MSBuild property (already set in the test project) for
non-Windows dev environments. Tests use `StaTestRunner.cs` to run on an STA
thread — required for any WPF-touching test. The test projects run on xunit.v3
(the package `xunit.v3.mtp-off`: the .NET 10 SDK refuses to run a project that
is built on Microsoft.Testing.Platform through the VSTest path of `dotnet test`,
and the commands, filters and loggers here use that path), so they are
executables; `dotnet test` and `--filter` work as above (see
`DEVELOPER_NOTES.md`).

Since 2.2.0 RFiDGear is 64-bit only: Windows 11 has no 32-bit edition, and
LibLogicalAccess never worked in a 32-bit process (the native dll of its wrapper
in `runtimes/win10-x86` is a 64-bit file). There is no x86 platform in the
solution; the bundle is still a 32-bit exe (the Burn engine) that chains x64
packages only and stops on a 32-bit Windows (`bal:Condition VersionNT64`).

Setup/installer projects (`RFiDGearBundleSetup`, `RFiDGearSetup_x64`) use
WiX 3.14 and are built separately; they are not part of `dotnet build`. Build
the host in Release for x64 first, then the MSI project, then the bundle, with
the MSBuild of Visual Studio 2026:

```powershell
$msbuild = "C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild RFiDGearBundleSetup\RFiDGearBundleSetup.wixproj `
  -p:Configuration=Release -p:Platform=x86
```

The bundle carries the .NET 10 Desktop Runtime (x64). The installers are
not in the repository: `RFiDGearBundleSetup/Get-DotNetRuntime.ps1` downloads the
versions pinned in `dotnet-runtime.json` (SHA-512 and Microsoft signature are
checked) into the git-ignored `runtime/` folder, and the bundle project runs it
before every build. A new runtime version means new file names in
`dotnet-runtime.json` and in `Bundle.wxs`. Signing needs `RFIDGEAR_SIGN_PFX` and
`RFIDGEAR_SIGN_PASSWORD`; no certificate is kept in the repository.

A release (the two MSIs, the bundle, `update.zip` and `update.xml`) is made with
`RFiDGearBundleSetup/Build-Release.ps1`, `Sign-Release.ps1` and `Pack-Release.ps1`
in that order, from a clean checkout of the merged commit; the version is
written by hand in `RFiDGear.csproj`, `Bundle.wxs` and `update.xml`, and
`ReleaseManifestTests` stops a release in which they differ. It is `x.y.z.0`
(the Store keeps the fourth part), a release advances x.y.z, and that is its
tag (`v2.1.2`): the release scripts stop when it is not, does not advance,
or is published already (the tag exists; a trial only warns).
`RFiDGearBundleSetup/Make-Release.bat` runs the three and asks for the
certificate and its password. See `DEVELOPER_NOTES.md` (Making a release).

The installers of the free edition carry no extension (no Card Check Assistant,
no sample plugin) from the first release after v2.1.1 (v2.1.0 and v2.1.1 have
the assistant as an optional feature). `Build-Release.ps1` builds the Card Check
Assistant only to make its package (`.rfext`) for x64,
`Pack-Release.ps1` checks it and puts it into `upload`, and it is
attached to the GitHub release
beside the three files of the updater. A person installs it
with File > "Install extension update..." (a zip cannot be signed:
`SHA256SUMS.txt` is what to compare it with). The Store edition bundles its
extensions itself. The license pages of both installers show
`RFiDGear/Resources/license.rtf`, the MIT text of `LICENSE`; a test pins it.

## Architecture

### MVVM + MEF

The app uses MVVM via **CommunityToolkit.Mvvm** (ObservableObject, RelayCommand)
combined with **MEF** (Managed Extensibility Framework) for ViewModel discovery.

- ViewModels are exported with the `[ExportViewModel]` attribute.
- `ViewModelLocator` (extends `DynamicObject`) resolves them at runtime —
  `locator.SomeViewModel` dynamically looks up the MEF export.
- `App.xaml` registers DataTemplate bindings that map each ViewModel type to its
  View, with `x:Shared="False"` so each binding creates a new VM instance.
- There is **no DI container**: services are wired up manually via constructor
  injection and factory patterns in `AppStartupInitializer`.

### Startup Flow

`AppStartupInitializer` is the composition root. It:

1. Enforces a single-instance mutex.
2. Initializes Serilog logging.
3. Loads `runtime-defaults.json` (created on first run at `%LocalAppData%\RFiDGear\`).
4. Wires all services and passes them to `MainWindowViewModel`.

`MainWindowViewModel` handles reader monitoring, project loading, and task orchestration.

### Reader Abstraction

`ReaderDevice` (abstract) defines the reader contract. Two implementations:

- `ElatecNetProvider` — Elatec TWN4 readers
- `LibLogicalAccessProvider` — PC/SC compatible readers

The active provider is selected at startup from settings and injected into the
task system.

A COM port can be open in one provider object only: the SDK device of every
`ElatecNetProvider` is its own. `Dispose()` of the Elatec provider does nothing
on purpose (the application disposes its one shared provider after many
operations and expects the reader to stay open), so a provider that is dropped
lets go of the port with `ReaderDevice.ReleaseReader()`: the settings window
does it for the provider it made itself (when it closes and when it replaces
that provider), and `ReaderDevice.Replace` does it for the provider of the
application when the provider setting changes. Without it the new provider is
refused the port (`ReaderException: NotOpen`, "port busy" in the status bar)
until the process ends (found on 2026-12-23 after a change from PC/SC to the
TWN4 in the settings window).
With the PC/SC provider the MIFARE SAM AV3 sits in a reader of its own (the
contact slot of a pair such as the OMNIKEY 5422, the card in the other slot).
Its name is the setting `SamReaderName` (Reader setup, PC/SC only; empty for
none; no automatic search). With it set, the PC/SC provider never takes that
reader for the card and never falls back to the library's default unit, which
is the first reader and so the contact slot (`PcscReaderChoice`). With the
Elatec provider the SAM sits in a SAM socket of the same TWN4 that the card is
on (hardware revision G only), is found by its ATR in either socket, and needs
no setting.

The Elatec provider searches with `ElatecNetProvider.SearchedHfTagTypes`: every
high-frequency tag type but HID iCLASS. A TWN4 with iCLASS in the mask answers
SearchTag with "no tag" for a SmartMX that presents itself as DESFire (SAK
`20`, GetVersion type `81`), although the card is activated, so RFiDGear saw no
card at all; never set `HFTagTypes.AllHFTags` in that provider. The facts are in
`DEVELOPER_NOTES.md` (The TWN4 search mask).

### DESFire ISO names (M3)

An NFC Forum Type 4 tag is a DESFire card with ISO names: the application has
an ISO ID of its DF (`E110`) and the DF name `D2760000850101`, the capability
container is the file `E103` and the NDEF file `E104`. They are fixed when the
application or file is created. `DesfireIsoNames` (`Infrastructure/
AccessControl`) holds them and says whether they can be used (`Check`: an
application with ISO names has the ISO ID of its DF, a DF name has 1 to 16
bytes and goes with it, a file has an ISO ID and no DF name, `0000`, `FFFF`,
`3F00` and `3FFF` are ISO's own). `ReaderDevice` has
`SupportsDesfireIsoNames` (default false), and the internal
`CreateMifareDesfireApplicationWithIsoNames` and
`CreateMifareDesfireFileWithIsoId`, which check once for every reader and
answer `ProtocolConstraint` without sending anything for names that cannot be
used, a file of another kind than standard data or backup, and a reader that
cannot; the part a reader
implements is `CreateDesfireApplicationWithIsoNamesAsync` /
`CreateDesfireFileWithIsoIdAsync`. The existing `CreateMifareDesfireApplication`
and `CreateMifareDesfireFile` are not changed in what they send. The PC/SC
provider implements them through LibLogicalAccess (`createApplication(...,
FIDS_ISO_FID, isoFID, isoDFName)`, `createStdDataFile(..., isoFID)`; a card of
the first generation is refused before a frame is sent). The TWN4 has no call
for them in its DESFire library and sends **plain native frames** through
`ISO14443_4_Tdx` (`DesfireNativeFrames` builds them, `ElatecNetProvider.
DesfireIsoNames.cs` sends them: select the PICC or the application, then
`CA` or `CD`/`CB`), **without authentication**: the card has to allow
creating without a key (a blank card, an application with the key settings bit
`0x04`). A call that asks for the PICC authentication answers `AuthFailure` at
once and sends nothing (the task asks again without), a card that wants a key
answers `AuthFailure` too, and the key of a call is never used. Each frame is
sent once, only to a tag that talks ISO 14443-4 (SAK bit 5), under the lock of
the COM port; the status byte of the card is the answer (`DesfireNativeFrames.
ErrorOf`). The frames were sent to a real EV3 by hand (S3 spike), and
`DesfireIsoNamesElatecHardwareTests` built a Type 4 tag on an EV3 through the
provider on a TWN4 (twice, 2026-12-22).

The task "Create Application" has the boxes `IsoAppFileId` (the ISO ID of the
DF) and `IsoAppDfName`, the task "Create File" the box `IsoNewFileId`
(`MifareDesfireSetupViewModel.IsoNames.cs`; the dialog tabs and two resource
strings each). They are hexadecimal texts, **saved only when something was
typed** (an empty or blank box is `null`, which `XmlSerializer` leaves out), so
a project that never used them has the same text and revision as before; a
test serializes the task with them typed and removed. The commands check the
names before they touch the reader or ask for a key: names that cannot be used
(`DesfireIsoNames.Check`), a file type that has no ISO file ID, and a reader
without `SupportsDesfireIsoNames` end the task `ProtocolConstraint` with
nothing sent, and the status text names the kind of problem, never what was
typed. A refused PICC key is retried without authentication as for an
application without names.

**The NFC Type 4 preset** (Edit > Add / Edit Task(s) > Mifare > "Add NFC Type 4
Tag Tasks (Desfire)", the last entry of that submenu, below a separator and
with a tooltip, because it opens no dialog but adds five tasks at once;
`MainWindowViewModel.AddType4TagTasksCommand` /
`TryAddType4TagTasks`, built by `Type4TagPreset`) adds five **ordinary** DESFire
tasks after the tasks of the project, under the same edit gate as any change of
the list (refused while a run, load or other edit is in progress): create
application `0x000001` (`E110`, DF name `D2760000850101`, AES, 1 key, key
settings `0F`), create file 1 (`E103`, 15 bytes: read free, write and change
key 0), create file 2 (`E104`, 2048 bytes: read and write free, change key 0),
write the capability container to file 1, change the settings of file 1 to read
free and no write (key 0 may still change it). Each task but the first runs
only when the one before ended `NoError`. The keys are the factory keys (PICC
2K3DES zeros, application AES zeros). The container is the data of the write
task itself (`ChildNodeViewModelTemp`, `RefreshDesfireDataFromFileBeforeWrite`
off), so it is saved with the project, and the length of the selection is saved
with it (the start is not, and is 0). A test builds the tasks, runs the first
four against a fake reader, saves and loads them. On an EV3 on a TWN4 the five
tasks ran as they stand (2026-12-22) and the tag read back through a session.

### Task System

Tasks are modeled as sequential, indexed items with optional dependencies (prior
task index + expected error code). Lazy evaluation: a task only executes if the
dependency condition is satisfied.

Task categories:

- **DeviceHelper** — reader-level operations (connect, beep, LED)
- **GenericChip** — chip detection / UID reads
- **MifareClassic** — sector read/write/authenticate
- **MifareDesfire** — application/file CRUD (DES, 3DES, AES)
- **MifareUltralight** — page read/write

`TaskExecutionService` drives sequential execution with error handling;
individual task VMs implement `ITaskViewModel`.

A Check UID task (`GenericChipTaskViewModel`, decided by `ExpectedUid`)
compares the UID of the card the run read with a UID typed into the task (a
question: "no" is `IsNotTrue`, a logic answer) or with a placeholder such as
`$EXPECTEDUID`, which names a variable of the run (a start-up argument,
`startRun` of the bridge, an extension): the card that whoever calls expects,
so the project (and its revision) does not change from card to card. A
placeholder without a value, with an empty one or with another UID ends
`CardNotExpected`, which is no logic answer: a run that ends with it has
`failed` (also when a branch of the project handles it), and a branch written
for "another card" does not take it. The loop hands the variables to the task
for the time it runs (`Args`, not saved), runs the three checks of the generic
chip task through one method, and checks the UID that the read of the run found
at its start (`cardUid`), never what the reader may still hold of an earlier
card. A Check UID task was saved by the dialog and never run by the loop for a
long time (the loop stayed on its position); a generic chip task of the type
`None` or `ChangeDefault`, which the dialog does not save, still is not run.

### Placeholders `{{Group.Name}}`

A text of a task may name values of the run with `{{Group.Name}}`
(`PlaceholderResolver` in `RFiDGear.Contracts`, pure, so that an extension's
editor can show the same grammar; `RunContext` in the host collects the
values: the card of the run, the day, the variables of the caller, the results
of the tasks that have run). The groups are `Card.UID`, `Card.Type`,
`Date.Today` (`yyyy-MM-dd`, never the culture of the computer), `Var.NAME` (the
variable `$NAME`, found without regard to case; a name without a dollar sign is
no variable), `Task.Result` (the task before this one) and `Task.<n>.Result`
(the task whose number the project shows, as the name of its `ERROR`, only for
a task that has run in this pass). It is one pass over the text as it was
typed: a value is put in as it is and never looked at again. A path of two or
more parts in two braces is a placeholder, anything else with braces is text
(`{{"a":1}}`), and `{{{{` is the two braces as text.
**A placeholder that cannot be replaced stops the task before any card call or
write** (`PlaceholderUnresolvedException`; the answer of the resolver has no
`Text` then, so nothing with `{{...}}` can be written by mistake): the program
task and the report end `IsNotTrue`, and the log holds the type and the counts,
never a name or a value. The old `%UID` and `$NAME` expanders are untouched.
The program task runs them over the typed text between the placeholders in the
same pass (`transformLiteral`), so a value is replaced by neither; a report
field resolves `{{}}` first and the old markers after, so a value in a report
field that contains `%UID` is replaced again (the help says so). Wired so far:
the program task and the content of a report checkpoint; nothing is saved, the
text of the task is the same after the run. The other task kinds and the
extension tasks of M4 come next.

### Ultralight / NTAG

`MifareUltralightSetupViewModel` is the task kind for the chips of the Type 2
family with 4-byte pages: MIFARE Ultralight, Ultralight C, Ultralight EV1
(MF0UL11, MF0UL21) and NTAG213, NTAG215, NTAG216. It reads and writes pages.
Lock pages, counters, signatures and changing a key or a password are not
tasks.

- `ReaderDevice` has three virtual operations (`ReadMifareUltralightPagesAsync`,
  `WriteMifareUltralightPagesAsync`, `AuthenticateMifareUltralightAsync`; the
  default answer is `ProtocolConstraint`) and `SupportsUltralightAccess`, which
  a task asks before it asks a key provider for anything. A call carries an
  `UltralightAccess` (the chip the task expects, how it authenticates, the
  opt-in for protected pages) and answers an `UltralightResult`.
- The layout of each chip is a table (`UltralightMemoryMap`, every row pinned
  by a test). A chip that is not in it is refused, never guessed at. Pages 0 to
  3 and the lock, configuration, password and key pages are written only when
  the task opts in (`AllowProtectedPages`) **and** names the chip. That is
  checked before a key is asked for, and again by the reader.
- The Elatec provider reads and writes every chip of the family. The PC/SC
  provider (LibLogicalAccess) knows only the plain Ultralight and the
  Ultralight C: an EV1 or an NTAG answers `ProtocolConstraint` there, and
  nothing is sent to the card.
- Keys use the secure key slots above: the key of an Ultralight C is one slot
  (`TripleDes2K`, 16 bytes), the password (4 bytes) and the PACK (2 bytes) of an
  EV1 or an NTAG are two. The byte order of the C key is not verified on a card
  and no key is offered as a default. The bridge has no wire name for a
  password or a PACK, so a slot bound to `bridge-client` ends `KeyUnavailable`.
  Never send the factory password `FFFFFFFF` of an NTAG to a card: a failed
  try counts against the limit of tries.
- One operation runs at a time per task (`IsRunning`), and while it runs the
  dialog cannot be closed. The grid of pages in the dialog is a view of the
  task (`PageRows`, no part of the project); while a row is not a whole page
  the data keeps the rows apart by a mark that no run accepts.
- Hardware cases and the checklist: `RFiDGear.HIL.Tests/ULTRALIGHT.md`. The
  reader layers were probed with an NTAG215 on an Elatec reader (reads, writes
  and a refused password) and a PC/SC reader (which does not know the chip);
  the task, the dialog and the hardware cases have not run on a card, and no
  plain Ultralight, Ultralight C or EV1 card has been tried at all.
  `DEVELOPER_NOTES.md` has the facts that bite.

### MIFARE Classic

The read, write and MAD calls of both readers run on one layer,
`Infrastructure/Classic`, and on four primitives per reader (`IClassicPort`:
log in, read a block, write a block, wake the card). `ReaderDevice` holds the
calls (`ReadMifareClassicSectorAsync`, `ReadMifareClassicSingleSector`,
`WriteMifareClassicSingleSector`, `WriteMifareClassicSingleBlock`,
`ReadMifareClassicWithMAD`, `WriteMifareClassicWithMAD`); a provider only
overrides `OpenClassicPortAsync` and `ClassicGate` (the PC/SC session gate, the
COM port lock of the TWN4). `ElatecClassicPort` and `LlaClassicPort` hold no
logic; the logic is in `ClassicOperations` and `ClassicMadOperations`, which
are tested against `SimulatedClassicChip` (tests), a chip in memory that
enforces the access bits and halts the card after a refused access.

- Pure types, each pinned by tests: `ClassicLayout` (sectors 0 to 31 have 4
  blocks, 32 to 39 have 16), `ClassicAccessBits` (the condition of a group is
  `C1 + 2 * C2 + 4 * C3`; the table of what a key may do; the three bytes with
  their inverses), `ClassicMad` (CRC8, AIDs little-endian, MAD1 and MAD2, the
  general purpose byte `ClassicMadGpb`), `ClassicSectorKeys` (an erased buffer;
  a key that is no key never reaches a card).
- **Key B is data while a key may read it** (the transport configuration `001`,
  `FF078069`): it cannot log in, whatever the reader says. PC/SC readers answer
  a login with yes and the chip judges at the next access, so a login is proved
  by reading the trailer; a refused access halts the card, so the next command
  fails once unless the card was woken (a throwaway login on PC/SC, a search for
  the tag on the TWN4). The wake belongs after a refusal, never between two good
  sessions and never as a retry of a write.
- The TWN4 numbers the sector of a login by the first block of the sector
  divided by four (`ElatecClassicPort.SectorNumberOf`).
- **One attempt** (the key rule): every write is one attempt, read back, never
  repeated. The first block that fails ends the call. A write that the chip
  refuses is looked at once (is the card still there?) and ends as
  `AuthFailure` or `TransportError`; a block that does not read back as written
  is `Unknown`.
- `ClassicWritePolicy` decides before a key is asked for: block 0 and a trailer
  are written only on an opt-in (`AllowManufacturerBlock`, `AllowTrailer`), the
  access bits of a trailer must be consistent, and access bits that can never
  be changed again need a second opt-in (`AllowFinalAccessBits`). The sector
  write is data blocks only (32 bytes for sector 0, 48 for a sector of 4 blocks,
  240 for 16). `WriteMifareClassicSingleBlock` may write a trailer (the dialog
  does) and never block 0.
- **The MAD write** puts the data first, then the directory, then the trailers,
  and never a directory entry before the data. A chip without a MAD gets one
  (MAD2 where sector 16 exists) because the call asks for it; the sectors that
  the data reaches get the new keys and access bits, and the others of the
  application stay as they are. Refusals (an AID of the administration, a sector
  of another application, no room, a missing key, final access bits) happen
  before the first block. Sector 0 and sector 16 hold no application.
- The legacy `Sector` property of the reader is shared by every call. A caller
  that reads it after an `await` may get the sector of another read: use
  `ReadMifareClassicSectorAsync`, which hands the sector back with the answer.
  The property is set under the gate, for the old call only.
- The dialogs take the access bits through `ClassicAccessBits`
  (`MifareClassicSectorModel`: the text of the trailer, `SAB`, all derived from
  the conditions). The status text says which answer failed
  (`ClassicFailureText`: only `AuthFailure` is a refused key) and the task ends
  with that answer.
- Hardware cases and the checklist: `RFiDGear.HIL.Tests/CLASSIC.md`. The PC/SC
  reader was probed with a 4K (reads, the reselect, a write experiment with the
  old code); the layer, the writes, the MAD and the dialogs have run against
  the chip in memory only, and the TWN4 has not been tried on a card.

### MIFARE SAM AV3 setup

Tools > "MIFARE SAM AV3 setup..." (`SamSetupView`, `SamSetupViewModel`) sets up
a MIFARE SAM AV3 that sits in a PC/SC reader or in a SAM socket of a connected
TWN4 (issue 347). It needs no project. It finds the SAM, activates a new one,
authenticates as host and writes one key into a key entry. Using the key in a
SAM is not part of it. The window lists the SAMs of both kinds of reader
(`ISamFinder`: `SamReaderFinder` for PC/SC, `Twn4SamFinder` for the sockets,
`CompositeSamFinder` for both, made by `SamFinders.Create`); the sockets only
while the Elatec reader is the one in use and connected. A TWN4 sees a SAM AV3
only from hardware revision G
(TWN4 MultiTech 2, two SAM sockets); the revisions D (TWN4 Legic 45) and E
(TWN4 MultiTech) never do, which was the cause of Elatec.NET issue 28 (Elatec
support, 2026-11-17). The task commands use the SAM on a revision G (see the
relay below); the record is `RFiDGear.HIL.Tests/SAM-AV3-FIRST-CONTACT.md`.

- The code is `Services/Sam`. `SamReaderFinder` looks at the ATR of the card in
  each PC/SC reader (historical bytes `MIFARE SAM AV3`) **without connecting to
  any card**; only a card that is a SAM is connected to (`Open`). The finder of
  a TWN4 takes **no** `SamPortGate`, unlike `Twn4SamConnector` of the relay: the
  window holds that gate already, and a second `TryEnter` would answer busy.
  `LlaSamReaderSource` is the one class that touches LibLogicalAccess, and it
  holds no logic. `LlaSamApduChannel` is the `ISamApduChannel` that Elatec.NET's
  `SamAv3HostSession` needs. It sits on the **data transport** of
  LibLogicalAccess, not on the reader card adapter: the adapter throws for every
  status word but `9000`, and the host protocol needs `90AF`, and `6985` tells a
  new SAM. A reader that fails is a `SamReaderException`; a SAM that says no is
  a plain `SamException` with a status word.
- `SamSetupService` has the steps: connect (SAM_GetVersion), authenticate (key
  entry 0, version 0), activate (SAM_LockUnlock), write a key entry (a PICC
  key into 1 to 127, version 0: AES-128 with Keep IV, SET `0x0024`, or a DESFire
  native DES/2K3DES key, SET `0x0000`; Elatec.NET writes AES-128 only, so the
  native entry is built by `SamKeyEntryFrame` and sent through `ExecuteSecureAsync`).
  Each is one attempt and never repeated.
  **The activation worked on the one real SAM AV3 it was tried on (2026-11-15:
  `90AF`, `90AF`, `9000`, and the SAM stayed activated after it was taken out
  and put back). No way back is known, so it is treated as irreversible.** It
  asks first (`ISamSetupDialogs.ConfirmActivate`, No is the default) and sends
  nothing without a yes. A step that changes a real SAM (the activation, a key
  write) runs only after the person has said go for that step, in a test, a
  script or a window.
- A key is the factory key (16 zero bytes), a stored key (the Credential
  Manager, slots `sam.master` and `sam.newkey`) or typed into a `KeyEntryBox`.
  It lives in a pinned buffer (`SamKeyBuffer`) for one step and is erased after
  it. No log line of RFiDGear holds a key, a reference, a reader name, the
  serial number of the SAM or the text of an exception. SAM_GetVersion gives the
  serial number as well: `SamDetection` keeps the first 14 bytes (hardware and
  software information) and drops the rest. The own trace of LibLogicalAccess
  (`config.log.enabled` with `seecommunication`) would write the whole answer;
  leave it off while a SAM is in a reader.
- The window holds `MainWindowViewModel.ReaderGate` and sets `IsReaderBusy`
  while it is open (`SamSetupGate`): a host session lives on the connection, and
  any other connect to that reader could reset the SAM. If somebody else holds
  the gate, the window does not open.
- After a key entry was written the setup reads it back (`SAM_GetKeyEntry`,
  `SamKeyEntryInfo`): a blank entry is disabled (SET bit 9), so the entry must
  read back enabled, AES-128 and of the PICC key class (ExtSET), or the key in
  it cannot be used. The key itself cannot be read back.
- `SamPiccSession` authenticates a DESFire card, and changes its keys, with
  keys that stay in the SAM (`SAM_AuthenticatePICC` INS `0A`,
  `SAM_ChangeKeyPICC` INS `C4`): the PC relays between the SAM in the contact
  slot and the card in the contactless slot, one attempt per step.
  `SAM_KillAuthentication` (`80 CA 01 00`, **no Le**) comes before the first
  step and after a part 1 that was not finished; a card that answers `91CA`
  to the select gets the select once more (it changes nothing).
  `SamKeyReference` (`entry:version`, provider id `sam`, entries 1 to 127)
  names such a key and holds no secret; `SamPiccConnector` opens the SAM for
  one operation under `SamPortGate`, which the setup window takes as well.
  Both providers relay through `SamRelay.RunAsync` (the gate of the reader's
  session is held, the SAM is opened first and the card second, both are let
  go of, an exception ends as `TransportError`) and three virtual operations
  of `ReaderDevice` (`SupportsDesfireSamKeys`,
  `AuthenticateMifareDesfireWithSamAsync`,
  `ChangeMifareDesfireKeyWithSamAsync`). The PC/SC reader does it in
  `LibLogicalAccessProvider.Sam.cs` (the SAM in the reader that the setting
  names). The TWN4 does it in `ElatecNetProvider.Sam.cs` with the classes
  `Twn4*` of `Services/Sam`: `Twn4SamConnector` looks at both SAM sockets,
  takes the card whose ATR says `MIFARE SAM AV3` (two of them are
  `SamAmbiguous`, none is `SamNotFound`), sets the socket up for T=1 from the
  ATR (`Twn4AtrReader`, no PPS) and powers it down when it is let go of; the
  card on the antenna is searched once, after the SAM is open
  (`Twn4CardSide`: the SAK and the first frame of GetVersion), and gets the
  frames of the PC/SC relay as they are; the whole relay holds the lock of the
  COM port. `ITwn4SamRelayPorts` hides the reader (`ElatecTwn4Ports` is the
  thin class over Elatec.NET). A reader that knows nothing of the SAM keeps
  the defaults of `ReaderDevice` (no support, `ProtocolConstraint`), and a task
  on it ends `KeyUnavailable` before anything is sent. Four commands of the
  DESFire task call them
  (`MifareDesfireSetupViewModel.Sam.cs`): the task "Check: App Key", "Change
  PICC Master Key" and "Change Application Key", and the button that
  authenticates the PICC master key; every other command and every check task
  refuses a key of the SAM. What the SAM and the card did:
  `RFiDGear.HIL.Tests/SAM-PICC-FIRST-CONTACT.md`; the checklist of the
  commands, not run on a card yet (on a TWN4 the provider ran the cases 1 to
  6, the PICC master key and the application keys, but nothing was run
  through the task window): `RFiDGear.HIL.Tests/SAM-PICC.md`.
- Hardware: `RFiDGear.HIL.Tests/SAM-AV3.md` (a read-only case, a case that
  writes a key entry, and the checklist for the window).
  `RFiDGear.HIL.Tests/SAM-AV3-FIRST-CONTACT.md` is the record of the first
  session with a real SAM: every APDU and answer (UID masked), what was found
  (the activation, the version byte that changed, the key entry that reads
  back) and what is still open. The window itself has not been clicked with a
  real SAM.

### Automatic Mode

Continuous card handling is one state machine, `AutoModeController`
(`Services/AutoMode`). The menu toggle, the `AUTOMODE=1` start-up argument and
the host API all drive it, and nothing else polls the reader for new cards.
Its `IsEnabled` flag is the state; the reader timer is only a clock, because
every run switches the timer off and puts it back.

A card is run once per *presence*: a poll that finds the reader empty ends the
presence, so a card that stays is not run again, and a card that is taken away
and put back is. The card is remembered when its run is admitted, so a run that
fails is never repeated by the machine (the one-attempt rule). A run made by
hand counts as processing the card on the reader, and the card it really read
(the execution service reads once more) is the one remembered. A fault, a
timeout, a run the watchdog gave up or a lost reader stops the mode instead of
guessing, whoever started the run; an ordinary task failure does not. A run of
the mode that waits for a reader scan of an extension is withdrawn by a stop.

### External Control Bridge

A program next to RFiDGear (SIE Encode is the reason it exists, issue 232) can
drive the official process over ONE named pipe, JSON-RPC 2.0 (StreamJsonRpc
2.26.150), built into the host: `Services/ExternalControl`. It listens only
when the setting `EnableExternalControl` is on OR the start-up argument
`EXTERNALCONTROL=1` is given. The contract is `RFiDGear.Bridge.Contracts`
(plain `net10.0`, no references, assembly version `1.0.0.0`, shipped with the
installer); `RFiDGear.Bridge.Contracts/README.md` is the protocol,
`CLIENT-GUIDE.md` the guide, `RFiDGear.Bridge.SampleClient` a working client
whose tests (`BridgeSampleClientTests`) prove the guide. The contract is NOT
frozen until the hands-on checklist `RFiDGear.HIL.Tests/EXTERNAL-CONTROL.md` has
passed with a real reader; until then a snapshot may be re-baselined.

- `ExternalControlService` is the composition: `BridgeServer` (the pipe, one
  session at a time, current user only) -> `BridgeSession` (one `JsonRpc`, one
  event consumer) -> `BridgeService` (the guard: hello first, capability gate,
  start-up gate, faults to wire errors). It never touches the main window; what
  it needs arrives as a delegate. The application creates it in
  `MainWindowViewModel.StartExternalControl` right after the extension host.
- Every method and event of the contract has exactly ONE `[Capability]`; the
  `hello` answer is generated from those attributes (`BridgeCatalog`), so a
  capability cannot be advertised without a method and a method cannot be
  called without its capability. A new request field ships only with a new
  capability a client has seen. A guarantee (`execution.journal`,
  `project.revision`) has no method and is listed in
  `BridgeCapabilities.Guarantees`.
- **Project revision** (`project.revision`): `loadProject` and `getStatus` give
  a `revision` of the loaded project, `startRun` takes `expectProjectRevision`
  and refuses (`projectMismatch`, never started) a project in another state,
  and the result carries `projectRevision`. It is a keyed hash
  (`ProjectRevision`, key made at process start, never written) of the text a
  save would write (`XmlSerializer` of `ChipTaskHandlerModel`), so unsaved
  changes count, and a typed key in a task is not recoverable from it; it is
  valid for one process only. What a run writes into the tasks is left out:
  results are `[XmlIgnore]`, and `ProjectRevision` removes the elements that
  a read fills (`ChildNodeViewModelFromChip` always, `ChildNodeViewModelTemp`
  unless the task is `WriteData` that does not refresh from a file) and the
  focus (`IsFocused`); the bytes a DESFire write would send (a selection that
  is not saved, `TryGetDesfireWritePayload`) are added. Some fields are both
  input and result (DESFire writes `AppNumberCurrent`, `KeyVersionCurrent`
  and `FileSizeCurrent` itself), so no list can sort them: `RevisionLineage`
  (`RunSupervisor`) records that the state after a run of the bridge is the
  project it started with, and `CheckProject` accepts either. The state after
  the run is read by the host itself (`TaskExecHostImpl`, the `runEnding`
  callback of `IPreassignedRunExecution`) in the `finally` of the run, before
  it lets go of the coordinator gate, so no edit and no load can commit between
  the end of the run and that read; a host that could not read it (the window
  did not answer within 2 s) leaves the difference unrecognized and the next
  run is refused. Runs of the window, of automatic mode and of extensions are
  not followed. The project host gives the revision through the internal
  `IProjectRevisionSource` (a host without it does not offer the capability
  and refuses a run that expects a revision); `LoadWithRevisionAsync` takes it
  inside the commit of a load. It is read on the main window's thread.
- **Verification details** (`execution.verificationDetails`, a guarantee): a
  task that compares values says what it compared as `VerificationDetails`
  (`RFiDGear.Contracts`, numbers and fixed tokens, never a key; an optional
  `init` member of `TaskOutcome`, so the constructor and the deconstruction are
  unchanged). A task implements the internal `ITaskVerificationSource`
  (`MifareDesfireSetupViewModel.Verification.cs`, written by
  `DesfireFileSettingsVerification` from the `DesfireFileSettingsComparison` of
  its last attempt). The task loop reads it when the task has just ended
  (`CreateTaskObservation`, only for an executed task and not for one that the
  watchdog gave up), `TaskOutcomeMapper` copies it into the outcome and
  `BridgeMapper.ToVerificationDto` onto the wire; a task that throws when asked
  has none and the run goes on. A new kind needs a token in both contracts
  (`VerificationKinds` and `DetailKinds`, pinned equal by a test) and no new
  capability.
- **Writing a card under approval** is a single run, not automatic mode: the
  guide's "Reference flow: one card, one approval, one run" and the sample
  client (`RunApprovedCardAsync`, command `approved-run`) are the reference.
  `ApprovedRunOutcome.IsConfirmed` says when a result may be recorded as
  written: the run completed and the card it read is the approved one. The
  revision is not compared: RFiDGear refuses a run in a state that is neither
  the approved one nor one that a run of this client left behind
  (RevisionLineage) before it starts, so a started run is in an acceptable
  state, and in a series of cards the result of every card after the first
  starts with the state the card before it left. The revision of the result is
  for the record of the job.
- **The bridge never retries a card operation, and never repeats a request.**
  `startRun` is idempotent by the client's request id (`RunRegistry`,
  `RunSupervisor`: admission by compare-and-swap, the window's callback must win
  before it touches the host, the 5 s wait must win before it answers
  `uiUnresponsive`), answers when the run is admitted and not when it ends, and
  a write-ahead journal (`RunJournal`) lets a restarted RFiDGear still know
  which ids it admitted. An error carries `neverStarted: true` only when that is
  certain.
- Every result gets a number (`resultSeq`) in one sequence for the runs of
  clients and those of automatic mode (`RunRegistry` keeps the last 64 for
  `listRunResults`). Events are hints and never replayed: the truth is
  `getStatus`, `getRunResult` and `listRunResults`.
- Automatic mode is driven through the internal `IAutoModeControl` (an enum
  answer instead of an exception text, and the number of a start). What a client
  owns is a claim on one START of the mode (`AutoModeController.CurrentSession`,
  `StopIfSession`), never on "the mode", so a mode the user switched on is never
  stopped for a client.
- **Automatic mode that waits for approval** (`autoMode.approval`):
  `startAutoMode` with `requireApproval` shows every card to the client that
  started the mode and runs it only when that client approves it. It needs
  `stopOnDisconnect` (nobody would be left to answer otherwise); an
  `approvalTimeoutMs` of 2 to 120 s (default 15 s) is allowed only with it. The
  machine (`AutoModeController`) asks an `IAutoModeApproval`, which on the
  bridge is the `AutoModeApprovalGate` of that start, for each presence: a card
  put on the reader gets a new `presenceId`, also the same card put back. The
  gate publishes `cardPresented`; the answer is `approveCard` (optional
  `expectProjectRevision`, and `variables` that are merged over the start-up
  variables for that one run and for no other) or `declineCard`. Only the
  connection that started the mode can answer, once, for the card that is
  waited for; every other answer is `approvalNotPending`. What the gate says
  is addressed to that connection (`BridgeServer.Publish` takes it): a client
  that connects after it left never sees a card, or the end of a card, of the
  start that ended, and a card that arrives after the start ended is not shown:
  the check that the start has not ended and the hand-over of `cardPresented`
  to the queue are one step under the lock that a cancel takes, so nothing is
  shown after the notice that the mode stopped. The wait ends at the time
  `cardPresented` announced (`expiresAt`), not a whole limit after the revision
  was read.
- What each end of the wait does (`cardPresentationEnded` says it, with the
  run id for `approved`): declined, not answered in time (`expired`), overtaken
  by a stop, a connection that ended (`clientLost`): nothing runs, and the card
  stays remembered, so it is not offered again until a poll found the reader
  empty. A run that was not admitted (`notAdmitted`) or a project that is not
  the revision the approval named (`projectChanged`) does not run either, but
  the card is offered again with a new presence id. A request that fails before
  it was admitted (an exception) is told as `notAdmitted` too, so that the
  program does not wait for the end of the presence, and the mode stops; a run
  that was admitted is never told as refused. The revision is checked in
  `RunAllOnceCoreAsync` after the window holds the execution slot, so nothing
  can change the project between the check and the run. The check is exact (no
  lineage as for `startRun`): when the approval names a revision, the run
  starts only in that very state, and its result carries that same revision (it
  is the one the run started with). A run changes the project (the tasks write
  some of their own settings), so the revision differs from card to card: the
  one in `cardPresented` is read when the card is shown, after the run of the
  card before it, and a client names that one, not one it read earlier. The
  result of the run carries the `presenceId`. A start with approval is never
  agreed on again (`AutoModeActive`), and the mode of a user is never taken
  over for approval.
- **The card is held to the approval.** While the program decides, the ticks
  that come meanwhile still look at the reader (`WatchPendingCardAsync`; the
  tick that waits holds the machine, and a look takes the scan slot): a card
  that is gone or replaced withdraws the wait (`cardChanged`) and ends the
  presence as an empty poll does, so a card put back is a new presence. What a
  look saw counts even if the program approved while it was under way, unless
  something was written down since (the card stamp says that): the approval is
  then refused at admission. The approval carries the UID it was given
  for (`AutoModeApproval.Uid`). The window looks at the reader once more, with
  the execution slot held, before it admits the run
  (`VerifyTheApprovedCardAsync`): another card is `cardChanged`, a reader that
  cannot tell is `notAdmitted`, and both offer the card again. The run's own
  read is held to the UID too (`TaskExecutionRequest.ExpectedCardUid`): the
  service compares it right after its public read and before anything else is
  sent to the card, because the PC/SC listing of the applications of a DESFire
  card can authenticate with a default key. Another card, or none, ends the run
  before the first task (`ApprovedCardChangedException`: a fault, which stops
  the mode). The execution slot that the window holds during its look is given
  back if the look throws.
  A run that another path made on the card while the program decided (the card
  stamp changed) is not repeated for the approval (`cardChanged`; the card stays
  processed). The gate refuses an answer after the time limit itself, whether or
  not its timer has fired (it looks at the clock again after checking the
  variables), and a gate that was cancelled shows no card that arrives later. A
  removal and a return between two ticks are not seen, as everywhere in the
  mode.
- **The report variables of an approval** (`REPORTTARGETPATH`,
  `REPORTTEMPLATEFILE` and their aliases) mean what they mean for any run: the
  execution service reads the report paths from the fields of its request, so
  `ReportVariables` (one resolver, also used by `TaskExecHostImpl`) turns them
  into those fields. The gate checks them when the program approves (an unusable
  one is `invalidRequest` and the card keeps waiting), the window applies them
  to that one run and keeps them out of its own report state, and builds the
  report with a writer that has a work folder of its own
  (`report-work\<runId>` in the application folder, removed after the run): the
  writer keeps the report it is building in a file in its folder, and two
  writers in one folder would hand the fields of one card to the report of the
  next.
- Card keys: the built-in secure key provider `bridge-client`
  (`BridgeKeyProvider`) is bound to the connected client that called
  `registerKeyProvider`; RFiDGear then calls `resolveKey` on the client inside
  the registry's limits. No client means `ProviderUnavailable` and the task ends
  `ERROR.KeyUnavailable`. No key, reference, UID or text of a client reaches a
  log (only the type of an exception), and the text forms of the two messages
  are fixed strings.
- **Where a request for a key comes from** (`keys.context`, a guarantee that
  comes with `keys.provider`): `KeyChannel` asks `RunOriginResolver`
  (`RunOrigin.cs`) about the run id and puts `requestId`, `source` and
  `projectRevision` on the `ResolveKeyRequest`; `SecureKeyRequest` of the
  Contracts is not touched. A run is `bridge` while its record in `RunRegistry`
  is Admitting or Running (the revision is the one it started with); a run of
  the window is `gui` or `autoMode` as `WindowRunMarker` says, which
  `MainWindowViewModel.RunAllOnceCoreAsync` sets for the one run it holds the
  slot for; everything else (an extension, a task dialog button, no run id) is
  `other`, and a run that is over is never `bridge`. `registerKeyProvider`
  takes `ownRunsOnly` (default off, latest registration counts, the answer says
  what is in force): `KeyChannel` then answers `NotAuthorized` for every run
  that was not started over the same connection (`RunRecord.SessionId`, which
  `startRun` records; a run a client left behind belongs to nobody who
  connects later) and does not call the client. The run of a card that the
  connection approved in automatic mode is its own as well: the window runs
  it, so its source stays `autoMode`, but the gate notes the run id with its
  connection when the run is admitted (`ApprovedRunTable`, before the notice
  and the first task) and the resolver gives that connection back; a run of
  the mode that nobody approved is nobody's. The sample client's own check
  (`StartedByThisClient`) knows these runs from the `cardPresentationEnded`
  notices with the reason `approved` (the latest 64) and waits a little for a
  late one (`ApprovedRunWait`): the key request and the notice travel on
  different paths. These are information and a
  convenience, not protection against a hostile program of the same user (see
  the guide).
- **The loop of a client for the mode that waits for approval**
  (`ApprovalModeLoop` of the sample client, the reference for the guide's
  "Automatic mode that waits for your approval"): it starts the mode with
  `requireApproval` and `stopOnDisconnect`, hands each `cardPresented` to a
  decision (`CardDecision`) and answers with the presence id. The decision
  runs on its own task, so the events are never held up by it; a decision
  that ignores its token is abandoned, not waited for. Its token belongs to
  its `PendingCard` and is NOT linked to the caller's token: a link would run
  the callbacks that the program registered on it inside the caller's own
  `Cancel`, where one that blocks or throws surfaces in the caller. The loop
  drops the decision when the wait for its card ends or the loop does
  (`PendingCard.Drop`: `CancelAsync`, so the token is cancelled when it
  returns, the callbacks run elsewhere, and the source is disposed after
  them), and starts no request once the token of the card or the caller's is
  cancelled (`GivenUp`, looked at right before a request goes out; the
  caller's token is cancelled when its `Cancel` starts, before the loop has
  looked at it). That is a check before the send and no recall: a request
  that has gone out stays out, and the decline that follows an approval that
  RFiDGear refused as `invalidRequest` is not checked again. It fails closed:
  a decision that throws (a time limit of its own too), or a pin on a state
  that RFiDGear did not tell, is a decline; a late answer
  (`approvalNotPending`) is tolerated.
  `CardOutcome.Answer` says what was sent: `approved`, `declined`, `late`,
  `failed` (the request failed after the wait ended), `none` (nothing was
  sent) or `pending` (a request went out and RFiDGear has not replied; the
  card notes that before it sends, `MarkSent`, and a reply is waited for
  `Grace`, 2 s, at the most).
- **The loop and the mode:** it listens from before its own start, so a
  notice that a mode ended can be about an EARLIER mode and be the first thing
  it reads. It is checked with `getStatus` (`OwnModeIsOnAsync`: enabled and
  `startedBy` `bridge`, which a user's mode never is and which, on a bridge
  that serves one client at a time, is the loop's own): the loop goes on when
  its own mode is on, and ends when it is off or RFiDGear cannot say (the stop
  below is still tried then). The end of a wait for a presence it was never
  shown (a late notice of an earlier mode on the same connection) is ignored.
  When the loop ends it drops the decisions, stops the mode only if it started
  it and `getStatus` still shows a client's mode (`stopAutoMode` stops any
  mode, the wire has no "stop mine", and the notice that its own mode ended
  may be on its way while a user's mode is already on; a mode that RFiDGear
  started without the approval is a client's mode too and is stopped; a
  refused start, `autoModeActive`, and a mode that ended are left alone; a
  program that owns its connection closes it instead), then collects the ends
  of the waits for `Grace` (a card that was shown and not looked at yet is
  adopted as `none`; what RFiDGear does not tell is not made up), then lets
  go. Neither request waits for longer than `Grace`, and whatever they do the
  loop ends. It does not poll `getStatus`: a mode that ended without a notice
  is for the program to catch.
- **The command line and the tests of the loop:** `ApprovalPolicy` makes the
  fixed rules of `auto --approve-with=$NAME` (`--no-pin`, `--wait`, `--set`),
  `--decline` and `--no-answer` to try the flow by hand (cases 52 to 65 of
  `EXTERNAL-CONTROL.md`); it refuses an option it does not know, and only a
  bare `auto` is the plain mode that runs every card. `IsUidVariable` is the
  grammar of `ExpectedUid` (`$` and 1 to 64 letters, digits or underscores)
  and is shared with `RunApprovedCardAsync`. The tests
  (`BridgeSampleClientTests` `TheLoop_...`, `PendingCardTests`,
  `ApprovalPolicyTests`) put a stand-in between the loop and RFiDGear
  (`ServiceStandIn`, a `DispatchProxy` over `IBridgeService`; the sample
  client lets `RFiDGear.Tests` see its internals) to make a request slow or
  have RFiDGear say something it does not, and
  `client.CardPresentationEnded(...)` injects a late notice. The test filter of
  a mutation run has to name every new test class.
- Logs hold method names, request and run ids, numbers and error kinds. Never a
  variable, a path, a UID, a key or the text of an exception (`SanitizedException`
  is for the existing logs; the bridge logs only the type). Errors on the wire
  carry an `errorId` that matches the log.
- The tests: `BridgeTestClient` (a typed client on a real pipe that overrides
  `GetErrorDetailsDataType`), `FakeExtensionHost` (scriptable execution, project,
  reader and automatic mode), golden JSON (`BridgeSamples`, `BridgeGolden`) and
  the approved API snapshot (`RFiDGear.Bridge.Contracts.api.approved`,
  regenerated with `RFIDGEAR_UPDATE_API_SNAPSHOT=1` and the filter
  `BridgeContractsApiSurface`). A test through the main window view model must
  pass a temporary journal folder.

### Editions at a glance

One codebase, two editions; which one runs is found out at run time
(`EditionPolicy`).

- **Free** (GitHub, MIT): MSI and bundle, self-updating. From the first release
  after v2.1.1 the installers carry **no extension** (v2.1.0 and v2.1.1 have
  the Card Check Assistant as an optional feature). The assistant is attached
  to each release as an extension package (`.rfext`, x64), which a
  person installs with File > "Install extension update...".
- **Store** (MSIX, paid, the trial is the Store's): self-contained and updated
  by the Store. It carries **every extension of the edition**: the Card Check
  Assistant, which the package script builds, and each extension whose
  `.rfext` is handed to it with `-ExtensionPackage` (private extensions are
  built in a private repository that has this one as a submodule). It loads
  no code that was added after the Store signed the package.
- Both keep their data in `%LocalAppData%\RFiDGear`, so on a PC that has both
  they share settings and logs. Seen with a test package on one PC: files that
  existed and files that did not (the log of a new day, the bridge journal
  `runs.jsonl`) were read and written there, and nothing was written into the
  private folder of the package under `%LocalAppData%\Packages` (see
  `DEVELOPER_NOTES.md`, "The Store edition").
- The contract has no edition: `IAppContext` says nothing about it, so an
  extension that must not run in the free edition has to ask
  `GetCurrentPackageFullName` itself, and the package of a private extension
  is never attached to a release.

### Store Edition (Microsoft Store)

The same binaries are also delivered as a self-contained MSIX from the
Microsoft Store: paid, with a trial that the Store manages. There is no build
flavor and no `#if`: the edition is found out at run time.
`AppEdition.IsPackaged` asks `GetCurrentPackageFullName`; `EditionPolicy`
(`Standard`, `Store`, `Current`) says what the edition may do
(`AllowSelfUpdate`, `AllowExternalExtensions`, the title suffix "(Store)"). A
test passes the policy to the constructor of `MainWindowViewModel` or sets
`Edition` of a `SettingsReaderWriter`; nothing sets it globally.

- Updates and extensions: the Store edition makes no `Updater` (the update
  services are `NoUpdateNotifier` and `NoUpdateScheduler`, `InitUpdateFile`
  writes no `update.xml`), hides the update entries, and loads extensions only
  from `Extensions` next to the executable (`MefHelper` chooses its folders by
  edition: no `%ProgramData%` folder, no `InstalledExtensions`; File > "Install
  extension update..." is hidden and its command returns at once). It loads no
  code that was added after the Store signed the package.
- **License** (`Services/Licensing`): `ILicenseService` reads the license
  (`GetAsync`), asks to buy (`PurchaseAsync`) and raises `Changed` on the
  window's thread. `RequiresLicenseCheck` is false for an edition without a
  license (`NullLicenseService`): the MSI edition gets no gate and no timer.
  `LicenseGate` decides. It **fails open** (a license that was never read
  counts as licensed), **keeps what it learned** (a failed read or an answer of
  "unknown" never replaces a known license, and the next try is after 15
  minutes), **never interrupts a run** (the dialog of an ended trial waits
  until no run or card session of an extension is in progress) and **goes by
  the newest answer** (every read has a number that a pushed license also
  bumps; an overtaken read is dropped, and the timer starts no second one).
  When the trial has ended it sets
  `ExtensionOperationCoordinator.ExecutionBlocked` (checked after the slot is
  taken, so no run slips in behind the dialog), stops automatic mode with
  `AutoModeStopReason.RunAborted` (a new value would change the frozen API
  snapshot) and shows the modal `LicenseDialogViewModel`: buy, or close the
  program. Help > Buy goes through the gate, so it cannot get round a run. The
  dialogs of single tasks and the quick check call the reader directly and are
  not gated one by one; the modal dialog covers the window. A Debug build reads
  `RFIDGEAR_FAKE_LICENSE` (`full`, `expired`, `trial:N`) to look at all of it.
- **The Store assembly** `RFiDGear.Store`: `Windows.Services.Store` needs a
  Windows-versioned framework (`net10.0-windows10.0.19041.0`), and a project
  cannot reference one that is higher than itself, so the host, its tests and
  its extensions stay on `net10.0-windows`. The host does not reference it:
  `StoreLicenseServiceLoader` loads `RFiDGear.Store.dll` by name from the
  folder of the executable when packaged, and a missing or broken assembly
  gives no license service (the program runs as an edition without a check).
  `StoreLicenseMapper` (in the host, tested) holds the rules that turn the
  Store's answer into a license; a copy that was not installed from the Store
  (`Package.Current.SignatureKind`) is not gated. Its name must not start with
  `RFiDGear.Extensions`. The target `GetStorePayload` names what the package
  needs of it (the assembly, `Microsoft.Windows.SDK.NET.dll` with 24 MB, and
  `WinRT.Runtime.dll`). The Store API has no simulator: it answers only for a
  package that was installed from the Store.
- **The package** (`RFiDGear.Store/Packaging`): `Build-StorePackage.ps1`
  publishes the program self-contained with `-r win10-x64 -p:UseRidGraph=true`
  (a publish for `win-x64` leaves out the 46 natives of LibLogicalAccess),
  adds the Store assembly and, in `Extensions`, the files of the Card Check
  Assistant (from its `.rfext`, which the script asks for by name and takes
  from a folder of its own run, after clearing the extension's output and
  building it non-incrementally; it passes `DeployExtensionsToRFiDGear=false`,
  so building a package never overwrites a real installation), checks the
  folder (no driver, installer, file of the self-update or native of another
  platform), writes the manifest
  (`runFullTrust` is the only capability) and packs it with `makeappx`.
  `store-identity.json` holds the identity of Partner Center (the app
  `StevenHansen.RFiDGear`): the package built from it is the one to upload.
  `-TestIdentity` makes a package for a test on a PC instead, with the
  identity `Placeholder.RFiDGear` (another package family than the app of the
  Store, so the two never replace each other), named `-test.msix`, never
  uploadable. `Make-StorePackage.bat` makes such a package: it asks for a
  test certificate (.pfx) and its password (hidden), checks the certificate
  before the build, runs `Build-StorePackage.ps1 -Sign -TestIdentity` and
  offers to install the package. Windows refuses a signature whose
  certificate has another subject than the publisher of the manifest, so a
  test package takes its publisher from the certificate, and `-Sign` without
  `-TestIdentity` stops before anything is built when the subject is not the
  publisher of the identity file. The password is in the environment only for
  that run and is written nowhere.
  No driver is part of the package, and a package cannot install one.
  `DEVELOPER_NOTES.md` has the checklist and what has not been verified.
- **More extensions in the package** (`StoreExtensions.ps1`): the Store
  edition loads no code that was added after the Store signed the package, so
  an extension of the Store edition is built into it: a private repository
  builds its own and hands the package over with `-ExtensionPackage <file or
  folder of .rfext>` of `Build-StorePackage.ps1` (or the environment variable
  `RFIDGEAR_STORE_EXTENSIONS`, paths separated by semicolons).
  `Make-StorePackage.ps1` takes the same parameter, looks at the packages
  before it asks and forwards them on the line that signs. The script reads
  each package into memory and checks it by the rules of RFiDGear's own reader
  (`ExtensionPackageManifest`, `ExtensionPackageReader`: the names, the
  archive against the list of files, the SHA-256 of each; a test compares the
  patterns and the list of host-owned assemblies with the program's), and in
  three things that the installer of the program does at install time and this
  path never would: the platform is x64 or none, `minHostVersion` is not newer
  than this package, and the file version of the extension's assembly is the
  version of its manifest. That happens after the certificate is looked at and
  before the work folder is cleared or anything is built, and a package inside
  the work folder is refused. The Card Check Assistant goes through the same
  checks. All files go into the one flat `Extensions` folder: the same
  extension twice, or a file of the same name with different content (the
  support library of the assistant keeps the assembly version 1.0.0.0, and the
  default load context binds one assembly per name), stops the build with the
  names of both packages, and the same file with the same content is written
  once. The id, version and SHA-256 of every extension are shown at the end.
  Without the parameter the package is the one of before. The hash is
  integrity, not authenticity: build the packages yourself.
  **The notices of such an extension travel apart from its package** (a
  `.rfext` cannot carry them): `-ExtensionNotice <file or folder of .txt>`
  (and `RFIDGEAR_STORE_EXTENSION_NOTICES`; `Make-StorePackage.ps1` takes it as
  well) hands over a text file for each extension, named `<id>.txt` or
  `<id>-<anything>.txt`, which goes into `Licenses\extensions` of the Store
  package only. They are looked at with the packages, before anything is
  deleted or built: an extension without a notice file stops the build, so does
  a file that belongs to no extension that was passed (the Card Check
  Assistant has none: its notices are in `THIRD-PARTY-NOTICES.txt`) and so does
  a file that is empty, too large, not UTF-8 text or badly named.

### Key Design Rule

**One-attempt rule**: Card-state-changing operations (write, authenticate,
format) must **not** auto-retry internally. The caller (task orchestrator) owns
retry logic. This prevents partial-state corruption when a card is removed
mid-operation.

Normalized error codes used across the stack: `AuthFailure`, `PermissionDenied`,
`ProtocolConstraint`, `TransportError`, `Unknown`. A task command adds
`KeyUnavailable`: a key slot is bound to a secure key provider and the key
could not be obtained, so the command made no card call. The execution service
does not route it like `AuthFailure`: a vault outage must not start the
fallback branches that a project wrote for a card that refused a key. A Check
UID task that takes its UID from a variable adds `CardNotExpected`: the card
is not the one the caller of the run expects, and a run that ends with it has
failed.

### Settings & Persistence

- **Settings**: XML-serialized `settings.xml` in `%LocalAppData%\RFiDGear\`.
  A save writes a file of its own in the same folder and moves it over the old
  one in one step (`File.Move(..., overwrite: true)`; `File.Replace` was tried
  and rejected: it removes the file name for a moment, and a reader that finds
  no file takes it for a first start and writes the default settings). The
  reader opens with `FileShare.Delete` and looks again a few times, because the
  file cannot be opened for the moment of the move; saves do not overlap in the
  process (a static lock). The file of its own ends in `.saving`, never `.tmp`:
  loading a project deletes every `*.tmp` of that folder
  (`ProjectManager.CleanTemporaryFiles`), also one that is not yet moved.
- **Runtime defaults**: `runtime-defaults.json` — reader selection, language,
  COM ports, MIFARE default keys, auto-update behavior.
- **Project files**: Task definitions stored as versioned XML. A project is
  written straight into its archive (`DatabaseReaderWriter.WriteDatabase`);
  no plain copy of it, with its typed keys, stays in `%LocalAppData%`.

### Logging

Serilog with rolling file sink; logs written to `%LocalAppData%\RFiDGear\log\`,
30-day retention. Route all errors through Serilog — do **not** use Windows
EventLog (removed in commit 71ffab2).

### Extension/Plugin System

MEF enables extensions. `RFiDGear.Extensions.DesfirePluginSample` is the
reference plugin project. Extensions export ViewModels and task implementations
using the same `[ExportViewModel]` / MEF attributes as the host.

The extension contract is split in two assemblies. An extension references
only these, never `RFiDGear.exe`:

- `RFiDGear.Contracts` is the host service API (`IRFiDGearExtensionHost` and
  the project, execution, reader and culture services). It has no MEF
  dependency.
- `RFiDGear.ExtensionSdk` is the MEF-facing ABI: `[UiExtension]`,
  `HostPlacement`, `IUIExtension`, `IUIExtensionDetails`,
  `[SecureKeyProvider]`. It is versioned on its own (see its README).
  `RFiDGear.exe` forwards the old locations of the UI types so already-built
  extensions keep working.

Both public surfaces are frozen by approved snapshots under
`RFiDGear.Tests/ApiSurface/`; a change fails the test and is accepted by
regenerating the snapshot (`RFIDGEAR_UPDATE_API_SNAPSHOT=1`). Extensions are
discovered once at start-up from `%ProgramData%\RFiDGear\Extensions` and from
the user's own folder of installed packages (below), so adding one needs an app
restart.

An extension is released on its own and ships an update as a **package**
(`.rfext`, a zip with an `extension.json` of the id, the version, the oldest
RFiDGear and the SHA-256 of each file), which a person installs with File >
"Install extension update..." for their own user: no administrator and no
folder to browse to, because `%ProgramData%\RFiDGear\Extensions` is not
writable for a normal user and a loaded DLL is locked.
`Infrastructure/ExtensionPackages` has the reader (limits, flat plain names of
dlls and pdbs, none of the host's assemblies, exactly the listed files, every
hash), the installer (stage, check the file version, ask, then one rename to
`%LocalAppData%\RFiDGear\InstalledExtensions\<id>\<version>`, never over an
existing folder) and the selector: `MefHelper` loads each extension **once**,
the higher file version of the machine-wide and the user's copy (the
machine-wide one when equal), and the resolver asks `FindExtensionAssembly` so
the older copy is not loaded by name. Every build of an extension makes a
package in `bin\package` of its project (`PackExtension.targets` in
`RFiDGear.Extensions`; `-p:PackExtension=false` turns it off; a configuration
other than Release adds its name to the file); nothing in a package is
executed. The hash is integrity, not authenticity: the signer and
whether Windows finds the signature valid are shown (`WinVerifyTrust`), not
enforced. See `DEVELOPER_NOTES.md` ("Shipping an extension update as
a package"). An extension shows its own version in its UI (the Card Check
Assistant reads it from its file version, set once in `CardCheckVersion.props`).

File > "Uninstall extension..." (`ExtensionUninstallView`,
`ExtensionUninstallViewModel`; hidden with the install entry in the Store
edition) removes what a person installed from a package, for their own user.
It deletes **nothing** while the program runs, because a loaded extension has
its files open: `ExtensionPackageInstaller.Uninstall(id)` writes a `.removed`
mark into every version folder of `InstalledExtensions\<id>`, the selector
skips marked folders at once, and `Tidy` (before MEF loads anything) deletes
the marked folders, the mark last, so a file that is still open keeps the mark
and is tried again at the next start; a marked folder never counts as a version
to keep. The id must be the plain name of a folder that starts with
`RFiDGear.Extensions` (no path, nothing outside the user's root), and a link
(junction, symbolic link) is never followed: not marked, and a marked folder
that is one is left alone. Some folders marked and some not is `Partly`: the
window says so and shows what is left. The machine-
wide folder is not ours to write in and is not listed; a copy there is used
again after the restart (the row says so). An extension's own settings outside
its version folder stay. The window asks first, never repeats, and the main
window offers the restart notice (the one of the language change) when
something was marked. A version that was uninstalled cannot be installed again
before the restart (its folder is still there: `AlreadyInstalled`).

An application extension (`HostPlacement.Application`) implements
`IApplicationUIExtension` from the SDK. RFiDGear creates the exported class on
the first click on its Extensions menu entry, never at start-up, and calls
`CreateContent(IRFiDGearExtensionHost host)` every time it is opened; the
service arrives as that argument because it does not exist yet when MEF
composes. It is deliberately not a MEF export. `ApplicationExtensionLauncher`
disposes the content when the window closes. An extension that sets `Uri`
still opens that page in a frame as before, without creating its class.
`RFiDGear.Extensions.CardCheckAssistant` is the first one and the reference
for the pattern (see its README).

A broken extension never stops the others or the application. `MefHelper`
probes each DLL (parts, export metadata, imports) before adding it to the
container, logs a failure with Serilog and skips that file. If the extensions
that passed still break the export queries, it rebuilds the container from the
host alone. `MefHelper.LastLoadResults` records the outcome per file.

A secure key provider (`ISecureKeyProvider` in `RFiDGear.Contracts`, exported
with `[SecureKeyProvider]` from the SDK) hands out card keys that a project
names by reference instead of containing them. `SecureKeyRegistry`
(`Services/SecureKeys`) is the only way to call one: it creates the providers
once, runs each call on a worker thread under a time limit, turns anything a
provider does wrong into a failed answer, logs only the type of a provider's
exception (never its message), and disposes a key that arrives late. A
resolved key lives only in a `SecureKeyLease` on the stack of the card
operation: never put one in a property or a static, and never log it.
RFiDGear brings one provider of its own, `windows-credential-manager`
(`WindowsCredentialKeyProvider`), which reads a key from a generic credential
below the prefix `RFiDGear/key/`; the registry holds it as a built-in, so no
extension can take its id. See `DEVELOPER_NOTES.md` for the format.

A task stores which slots are bound as `KeyBindings` (one entry per slot:
slot id, provider id, opaque reference; `SecureKeySlots` has the ids). The
embedded key of a bound slot is not written to the project, and a bound slot
never uses its embedded key, even when its binding is broken. A DESFire command
asks for all its keys first (`AcquireKeysAsync`, which uses `KeyAcquisition`):
an embedded key is read from the property, the key of a bound slot comes from
its provider through the ambient `KeyResolutionScope`, which the execution
service opens for each task attempt (a button of a task dialog finds the
default of the application). Whatever fails ends the command with
`ERROR.KeyUnavailable` and no card call. In a new command, do not read the key
properties on the way to the card; acquire the keys first, and do not log,
store or return the `AcquiredKeys`.

A key of a MIFARE SAM AV3 is a third source for a slot: the binding names the
provider id `sam` and a reference `entry:version` (`SamKeyReference`, entries 1
to 127). It is no key and has no bytes, so `SamKeyProvider` (built in, which
reserves the id and gets it listed) answers `Unsupported` to everything, and
`KeyAcquisition` never asks the registry for it. A command that does not know
the SAM gets `SamKeyPolicy.Refuse`, the default, and ends with
`ERROR.KeyUnavailable` and no card call, whatever the kind of task, when it
uses that slot (a slot that a command does not use is not asked for, from a
provider or from the SAM). A command
that can use one passes `AllOrNothing` and reads `AcquiredKeys.SamKey(slot)`;
all its slots must be keys of the SAM, because the SAM builds the cryptogram of
a key change from the old key and the new one. `AcquiredKeys.Hex` throws for
such a slot. The key manager lists the SAM only for the slots in
`SamKeySlots.Offered`: the keys of the authentication and of the key changes
of the PICC and of an application, which four commands use.

An extension can add a kind of task to the project (`IExtensionTask` in
`RFiDGear.Contracts`, exported with `[ExtensionTask("id", "Display name")]` from
the SDK; the rules are in the SDK's README). `ExtensionTaskRegistry`
(`Services/ExtensionTasks`) is modelled on `SecureKeyRegistry`: it finds the
kinds once (an invalid or shared id, unreadable metadata and a task that cannot
be created are ignored with a log entry), runs every call on a worker thread
under a time limit (5 s to check the settings or make default ones, 2 minutes
to run) and turns anything a task does wrong into an answer (`Unknown`, with
`ExtensionFailed`, `Timeout`, `NoResult` or `Cancelled` as the detail), logging
only the type of an exception. `MefHelper` probes the task exports with the
provider exports, so a task export that breaks costs the host nothing.
`ExtensionTaskViewModel` is the **only** new kind of element in a project file,
however many kinds extensions bring: `KindId`, `Payload` (a text that only the
extension reads; line breaks are kept as line feeds because XML does not keep a
carriage return, and a text XML cannot keep is refused by the setter),
`SelectedTaskDescription` and the index and condition fields of every task. It
reads no extension: a project from a PC with another extension loads, is
written back unchanged and has the same revision. What a run writes
(`CurrentTaskErrorLevel`, `ExecutionState`, `IsTaskCompletedSuccessfully`,
`AttemptResults`, `Args`) is `XmlIgnore`d, so the revision of a project does not
change with a run. `ExtensionTaskStatus` holds
only names of `ERROR` (a test pins it), so `ERROR` did not change.

The loop runs such a task (`TaskExecutionService.HandleExtensionTaskAsync`,
one more case of the type switch): the settings and the card of the run go to
the kind through the registry, under the condition of the task like any other
(`SelectedExecuteConditionTaskIndex` / `ErrorLevel`). The conditional visit is
one helper, `RunConditionalTaskAsync`, which the DESFire, Classic and Ultralight
handlers share with the new one (they were three copies). A kind that is not
installed ends `ProtocolConstraint` (`ExtensionMissing`); the answer of a task
is the `ERROR` of the same name, and `IsTaskCompletedSuccessfully` is true only
for `NoError`. The context of a run (`ExtensionTaskRunContext`) has the payload,
the index, the UID of the card of the run, `PlaceholderValues` (`RunContext.
ValuesFor`: the variables of the run are named with their `$`, `{{Task.Result}}`
is the result of the task before) and `OpenCardSessionAsync`, which asks
`TaskExecutionService.RunCardSessions` (set by the main window from the host's
`OpenCardSessionForRunAsync`: no gate, no slot, the run holds them, and only the
card with the UID of the run); a session that a task leaves open is closed when
the task ends. In a result of a run, in the bridge as well, the kind of such a
task is named `ext:<KindId>` (`TaskOutcomeMapper`). The registry is created once
in `TaskServiceInitializer` and given to the service.

The user adds such a task from Edit > Create task > "Extension tasks" (one
entry for each kind, `MainWindowViewModel.ExtensionTaskMenu` /
`CreateExtensionTaskCommand`; the menu is hidden when no extension adds one;
a display name `Group: Name` is listed as `Name` below a submenu `Group` by
`ExtensionTaskMenuBuilder`, nothing else shows it split)
and changes one with Add / Edit (`OnNewGetAddEditCommand` has a case for
`ExtensionTaskViewModel`). `ExtensionTaskDialogViewModel` (window
`ExtensionTaskView`, template in `App.xaml`) edits a **copy** (`Draft`, whose
`AvailableTasks` leave out the original so its own index is no duplicate):
the settings come from the editor of the kind (`IExtensionTaskEditorSource`,
SDK: made on the UI thread by `ExtensionTaskRegistry.CreateEditor`) or from a
text box, `PrepareAsync` makes them a payload (something a project can keep,
and what `Validate` of the kind accepts) and shows what is wrong in the
dialog, and only then `TaskDialogFactory.CreateExtensionTaskDialog` checks the
indexes as for every other task and replaces the original by the copy under
the edit gate of the task list. A kind that is not installed is edited as text
and kept. The list of tasks shows the id of the kind (`ResourceLoader`
converts `ext:<id>`). The row context menu of "Create task" does not list the
kinds.

An extension that needs more than the contract (services, a database driver,
a PDF engine) keeps that code in a support library named
`RFiDGear.ExtensionLibraries.<Name>`; the first is
`RFiDGear.ExtensionLibraries.CardCheck`. **The name must never start with
`RFiDGear.Extensions`, in any letter case.** `MefHelper` scans the extensions
folder for `RFiDGear.Extensions*.dll` and hands every match to MEF, so a library
called `RFiDGear.ExtensionsNative.*` or `RFiDGear.ExtensionSupport.*` would be
loaded as an extension at every start-up. A support library is plain `net10.0`
(no WPF), references no other RFiDGear project, compiles against host-owned
packages (Serilog, GemBox.Pdf) without shipping a copy of them, and sits flat
next to the extension that uses it: .NET finds it there, the host needs no
change for that. `CardCheckCoreBoundaryTests` pin the rules, including the
name, against the host's own scan.

What such a library needs beside it that the host does not have is the
extension's **payload**: for `CardCheck` the SQL driver, the real
`System.Data.SqlClient.dll` and the `sni.dll` of the platform. The library names
the files (`SqlDriverPayload.targets`, target `GetSqlDriverPayload`), the
extension build copies them into its output folder and lists them as
`ExtensionPayloadFile` items, and from there the deploy step and the package
(`.rfext`) take them along. A new payload file goes through the same three
places, and `SqlDriverPayloadTests` load it in a process
of its own, because the test project's own `deps.json` hides a missing file.

### Card access for extensions (NDEF)

`IRFiDGearExtensionHost.CardAccess` (`ICardAccessHost`, in the contract
assembly) lets an extension that reads and writes NFC Forum tags work on the
card that is on the reader. It is a default member of the interface that
answers `ReaderNotSupported`, so a host written before it still compiles. There
is **no raw APDU**: the host builds every frame from typed calls, so the
allowlist is structural (`Infrastructure/ExtensionHost/CardTagSessions.cs`).

- `OpenSessionAsync` gives an `ICardSession`, a Type 4 tag
  (`IType4TagSession`: select the NDEF application by its DF name, select a
  file by id, READ BINARY, UPDATE BINARY; class byte 00, chunks up to 240
  bytes, the order is enforced, the capability container E103 is never
  written, reserved file ids are refused) or a Type 2 tag (`IType2TagSession`:
  read pages where a read gives the pages themselves, write one user page of a
  chip whose layout is known, with one read-back; the decision is
  `UltralightWritePolicy` without the opt-in, so page 3 and every lock,
  configuration and password page are refused). No authentication, no key, no
  native command, no format: cards are prepared with the tasks of RFiDGear.
- A session holds the reader exclusively: the `ReaderAccessGate` first (as a
  scan does) and the slot `TryBeginCardOperation` of the
  `ExtensionOperationCoordinator` second, which checks `ExecutionBlocked`
  after the slot is taken, so a Store trial that has ended answers `Blocked`
  like a run. Both go back once when the session is disposed; a frame that is
  on the wire finishes first, and calls never overlap. The quick check and
  similar commands of the window use the reader without the gate and say so
  only with `IsReaderBusy`: a session is refused while it is set and sets it
  while it is open (as the SAM setup does). **The license gate counts a card
  operation as work that must not be interrupted** (`IsCardWorkInProgress`),
  so the dialog of an ended trial, whose button closes the program, waits for
  a session as it waits for a run.
- **One attempt:** a call sends at most one frame (a Type 2 write adds one
  read-back) and never repeats it. `CardIoResult` says what happened
  (`CardStatus` with the status word, `TransportError`, or a refusal that sent
  nothing). The log holds the type of an exception of a link, never its text.
- `CardAccessHostImpl.OpenForRunAsync(uid)` is for a task inside a run: the run
  holds the execution slot and the reader, so it takes neither, and the card
  must be the one the run reads (another UID is `UidMismatch`).
- The reader side is the internal `ICardLinkProvider` (`ICardLink`,
  `IType4Link`, `IType2Link`), set with `HeadlessExtensionHost.UseCardLinkProvider`.
  The application sets `ReaderDeviceCardLinkProvider`, which asks the reader in
  use (`ReaderDevice.OpenCardLinkAsync`, `ReaderNotSupported` by default). **The
  TWN4 implements it** (`ElatecNetProvider.CardLink.cs`): the link holds the
  COM-port lock for the whole session (a reader that is in use answers `Busy`,
  and nothing is waited for), searches once, and carries a tag that talks
  ISO 14443-4 (SAK bit 5) through `ISO14443_4_Tdx` and a tag with 4-byte pages
  through the page engine of the Ultralight task (`RunUltralightUnderLockAsync`,
  which tells the chip again before each call and refuses another chip than the
  one identified). **The PC/SC provider implements it for ISO 14443-4 cards**
  (`LibLogicalAccessProvider.CardLink.cs`, M2c): it holds `pcscSessionGate`,
  connects afresh, tells the kind of card from the ATR (`PcscCardAtr`), forces
  the card type `DESFireEV1` for an ISO-DEP card (the library does not know the
  generic ATR and throws "Wrong Class" otherwise; the old type is put back) and
  carries the frames through the data transport of LibLogicalAccess, which keeps
  every status word. The OMNIKEY 5422CL is a **known problem** that the link
  does not work around: it answers `6E00` to a command after a non-read
  command, **and the command may have been carried out**, and is unreliable
  with a DESFire card beyond that (`DEVELOPER_NOTES.md`). The link sends
  exactly the frames of the extension and none of its own (a READ BINARY
  "spacer" between two frames was removed on 2026-12-23: it broke the SCL3711
  and did not make the 5422CL reliable); a reader that needs a frame of its
  own is a reader to avoid. **The operations of the provider itself connect a
  DESFire card that has the generic ATR `3B 81 80 01 80 80` in EV1 mode**
  (`PcscCardTypeSelector`, `MatchCardTypeToTheCard` after the wait for the
  card and before the connect, in `tryInitReader` and in the fresh connect of a
  page operation): the library cannot name that ATR (a DESFire EV3 on the
  OMNIKEY 5422CL), its connect throws "Wrong Class" and every DESFire task on
  that reader failed. Only that one ATR is matched, so another ISO-DEP card
  keeps what the library makes of it. The library makes the chip when it sees
  the card, so after it set the type the provider waits for the card a second
  time (it is there: the wait ends at once) and gets a `DESFireEV1` chip;
  otherwise the chip stays the generic `DESFire` chip, which knows no AES and
  no ISO ID. **The type is given back before the reader waits for the next
  card** (`ReleaseForcedCardType`, also at the start
  of a card session): the library makes the chip of a card when it sees it,
  from the type of the unit at that moment, so a type left from a DESFire card
  would make a DESFire chip of a Classic card or a tag.
  **It carries a tag of ISO 14443-A part 3 too** (M2d,
  `PcscType2.cs`): a card that the card name in its ATR calls a Classic
  (`PcscCardAtr.IsMifareClassicFamily`) is never connected or read, because a
  refused read halts it (`CardNotSupported`); any other tag is connected with
  the type the library finds (it needs none), and **its chip is found by
  reading** (`PcscType2Probe`): no PC/SC reader passes GET_VERSION on and the
  library names an NTAG only on some readers, so the tag has as many pages as
  the first start page that `FF B0 00 <page> 10` cannot read (bisection,
  reads only), and that number is looked up in `UltralightMemoryMap`. A
  capability container that claims more than the layout holds, a reader that
  wraps at the end instead of refusing, and a number that no chip has leave
  the tag unidentified (read, never written). **20 and 41 pages are two chips
  each** (MF0UL11 or NTAG210, MF0UL21 or NTAG212: the same layout by the data
  sheets, which the Elatec path does not rely on because the NTAGs are
  unconfirmed there) and the name says so. A tag that hides pages (a read
  protection) shows fewer, never more. `PcscType2Link` reads with `FF B0`
  (four pages on the OMNIKEY, one on the SCL3711) and writes one page with
  `FF D6`; the host reads every write back. **The OMNIKEY 5x21-CL is a known
  problem with such a tag** (not worked around): it refuses the first read
  after every connect with `6400`, so the probe ends `CardNotSupported`
  (`DEVELOPER_NOTES.md`). The tests use scripted and simulated links and
  readers (`RFiDGear.Tests/CardAccess`).

### UI Structure

Views are organized under `Views/` by task category: `CommonTask/`,
`GenericChipTask/`, `MifareClassicTask/`, `MifareDesfireTask/`,
`MifareUltralightTask/`. Dialog flows use the **MVVM Dialogs** library for
message boxes and file pickers.

The program is per-monitor DPI aware, version 2: `Properties/app.manifest`
declares `PerMonitorV2,PerMonitor` (without it a WPF program is system aware
and Windows scales it up on every monitor but the main one). A test reads the
manifest inside the built exe. There is no Windows Forms, so nothing else
needs to follow a DPI change.

Every box in which a card key is typed is wrapped by `KeySlotEditor`
(`Views/KeySlotEditor.xaml`), which shows that a slot names its key by a
reference to a secure key provider instead of holding it: the box is greyed and
shows the reference in the place of the key (the editor swaps the binding of the
box's `Text` and puts it back; the box keeps filling its cell, so it keeps its
height). The choice is made in the key manager
(`KeyManagerView`, `KeyManagerViewModel`), which the `KeyManagerButton` at the
bottom of each section of keys opens. The decisions are in
`KeySlotEditorState`, which the editor and the manager both show; the task view
models implement `IKeySlotHost`. A new key box needs the wrapper, a slot id, a
name for the slot and a `KeyManagerButton` in its section (see
`DEVELOPER_NOTES.md`). The key manager lists the stored keys to choose from
and creates a new key in a group of its own (never under a name in use, and
never while the list cannot be read); the key is entered in a `KeyEntryBox`
(hidden unless "Show key" is ticked, limited to its digits, green or red) that
is cleared after a key was tried; no property of its view models holds a key.

File > "Key manager..." (`StoredKeysView`, `StoredKeysViewModel`) needs no
project: it lists the keys under `RFiDGear/key/` by name only
(`ICredentialStore.Enumerate`, `WindowsCredentialKeyProvider.List`; no secret is
read to show a list, and the ones the vault hands out with it are erased),
stores a key through `KeyStorage.Store` and removes one, asking before it
replaces or removes a key, and storing nothing while the list cannot be read.

The button "Move keys of a project..." of the key manager (`KeyMigration`,
`KeyMigrationFlow`) moves the typed keys of an existing project into the
Credential Manager and writes a new project; the old one is only read. The
button closes the manager (the steps of the move are windows of the main
window), `MainWindowViewModel.OpenKeyManagerCommand` runs the flow and shows the
manager again (`IStoredKeysLauncher.Show` says why it was closed). The move
runs on a `ProjectManager` of its own because creating a `DatabaseReaderWriter`
deletes files in the root of its project manager. A task that has typed keys
implements `IKeyMigrationHost` as well (see `DEVELOPER_NOTES.md`).

### Help

F1 and Help > Help open a compiled help (CHM) per language, `RFiDGear_de.chm`
or `RFiDGear_en.chm` next to `RFiDGear.exe`, chosen by `DefaultLanguage`
(`HelpFile`, any letter case; anything but German is English). It must be
started with the shell (`UseShellExecute = true`): a process that is no shell
cannot open a document, and the old code failed that way unseen. The window is
recognised by its title (`Title=` of the `.hhp`, `RFiDGear Hilfe` / `RFiDGear
Help`), not by "any window that says Help".

The sources are `docs/chm_de` and `docs/chm_en`: HTML pages with the same file
names in both, a table of contents (`Table of Contents.hhc`) and an index
(`.hhk`) each, one `help.css`, no screenshots. Everything is ASCII with
entities (`&auml;`), because the contents and the index are read in the code
page of the project language. The compiled files are committed beside the
sources; `RFiDGear.csproj` copies them to the output, and the WiX harvest of
that folder carries them into every MSI (no installer file names them).

`docs/Build-Help.ps1` compiles both with `hhc.exe` of HTML Help Workshop (the
compiler behind `hhw.exe`; its exit code 1 means success and 0 failure, and the
script also fails on any `HHCxxxx` error or warning). Run it after a change of a
page and commit the `.chm` with it; `-Check` compiles a copy and leaves the
repository alone. Nothing in a normal build needs HTML Help Workshop (the tests
build the host), which is why the compiled files are committed. `HelpFilesTests`
pin the rules: every listed file exists, German and English have the same pages,
every page is in the table of contents, links resolve, sources are ASCII, the
window title is the one the program looks for, and the csproj copies both files.
A page of the old help of another product ("Event Messenger") must not
come back.

### Third-party notices

`RFiDGear/Licenses` (copied next to `RFiDGear.exe`, so it is in both installers
and in the Store package) holds `THIRD-PARTY-NOTICES.txt`, the long license
texts and, in `components`, the notice files of the packages, unchanged.
`docs/Update-ThirdPartyNotices.ps1` copies and checks them (the Store build
runs its check against its own publish before it packs), and
`ThirdPartyNoticesTests` fails when a package of the build is not named with
its version, so a new or updated package needs a look at its license. The
repository ignores `*.txt`: `.gitignore` has an exception for this folder,
and a test asks git. LibLogicalAccess (wrapper and natives) is LGPL 3.0 and
stays separate dlls (the wrapper's repository ships an LGPL 2.1 text, of which
the folder keeps a copy). One dll of its native package is rebuilt from a fork
with two fixes (`ThirdParty/LibLogicalAccess`, its README says why and how;
`nuget.config` takes that package from the repository, the version is
`3.7.0.3-rfidgear.2` and has to stay above 3.7.0.2). An extension package
(`.rfext`) cannot carry license texts, so the notices of what an extension
brings (the SQL driver of the Card Check Assistant) ship with the program, in
both editions, and say what they are used for; the notices of a private
extension go into the Store package only, with `-ExtensionNotice`. GemBox.Pdf
is a commercial component in its free mode (`DEVELOPER_NOTES.md` says what is
open).

Code that was taken over from an example, a snippet or another project is
listed in section 10 of `THIRD-PARTY-NOTICES.txt` with what is known of its
terms. Do not put code into the repository from a source that has no license.
The first extension system (2018) came from the sample of a blog post whose
header said "All rights reserved" and which had no license, and a method of
the dialog behavior from a Stack Overflow answer (CC BY-SA). `MefHelper`,
`ViewModelLocator`, the small contract types (`ExportViewModel`,
`IViewModelMetadata`, `UiExtensionAttribute`, `IUIExtension`,
`IUIExtensionDetails`) and that method were written anew after the Store
edition 2.2.0, which still has the old files. Only the names of the public
members are left, because extensions that were built earlier and the MEF
metadata depend on them (issue 480). The CRC part of `ByteArray.cs` and the
dialog library are named in section 10 and were not changed.

## Key Dependencies

| Package | Purpose |
|---|---|
| CommunityToolkit.Mvvm 8.4 | ObservableObject, RelayCommand |
| Elatec.NET 0.7.0 | Elatec TWN4 reader SDK |
| LibLogicalAccessNetCE 3.7.0 | PC/SC reader provider |
| GemBox.Pdf 2025.x | PDF form population for reports |
| Serilog 4.3 | Structured logging |
| Portable.BouncyCastle 1.9 | Cryptography (MIFARE key derivation) |
| Newtonsoft.Json 13.0.4 | JSON serialization |
| Microsoft.Extensions.* 10.x | Logging abstractions, options |
