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
reader** gives one on a Type 4 tag (an ISO 14443-4 card, told by its ATR); a
Type 2 tag on it answers "not supported" until that link exists (milestone
M2d), and the cases skip with that reason. With both kinds attached set
`"readerKind"` to `"elatec"` or `"pcsc"` in `hil.settings.json`: without it the
Elatec reader wins. A PC/SC reader needs the card on it before you start.

An **OMNIKEY 5422 or 5422CL** answers `6E00` to a command that follows a
command that is no read (a SELECT after a SELECT, an UPDATE after an UPDATE),
with the Windows driver as well as with the HID driver 2.3.4.121, and then
answers nothing until the next connection. **The command may have been carried
out.** The link puts a one-byte read between such commands, which works around
it; the hardware cases still say "answered 6E00" when it shows, and a case that
writes reads the file back before it trusts any answer. If a case fails with
6E00, look at the card before you run it again.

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
