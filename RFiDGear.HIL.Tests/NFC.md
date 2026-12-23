---
title: NFC tag access of extensions, hardware cases
---

These cases check the card access of extensions (`ICardAccessHost`, the
contract of NFC milestone M2) on a real reader and a real tag. Five of them run
by themselves (`NfcCardAccessWorkflowTests`). Nothing here is claimed to have
run on a card until you have run it: the logic of the host (the frames, the
limits, the gates) is tested against links in memory, the tag is the part that
is left.

**What a session can do:**

- **A Type 4 tag** (a DESFire card with the NDEF application, say): select the
  NDEF application, select a file, read binary, update binary. The capability
  container (file E103) is never written.
- **A Type 2 tag** (NTAG213, NTAG215, NTAG216, Ultralight, Ultralight C,
  Ultralight EV1): read pages, write one user page. Page 3 (one-time
  programmable) and every lock, configuration and password page are refused by
  the host before anything is sent.
- No key, no password, no authentication and no format is sent to a card.

**Which reader:**

The **Elatec TWN4** gives a session on a Type 2 and on a Type 4 tag. A **PC/SC
reader** gives one on both: a Type 4 tag (an ISO 14443-4 card, told by its ATR)
and a Type 2 tag (told by its ATR, then by reading: no PC/SC reader says which
chip it is, so the layout is found by counting the pages). With both kinds
attached set `"readerKind"` to `"elatec"` or `"pcsc"` in `hil.settings.json`:
without it the Elatec reader wins. A PC/SC reader needs the card on it before
you start. A MIFARE Classic card is never read on a PC/SC reader (its ATR says
what it is), and the cases skip with "not supported".

**A Type 2 tag on a PC/SC reader is named by its page count**, so the case
`ATypeTwoTag_IsIdentified_AndItsFirstPagesAreRead` writes the name it found
into the test output. An NTAG215 must be "NTAG215" with 135 pages and the user
pages 4 to 129. A tag with 20 or 41 pages is named as two chips ("MIFARE
Ultralight EV1 (MF0UL11) or NTAG210"): the reader cannot ask the tag for its
version. Note what it says for every tag you try, the Ultralight C (48 pages)
above all: its key pages are write-only, and the layout counts on a read of
them going on at page 0.

An **OMNIKEY 5422 or 5422CL** answers `6E00` to a command that follows a
command that is no read (a SELECT after a SELECT, an UPDATE after an UPDATE),
with the Windows driver as well as with the HID driver 2.3.4.121, and then
answers nothing until the next connection. **The command may have been carried
out.** This is a **known problem** of the reader and the link does not work
around it (it sends the frames of the extension and none of its own). The
hardware cases say "answered 6E00" when it shows, and a case that writes reads
the file back before it trusts any answer. If a case fails with 6E00, look at
the card before you run it again. With a DESFire card the reader is unreliable
beyond that (`DEVELOPER_NOTES.md`): run the cases of the sessions on a TWN4 or
an SCL3711, and write down what a 5422CL did in
`TenRunsOfTheChipReadTheListingAndASession_AreAllCompleted`.

An **OMNIKEY 5x21-CL** refuses the first READ BINARY after every connect with
`6400` (whatever the page; a GET UID before it does not count), so a **Type 2
tag** (an NTAG, an Ultralight) ends `CardNotSupported` on it and the cases skip
with "not supported". A **Type 4 card** (a DESFire EV3) works. This is a
**known problem** of the reader and the host does not work around it. Its state
may also turn "empty" with the tag untouched on it, until the tag is lifted and
put back (`DEVELOPER_NOTES.md`). Run the Type 2 cases on a TWN4, an SCL3711 or
a 5422CL.

**Before you start:**

- Use a tag you can spare. The write cases put every byte back, also when a
  check fails, but a tag that is pulled away in the middle of a write stays as
  it was left. A Type 4 tag is left with the length of its message at 0
  (an empty tag) in that case.
- In `hil.settings.json` set `"readerScan": true`. For the two cases that
  write, also set `"cardWrites": true`.
- Close every program that uses the reader, RFiDGear included: a session takes
  the COM port of the TWN4 and answers "busy" when something else holds it.
- Put one tag on the antenna at a time. A card that no session can carry (a
  MIFARE Classic card) makes the cases skip.

**Running the automated cases:**

```powershell
dotnet test RFiDGear.HIL.Tests `
  --filter "FullyQualifiedName~NfcCardAccessWorkflowTests"
```

**The automated cases:**

- **ASessionIsOpened_OnTheCardOfTheReader_AndTheReaderIsFreeAgainAfterIt**:
  opens a session, checks that it says which kind of tag it is and that a
  second session is refused as busy, disposes it, opens another one bound to
  the UID that was seen, and checks that another UID is refused. Needs
  `readerScan`.
- **TheCapabilityContainerOfAType4Tag_IsRead**: selects the NDEF application,
  the capability container and reads its 15 bytes, then selects the NDEF file
  that it names and reads the length of the message. Skips on a Type 2 tag and
  on a card without the NDEF application. Needs `readerScan`.
- **ATypeTwoTag_IsIdentified_AndItsFirstPagesAreRead**: the layout of the chip
  is known (name, pages, first and last user page), pages 0 to 7 are read, a
  page that the chip does not have is refused by the host. Skips on a Type 4
  tag. Needs `readerScan`.
- **AWriteToAUserPageOfAType2Tag_IsReadBack_AndPutBack**: writes page 10 with
  the bytes inverted, reads it back through the session, puts the old bytes
  back, and tries a write to page 3 and to the first page after the user memory:
  both are refused by the host and page 3 is the same afterwards. Needs
  `readerScan` and `cardWrites`.
- **AnUpdateOfTheNdefFileOfAType4Tag_IsReadBack_AndPutBack**: reads the length
  and the first bytes of the NDEF file, writes 16 other bytes by the update
  procedure (length 0, the data, the new length), reads them back, puts the old
  bytes back, and tries to write the capability container: refused by the host,
  unchanged afterwards. Skips when the NDEF file is smaller than 32 bytes.
  Needs `readerScan` and `cardWrites`.

**Cases for the PC/SC provider (`PcscDesfireGenericAtrTests`, read only):**

- **ADesfireCardWithTheGenericAtr_IsReadByTheProvider_InEv1Mode**: a DESFire
  card with the ATR `3B 81 80 01 80 80` on a PC/SC reader is read by RFiDGear's
  own provider twice (the version only, no key). It skips when no reader has such
  a card. Before the card type DESFire EV1 was set, the connect threw "Wrong
  Class". Needs `readerScan`.
- **ASessionOfAnExtension_RightAfterTheProviderReadTheChip_ReadsTheCapabilityContainer**:
  the order of a project that creates a Type 4 tag with DESFire tasks and then
  checks it as an NFC tag, on one provider: read the chip, open a session,
  select the NDEF application and the capability container, read it. It skips
  on a card without the NDEF application. Needs `readerScan`. If it fails after
  a failed run, take the card away and put it back first.

**The case that erases a card (`DesfireIsoNamesHardwareTests`, PC/SC):**

- **ADesfireCard_IsFormatted_AndBecomesAType4Tag_ThatASessionCanRead**:
  **formats the PICC of the DESFire card with the generic ATR** (every
  application and file is gone, no key is changed: the PICC key is the 2K3DES
  key of zeros), creates the application with the ISO ID `E110` and the DF name
  `D2760000850101`, the files `E103` (15 bytes) and `E104` (2048 bytes) with
  ISO file IDs, writes the capability container and reads it back through the
  provider (mode plain) and through a session of an extension (SELECT by DF
  name, the container, the length of the NDEF message, which is 0). Then it
  creates an application with a file in the mode ENCRYPT, writes and reads it
  back, and deletes that application again. It leaves an empty Type 4 tag with
  free access rights. **It needs `cardFormat` as well as `readerScan` and
  `cardWrites`**: `cardWrites` alone never erases a card. It skips when
  `readerKind` says `"elatec"`. Plain WinSCard can read the result.
- **ADesfireCard_IsFormatted_AndBecomesAType4Tag_ThroughNativeFramesOfTheTwn4**
  (`DesfireIsoNamesElatecHardwareTests`, Elatec TWN4): the same tag, built
  with the plain native frames of the TWN4 and **no authentication**
  (`DesfireNativeFrames`). It first checks that a call that asks for the PICC
  authentication answers `AuthFailure` and touches nothing, **formats the
  card** (2K3DES key of zeros), creates the application (AES, 1 key, key
  settings `0F`), asks for it a second time (the card says it exists:
  `ProtocolConstraint`), asks for a file in an application that is not there
  (`ProtocolConstraint`), creates `E103` and `E104`, writes the container with
  the library call of the reader and reads the tag through a session. Needs
  `cardFormat`, `cardWrites` and `readerScan`, a TWN4 that is found and the
  card **on the TWN4** (put the DESFire card on that reader, not on the
  PC/SC one). Run on a DESFire EV3 on a TWN4 on 2026-12-22: passed twice in a
  row (about 2 s each, every step one attempt).

- **ThePresetTasks_BuildAType4Tag_OnAFormattedCard_ThroughATwn4**
  (`DesfireIsoNamesElatecHardwareTests`, Elatec TWN4): **formats the card**,
  then runs the five tasks of the preset (Edit > Add / Edit Task(s) > Mifare >
  Add NFC Type 4 Tag Tasks, `Type4TagPreset`) as commands, one after the other,
  each of which must end `NoError`, reads the tag back through a session (DF
  name, container, NDEF length 0) and checks that a write to the container
  with key 0 is refused afterwards and the container is unchanged. Needs
  `cardFormat`, `cardWrites` and `readerScan` and the card on the TWN4. Run on a
  DESFire EV3 on a TWN4 on 2026-12-22: passed (twice with the raw-frame case
  next to it). Not run on a PC/SC reader.

**Checklist for a person (not automated):**

- [ ] A Type 4 tag that was prepared by another program (an NDEF message in it)
      is read, and the message is the same as that program shows.
- [ ] A Type 2 tag with an NDEF message is read page by page and the message
      parses.
- [ ] A Type 2 tag that is protected with a password: a read of a protected page
      is reported as "security status not satisfied" (6982) and nothing is
      unlocked. Do not try the factory password of an NTAG.
- [ ] Take the tag away while a session is open: the next call answers
      "transport error", the session can still be disposed, and the reader is
      free afterwards (RFiDGear reads the reader again).
- [ ] Two sessions at once, from two extensions or two clicks: the second one
      is "busy" and nothing is sent to the tag by it.
- [ ] How long a write of a long message takes on a Type 2 tag (every page is
      several calls of the reader; note the time for 50 pages): if it is too
      slow, the page engine should skip its re-detection while the UID is the
      same.
- [ ] A card that is no NFC tag (a MIFARE Classic card) skips with "not
      supported" and nothing is written.
