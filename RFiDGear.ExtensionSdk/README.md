---
title: RFiDGear.ExtensionSdk
---

RFiDGear.ExtensionSdk is the MEF-facing extension ABI: the small set of
types an extension uses to be discovered and placed by RFiDGear. Host services
(project, execution, reader, culture) are a separate assembly,
`RFiDGear.Contracts`. An extension references this SDK and
`RFiDGear.Contracts`, and never `RFiDGear.exe`.

**Types:**

- `UiExtensionAttribute` (`RFiDGear.UI.UIExtensions`): `[UiExtension(Name =
  ..., HostPlacement = ...)]` exports an extension and its metadata.
- `HostPlacement` (`RFiDGear.UI.UIExtensions`): where the host shows it,
  `CardTask = 0` (the default) or `Application = 1`.
- `IUIExtension` (`RFiDGear.UI.UIExtensions.Interfaces`): the export contract,
  a marker interface.
- `IUIExtensionDetails` (`RFiDGear.UI.UIExtensions.Interfaces`): the metadata
  view the host imports as `Lazy<IUIExtension, IUIExtensionDetails>`.
- `IApplicationUIExtension` (`RFiDGear.UI.UIExtensions.Interfaces`): the page
  factory of an application extension. `CreateContent(IRFiDGearExtensionHost
  host)` runs on the UI thread each time the user opens the extension and
  returns a new control for its window. The host disposes that content, and a
  different `IDisposable` data context, once when the window closes.
- `SecureKeyProviderAttribute` (`RFiDGear.ExtensionSdk`):
  `[SecureKeyProvider("id", "Display name")]` exports an `ISecureKeyProvider`
  (from `RFiDGear.Contracts`) with the id a project stores and the name the
  user sees.
- `ISecureKeyProviderMetadata` (`RFiDGear.ExtensionSdk`): the metadata view the
  host imports as `Lazy<ISecureKeyProvider, ISecureKeyProviderMetadata>`.
- `ExtensionTaskAttribute` (`RFiDGear.ExtensionSdk`):
  `[ExtensionTask("id", "Display name")]` exports an `IExtensionTask` (from
  `RFiDGear.Contracts`): a kind of task that the extension adds to the project.
- `IExtensionTaskMetadata` (`RFiDGear.ExtensionSdk`): the metadata view the
  host imports as `Lazy<IExtensionTask, IExtensionTaskMetadata>`.

**Tasks of an extension:**

An extension can add a kind of task to the project. The class implements
`IExtensionTask` and carries `[ExtensionTask("id", "Display name")]`; the host
creates it once at start-up and calls it from worker threads (it has to be
thread-safe and keep no state of a run). The id is stored in project files, so
it is a promise: 1 to 64 of `a-z`, `0-9`, `.`, `_`, `-`; an id that is not
valid, or that two extensions use, is ignored with a log entry. A display name
of the form `Group: Name` (a colon and a space) is listed in the menu of the
host as `Name` below a submenu `Group`, so an extension with several kinds
names them alike (the NFC extension: `NFC: Read NDEF message`); the list of
tasks and the dialog show the whole name.

A task of the project holds the id of the kind and the **payload**, a text that
only the extension reads and writes (the settings of the task; XML or JSON,
whatever suits it). The project keeps the payload as it is, also when the
extension is not installed: a project from another PC loads, writes back
unchanged, and the task ends `ProtocolConstraint` with the detail
`ExtensionMissing` instead of running. The payload may not hold a character
that XML forbids (control characters but tab, line feed and carriage return),
and its line breaks are kept as line feeds, because an XML file does not keep a
carriage return. `Validate` checks the settings without touching a card and
`ExecuteAsync` runs the task with an `IExtensionTaskContext`: its payload, the
UID of the card of the run, the values for `{{Group.Name}}` placeholders
(`PlaceholderResolver.Resolve(payload, context.Placeholders)`) and a card
session bound to the card of the run (`OpenCardSessionAsync`, never another
card). The answer is an `ExtensionTaskResult`: a status (a subset of the
normalized error codes of RFiDGear, so a later task can be made to depend on it
like on any other) and a short detail token (letters, digits and `.`, `_`, `-`,
`:` only, at most 64 characters; the host keeps nothing else). A task that
throws, answers nothing or takes longer than two minutes ends `Unknown`; the
host logs the type of the exception and never its message. Whatever changes a
card is tried once.

A task of an extension runs in the order of the project and under its execute
condition ("run only if task 3 ended without an error") like any task. The
variables of the run, as `PlaceholderValues.Variables` has them, are named with
the `$` of a start-up argument (`$BADGE`). A card session that the task opens
with `OpenCardSessionAsync` is a session on the card of the run and no other;
close it before the task ends (the host closes what is left).

**The editor of a task.** The user adds a task of an extension from the menu
Edit > Create task > Extension tasks (one entry for each kind, by its display
name) and changes one with the usual Add / Edit entry of the context menu or
a double click. The dialog has what every task has (index, description, execute
condition) and the settings of the task. By default the settings are shown as
text. A kind that wants an editor of its own implements
`IExtensionTaskEditorSource` on the same class as `IExtensionTask`:
`CreateEditor(payload)` is called on the **user-interface thread**, each time
the dialog opens, and returns an `IExtensionTaskEditor` with a `View` (a
control that is made for this editor and not shared) and `GetPayload()`, which
is asked when the user confirms. The host then checks the text (it has to be
something a project can keep, and `Validate` has to accept it); what is wrong is
shown in the dialog, which stays open. An editor that throws is not used (the
dialog shows the text) and one that throws in `GetPayload` keeps the dialog
open; only the type of the exception is logged. A task whose extension is not
installed on this PC is edited as text too, and its settings are kept as they
are.

**Secure key providers:**

A provider hands out card keys that a project names by a reference instead of
containing them. DESFire and MIFARE Classic tasks ask providers for the keys of
their bound slots, all of them before the card is touched, each once per task
run. A slot is bound by an entry in the project file (slot, provider id,
reference). In the task dialogs a key box has a button that binds its slot: the
user picks a provider (a drop-down appears when there is more than one) and
types a reference. RFiDGear brings the provider `windows-credential-manager`;
the user can store a key in it from the dialog, and File > "Move keys of a
project..." moves the typed keys of an existing project into it. That tool moves
to the built-in provider only: there is no way for an extension to take part in
it.

A reference is opaque to RFiDGear except for its shape: 1 to 128 of `A-Z`, `a-z`,
`0-9`, `.`, `_`, `:`, `/` and `-`. A binding with another shape fails its task
before any provider is asked, so a reference cannot carry markup or a line
break into a project file or a log. What a reference means is up to the
provider.

A MIFARE Classic task asks for every key its reader call carries, all or none:
a reader may try key B after key A, or use the MAD keys only for some cards,
and the task does not guess which. A key that cannot be obtained stops the
task before the card is touched; the reader is never left to go on with key A
alone. For a Classic key `Algorithm` is `Classic6Byte` (6 bytes), the scope has
neither an application nor a key number, and `Usage` is `Authenticate` for the
keys that open a sector and `ChangeKeyNew` for the keys written into a sector
trailer. The sector is not part of the request: one MAD operation uses a key
for several sectors.

A MIFARE Ultralight or NTAG task asks for the keys its authentication
needs, before the card is touched. The key of an Ultralight C is the slot
`ultralight.c.key`: `Algorithm` is `TripleDes2K` (16 bytes). The password of
an Ultralight EV1 or an NTAG is the slot `ultralight.password`
(`UltralightPassword`, 4 bytes) and its PACK the slot `ultralight.pack`
(`UltralightPack`, 2 bytes). `Usage` is `Authenticate` for all three, and the
scope has neither an application nor a key number. The two algorithms
`UltralightPassword` (5) and `UltralightPack` (6) are new in
`SecureKeyAlgorithm`: the values that existed keep their numbers, and an
extension that was built before does not know them. A provider has to answer
`Unsupported` to an algorithm it does not know; the host checks the length of
every answer and ends the task with `KeyUnavailable` when it does not fit, so
a provider that answers every request with a 16-byte key gets no card call
out of it.

- The id is stored in project files, so it never changes. It has 1 to 64 of
  `a-z`, `0-9`, `.`, `_` and `-`. A provider with another id is ignored with
  a log entry. If two extensions use one id, neither is used, and the ids of
  providers built into RFiDGear cannot be taken over. RFiDGear itself brings
  one, `windows-credential-manager`.
- One instance is created per provider when the host builds its registry, on
  the user-interface thread: the constructor must be quick and must not show
  anything or wait. The host then calls it from worker threads, possibly
  several at once, never with a synchronization context. Be thread-safe.
- Answer with a new `SecureKeyLease` for every call. The host owns it and
  disposes it; it is pinned memory that is zeroed on dispose. Do not keep
  copies. `ToHexString()` makes a string that nobody can zero.
- The same request gives the same key within one run (`RunId`). Rotate keys
  between runs, never in the middle of one.
- Failure is an answer: `SecureKeyResolution.Failed(reason)`. A provider that
  throws counts as `ProviderUnavailable`. The host logs only the type of the
  exception and the id of the provider, never the message, because the
  messages of vault libraries are not under anyone's control. Write your own
  diagnostics, and keep keys out of them.
- Honour the cancellation token. The host stops waiting after 10 seconds (5
  minutes for an `Interactive` request) and disposes a key that arrives late.
  A request with `Interactive = false` must not show a prompt.
- Trust: an extension runs inside RFiDGear with the rights of the user and can
  read whatever the application can. A provider is not a security boundary.
  Install only providers you trust.

**Rules:**

- Versioned on its own. The assembly version is `1.0.0.0` and changes only for
  a breaking change, never with the application version, so an extension
  compiled once keeps binding to it.
- The surface is frozen by a snapshot,
  `RFiDGear.Tests/ApiSurface/RFiDGear.ExtensionSdk.api.approved`. Any change
  fails `ExtensionSdkApiSurfaceTests` and shows up as a one-file diff. To
  accept an intended change set `RFIDGEAR_UPDATE_API_SNAPSHOT=1`, run that
  test once, review the diff and commit it.
- The types used to live in `RFiDGear.exe`, which still forwards them
  (`RFiDGear/Properties/ExtensionSdkTypeForwarders.cs`), so extensions built
  against the old location keep working without being rebuilt. Do not remove a
  forwarder and do not declare these types in the executable again.
  `RFiDGear.Tests/Fixtures/LegacyExtensions` holds prebuilt binaries that
  prove it.
- Nullable annotations are off in this project on purpose: the moved types
  are nullable-oblivious and their public shape must not change.
- `HostPlacement` values are persisted in compiled extensions as numbers.
  Never renumber them.

**For extension authors:**

- Extensions are discovered once, at start-up, from
  `%ProgramData%\RFiDGear\Extensions\RFiDGear.Extensions*.dll`. There is no
  hot loading: adding or removing an extension needs an application restart.
- `RFiDGear.Contracts.dll`, `RFiDGear.ExtensionSdk.dll` and the MEF runtime
  are owned by the host. An extension must not carry private copies of them.
- Do not `[Import]` `IRFiDGearExtensionHost`. The service does not exist yet
  when MEF composes the extensions, so it is not exported, and MEF leaves out
  an extension with an import it cannot satisfy without any error. Take the
  service from the argument of `CreateContent`.
- The exported class is created on the first click, not at start-up, and is
  shared afterwards: keep it stateless and put per-window state in the
  content. A constructor or `CreateContent` that throws is logged and shown to
  the user, and the next click tries again.
- Code an extension needs besides the contract (services, a database driver,
  a PDF engine) goes in a support library named
  `RFiDGear.ExtensionLibraries.<Name>`. The name must never start with
  `RFiDGear.Extensions`, in any letter case: the scan above hands every
  `RFiDGear.Extensions*.dll` to MEF, so `RFiDGear.ExtensionsNative.*` or
  `RFiDGear.ExtensionSupport.*` would be loaded as an extension at every
  start-up. Copy the library next to the extension; .NET finds it there. Keep
  library types out of the members and the constructor of the exported class:
  MEF's checks cannot see a missing library, and the failure then shows up
  when the class is created or used, not when the DLL is probed.
- An extension that only needs a page can keep naming it with `Uri` and
  implement just `IUIExtension`; it opens in a frame as before and its class
  is never created. So do not set `Uri` on an extension that implements
  `IApplicationUIExtension`: the page wins and `CreateContent` is not called.
