---
title: RFiDGear hardware tests
---

These tests run against a real reader and real cards. They are not part of
the normal test run (`RFiDGear.Tests`) and not part of CI. The solution
compiles them. The reader-scan tests open a reader only if the settings file
asks for it, and so do the secure-key cases (they change keys on the card, see
`SECURE-KEYS.md`); the older DESFire workflow tests do not wait to be asked (see
the end).

**A case that needs a SAM, not a card:**

`SamDetectionTests` needs `readerScan` and a MIFARE SAM AV3 in a PC/SC reader.
It looks for the SAM through LibLogicalAccess and reads its version. It does not
depend on `readerKind`, it authenticates nothing and it writes nothing, and it
is skipped when no SAM is found. `SamKeyEntryTests` also needs `cardWrites`: it
writes a test key into a blank key entry 120 (AES-128) and one into a blank
entry 121 (DES native) of an activated SAM with the factory master key and
reads each entry back (once: an enabled entry is never overwritten).
`SamPiccRelayTests` needs `readerScan` and a reader pair with a SAM in the
contact slot and a DESFire card on the contactless slot: it authenticates the
card through the SAM with a blank key entry, and writes nothing.
`Twn4SamRelayTests` does the same on an Elatec TWN4 of hardware revision G
with the SAM in one of its two sockets and the card on its antenna (it skips
when `readerKind` asks for PC/SC only, and it needs `cardWrites` as well). Both
cases use key entry 127 of the SAM once: use a SAM that you can spare and keep
that entry blank, because an entry with a usage counter would count the use.
`SAM-PICC.md`
is the checklist for the task commands that use a key of the SAM: they change
the keys of a card, so it is for you to run.
`SAM-AV3.md` has the cases and the
checklist for the setup window.

**The settings file:**

`hil.settings.json` sits in the folder of the solution, next to
`Run-HilTests.bat`. It is not in git. The tests look for it in the folder of
the test assembly and in every folder above it, so it is found from the build
folder, from Visual Studio and from `dotnet test`. It has five settings:

```json
{
  "readerScan": true,
  "interactive": false,
  "secureKeys": false,
  "cardWrites": false,
  "readerKind": "auto"
}
```

- `readerScan`: the reader-scan tests may open the reader. This switches on
  the four cases that need no help.
- `interactive`: also run the three cases that ask you to move cards. It has no
  effect while `readerScan` is false.
- `secureKeys`: also run the secure-key cases (`SecureKeyWorkflowTests`). They
  change the key of the test application `0x5F5F01` on the card and put test
  credentials into the Windows Credential Manager for a moment. It does not
  depend on `readerScan`. `SECURE-KEYS.md` has the cases, the checklist for the
  ones that need a person, and how to clean up after an interrupted run.
- `cardWrites`: also run the cases that write to the card
  (`UltralightWorkflowTests`, `ClassicWorkflowTests`): on a chip of the
  Ultralight family they write one page of the user memory and put it back, and
  they try a write to a protected page that must be refused; on a MIFARE
  Classic card as it left the factory they write a block, a sector and an
  application through a MAD and put everything back. It has no effect while
  `readerScan` is false. `ULTRALIGHT.md` and `CLASSIC.md` have the cases and
  the checklists. `NfcCardAccessWorkflowTests` (`NFC.md`) also needs
  `cardWrites` for its two cases that write one user page of a Type 2 tag, or
  the NDEF file of a Type 4 tag, and put the bytes back.
- `cardFormat`: also run the case that **erases** a card
  (`DesfireIsoNamesHardwareTests`, `NFC.md`): it formats the DESFire card on a
  PC/SC reader, every application and file, and builds an NFC Forum Type 4 tag
  on it. It needs `readerScan` and `cardWrites` too, and the card must be one
  that you can spare. `cardWrites` alone never erases anything.
- `readerKind`: `"auto"` (the default), `"elatec"` or `"pcsc"`. Which reader the
  tests use. With `"auto"` an Elatec TWN4 is tried first and a PC/SC reader
  after it, which means that a machine with both always used the Elatec reader.
  Set it to run the cases with the other one. It is text, not true or false.
- The file may hold `//` comment lines and trailing commas. A setting that is
  left out is off. A file that cannot be read, with a setting that does not
  exist, one that is not `true` or `false` or one that is set twice, asks for
  nothing, and the skipped tests say what is wrong: a mistake must not switch a
  test on.
- Without the file every reader-scan test is reported as skipped, with the
  reason, and the reader is not touched. A checkout that never ran the runner
  has no file, so it cannot open your reader by accident.
- `Run-HilTests.bat` creates the file from `hil.settings.sample.json` when it
  is missing, and never changes an existing one. It finds the same file as the
  tests (the nearest one) and shows its path, so a nearer file in
  `RFiDGear.HIL.Tests` that overrides the one in the solution folder is not a
  surprise.

**Running them with the runner (the usual way):**

`Run-HilTests.bat` builds the project, runs all hardware tests and writes the
report to `TestResults\HIL\hil-<time>.trx`. It shows the settings it found. Put
a card on the reader first, and close every program that uses the reader. For
the cases that ask you to move cards set `"interactive": true` in
`hil.settings.json`, or start `Run-HilTests.bat -Interactive` (a shortcut with
that argument works too): it turns them on for that run only, and the file
decides every other run. The reader-scan tests have to be on in the file either
way. The runner tells the tests about the switch through a variable of its own
process, which ends with it: there is nothing to set by hand. Have a second
card and a non-MIFARE HF card ready. `-DryRun` shows what would run and touches
nothing, not even the settings file.

**Running the reader-scan tests by hand:**

Close every program that uses the reader first, including a second RFiDGear
window: a COM port can be open once. Put a card on the reader and leave it
there. The settings file has to exist and ask for the tests. Then, in
PowerShell, from the folder of the solution:

```powershell
dotnet test RFiDGear.HIL.Tests `
  --filter "FullyQualifiedName~ReaderScanTests" --blame-hang-timeout 5m
```

- The order is fixed: the four cases that do not move cards run first, with
  the card that was on the reader when you started. The three cases that ask
  you to move cards run last, and each of them asks for the card it needs.
- The cases that ask you to move cards show a window that stays on top. Put
  ONE card on the reader and keep every other card away from it, also the ones
  lying near it: the reader sees a few centimetres around the antenna.
- Where the reader can see the step, the test **watches** it: it scans again and
  again, and goes on by itself when it sees the card (or the empty reader, or
  the different card) that the window asked for. Nobody has to click when the
  step is done. Each step has 60 seconds, and Cancel ends the test.
- One step cannot be watched: the HF card that is not a MIFARE card is not
  listed, so the reader cannot show that it is there. That window is a message
  box: click OK when the card lies on the reader.
- A scan that has started cannot be limited from outside. If a run hangs,
  `--blame-hang-timeout` ends it.
- The log of the run is `%LOCALAPPDATA%\RFiDGear\log\hil-log-<date>.txt`.

**The reader:**

Which kind is used is the setting `readerKind` (see above); with `"auto"` the
first one that is found, an Elatec TWN4 before a PC/SC reader.
An Elatec TWN4 is found by the reader itself, with or without a card on it.
A PC/SC reader is found only with a card on it, because RFiDGear cannot tell
a PC/SC reader without a card from no reader: with one, put the card on the
reader before you start. With a PC/SC reader a card that cannot be read, and a
reader that was unplugged, are reported like a missing card (the contract of
`IReaderHost.ScanAsync` says so).

**The cases:**

Each case is a few lines in `ReaderScenarios.cs`. `RFiDGear.Tests` compiles
that file too and runs the same steps against a scripted reader
(`HilScenarioSelfCheckTests`), so the assertions are checked before they reach
the hardware.

- **AScan_AlwaysAnswers**: a scan answers Ready or NoReader, becomes the
  current picture, and lists the primary credential first. With an Elatec
  reader, with or without a card.
- **ACardOnTheReader_IsReportedWithItsUidAndType**: a card is on the reader
  from the start. The UID is upper-case hex, the type has a code and a name,
  and the first picture of the host raises `ReaderStateChanged` once.
- **ASecondScanOfTheSameCard_RaisesNoEvent**: a card is on the reader from
  the start and is not moved. The second scan gives the same picture and
  raises nothing.
- **AScanDuringARun_IsAnsweredBusy**: a scan while a run is going answers
  Busy, lists no card, changes nothing and raises nothing; a scan after the run
  works. With an Elatec reader, with or without a card.
- **ARemovedCard_IsReportedAsGone** (asks you to move cards): put one card on
  the reader, then take it off. The test watches the reader and notices both.
  Every change of the picture is announced exactly once, and nothing else is.
  If the reader still sees a card, the test says which one (type and UID) after
  60 seconds.
- **AReplacedCard_IsReportedWithItsOwnUid** (asks you to move cards): put one
  card on the reader, then replace it with a different one. The test watches
  the reader and notices the different UID. Every change of the picture is
  announced exactly once: twice if the reader happened to see the empty reader
  between the cards, once if it did not.
- **ACardThatIsNotMifare_DoesNotLeaveTheOldCardBehind** (asks you to move
  cards): put a MIFARE card on the reader (watched), then replace it with an
  HF card that is not a MIFARE card but that your reader can read (for example
  ISO 15693; iCLASS only if your reader reads it) in ONE move, without taking
  the MIFARE card away first (clicked). The MIFARE card must not be reported
  any more. This guards the Elatec fix of the reader scan, which cannot be
  tested without a reader. A pass proves the fix only if the reader detected
  the second card (it usually beeps, or its LED reacts): a card the reader does
  not read gives the same result with the fix and without it.

**The Ultralight / NTAG cases:**

`UltralightWorkflowTests` read and write pages of a chip of the Ultralight
family on a real card: four cases, of which two write to the card and need
`cardWrites`. `ULTRALIGHT.md` says what each does, which chips each reader
gives, and has the checklist for the cards and steps that are not automated.
`HilUltralightScenarioSelfCheckTests` runs the same steps against readers that
hold a chip in memory.

**The MIFARE Classic cases:**

`ClassicWorkflowTests` read and write a MIFARE Classic card as it left the
factory: five cases, of which three write to the card and need `cardWrites`.
`CLASSIC.md` says what each does, what each reader gives, how to put a card back
when the MAD case stopped half way, and has the checklist for the steps that are
not automated (the TWN4 has not been tried on a card at all).
`HilClassicScenarioSelfCheckTests` runs the same steps against a chip in memory.

**The DESFire workflow tests:**

`DesfireWorkflowTests` need a reader with a DESFire card and are not gated by
`hil.settings.json`: they open the reader on every run of this project. They
skip themselves when no reader is found ("No reader detected ..."), and xunit.v3
reports that as a skip, in `dotnet test` and in the report of
`Run-HilTests.ps1`.
(xunit 2, which these tests used before, reported the dynamic skip of the assert
library as a failure whose message starts with `$XunitDynamicSkip$`; the script
still counts such a failure as skipped, for a report of an older build.)

The reader-scan tests are gated differently. Without the settings file, or with
`readerScan` off, they are real skips, decided when the tests are discovered.
With the file asking for them but without a reader, they end like the DESFire
tests (the same message prefix), which the runner counts as skipped too. With a
plain `dotnet test`, run only the reader-scan tests with the filter above, or
leave the DESFire tests out with
`--filter "FullyQualifiedName!~DesfireWorkflowTests"`.
