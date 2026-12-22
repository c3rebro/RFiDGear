#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Services.Sam;

using System;
using System.Linq;
using System.Threading.Tasks;

using Xunit;
using Xunit.Sdk;

namespace RFiDGear.HIL.Tests
{
    /// <summary>
    /// The card access of an extension (<c>ICardAccessHost</c>) against a real reader and a real tag (see <c>NFC.md</c>): a session is
    /// opened on the card that is on the reader, the capability container of a Type 4 tag and the pages of a Type 2 tag are read, and
    /// the cases that write put everything back. They go through the same host, provider and reader layer that an extension
    /// uses, on an Elatec TWN4 (Type 2 and Type 4 tags) or a PC/SC reader (Type 4 tags; a Type 2 tag on a PC/SC reader answers that
    /// the reader cannot give a session until that link exists).
    /// <para>
    /// They need the reader-scan tests (<c>readerScan</c> in <c>hil.settings.json</c>). The two that write also need
    /// <c>cardWrites</c>. No case sends a key or a password to a card, and none writes the capability container, page 3 or any
    /// lock, configuration or password page.
    /// </para>
    /// </summary>
    [Collection("HILNfc")]
    public sealed class NfcCardAccessWorkflowTests
    {
        private readonly HilReaderFixture _fixture;

        /// <summary>Creates the cases with the reader that was found.</summary>
        /// <param name="fixture">The reader.</param>
        public NfcCardAccessWorkflowTests(HilReaderFixture fixture)
        {
            _fixture = fixture;
        }

        /// <summary>A session is opened on the card that is on the reader, says which card it is, and is opened again after it was disposed.</summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task ASessionIsOpened_OnTheCardOfTheReader_AndTheReaderIsFreeAgainAfterIt() => Run(async access =>
        {
            string uid;
            using (var session = await OpenAsync(access))
            {
                Assert.NotEmpty(session.Uid);
                Assert.True(session.Kind == CardSessionKind.Iso14443Part4 || session.Kind == CardSessionKind.Type2);
                Assert.Equal(session.Kind == CardSessionKind.Type2, session.Type2 != null);
                Assert.Equal(session.Kind == CardSessionKind.Iso14443Part4, session.Type4 != null);
                uid = session.Uid;

                // One session at a time: the reader is held.
                Assert.Equal(CardSessionOpenStatus.Busy, (await access.OpenSessionAsync()).Status);
            }

            // Free again, and bound to the card that was shown: another UID is refused.
            using (var again = await OpenAsync(access, uid))
            {
                Assert.Equal(uid, again.Uid);
            }

            Assert.Equal(CardSessionOpenStatus.UidMismatch, (await access.OpenSessionAsync(new CardSessionRequest { ExpectedUid = "04AABBCCDDEEFF" })).Status);
        });

        /// <summary>The capability container and the length of the message of a Type 4 tag are read (the NDEF application is selected first).</summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task TheCapabilityContainerOfAType4Tag_IsRead() => Run(async access =>
        {
            using var session = await OpenAsync(access);
            var tag = session.Type4 ?? throw SkipException.ForSkip("The card on the reader is no ISO 14443-4 tag. Put a DESFire card that holds the NDEF application on it.");

            var application = await tag.SelectNdefApplicationAsync();
            if (!application.IsOk)
            {
                throw SkipException.ForSkip($"The card has no NDEF application (status {application.Status}, word {application.StatusWord:X4}). Put a card that was prepared as an NFC Forum Type 4 tag on the reader.");
            }

            Ok(await tag.SelectFileAsync(0xE103));
            var cc = await tag.ReadBinaryAsync(0, 15);

            Assert.True(cc.IsOk);
            Assert.Equal(15, cc.Data.Length);
            Assert.Equal(0x000F, (cc.Data.Span[0] << 8) | cc.Data.Span[1]);   // CCLEN
            Assert.True(cc.Data.Span[2] >= 0x10);                              // mapping version 1.0 or 2.0
            Assert.Equal(0x04, cc.Data.Span[7]);                               // the NDEF file control TLV

            var fileId = (cc.Data.Span[9] << 8) | cc.Data.Span[10];
            Ok(await tag.SelectFileAsync(fileId));
            var nlen = await tag.ReadBinaryAsync(0, 2);

            Assert.True(nlen.IsOk);
            Assert.Equal(2, nlen.Data.Length);
        });

        /// <summary>A Type 2 tag is identified by its layout, and its first pages are read.</summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task ATypeTwoTag_IsIdentified_AndItsFirstPagesAreRead() => Run(async access =>
        {
            using var session = await OpenAsync(access);
            var tag = session.Type2 ?? throw SkipException.ForSkip("The card on the reader is no Type 2 tag. Put an NTAG or an Ultralight on it.");

            Assert.True(tag.Chip.IsIdentified);
            Assert.False(string.IsNullOrEmpty(tag.Chip.Name));

            // For the person who runs it (never the UID): which chip it found.
            TestContext.Current.TestOutputHelper?.WriteLine($"Type 2 tag: {tag.Chip.Name}, {tag.Chip.PageCount} pages, user pages {tag.Chip.FirstUserPage} to {tag.Chip.LastUserPage}.");
            Assert.Equal(4, tag.Chip.FirstUserPage);
            Assert.True(tag.Chip.LastUserPage >= 15);

            var header = await tag.ReadPagesAsync(0, 8);

            Assert.True(header.IsOk);
            Assert.Equal(32, header.Data.Length);

            // A page that the chip has not is refused by the host, with nothing sent.
            Assert.Equal(CardIoStatus.OutOfRange, (await tag.ReadPagesAsync(tag.Chip.PageCount, 1)).Status);
        });

        /// <summary>Writes a user page with other bytes, reads it back, and puts the old bytes back; a write to page 3 is refused by the host.</summary>
        /// <returns>The task of the test.</returns>
        [HilCardWriteFact]
        public Task AWriteToAUserPageOfAType2Tag_IsReadBack_AndPutBack() => Run(async access =>
        {
            string uid;
            using (var first = await OpenAsync(access))
            {
                uid = first.Uid;
            }

            // Bound to the card that was shown: another card, or none, is refused before anything is written.
            using var session = await OpenAsync(access, uid);
            var tag = session.Type2 ?? throw SkipException.ForSkip("The card on the reader is no Type 2 tag. Put an NTAG or an Ultralight on it.");

            const int page = 10;
            Assert.True(page >= tag.Chip.FirstUserPage && page <= tag.Chip.LastUserPage);

            var before = await tag.ReadPagesAsync(3, 1);
            Assert.True(before.IsOk);
            var original = await tag.ReadPagesAsync(page, 1);
            Assert.True(original.IsOk);
            var originalBytes = original.Data.ToArray();
            var changed = originalBytes.Select(b => (byte)~b).ToArray();

            try
            {
                var written = await tag.WritePageAsync(page, changed);

                Assert.Equal(CardIoStatus.Ok, written.Status);
                Assert.Equal(changed, (await tag.ReadPagesAsync(page, 1)).Data.ToArray());
            }
            finally
            {
                var restored = await tag.WritePageAsync(page, originalBytes);
                Assert.Equal(CardIoStatus.Ok, restored.Status);
            }

            Assert.Equal(originalBytes, (await tag.ReadPagesAsync(page, 1)).Data.ToArray());

            // Page 3 (one-time programmable) and the pages after the user memory: refused by the host, and unchanged on the tag.
            Assert.Equal(CardIoStatus.NotAllowed, (await tag.WritePageAsync(3, new byte[4])).Status);
            Assert.Equal(CardIoStatus.NotAllowed, (await tag.WritePageAsync(tag.Chip.LastUserPage + 1, new byte[4])).Status);
            Assert.Equal(before.Data.ToArray(), (await tag.ReadPagesAsync(3, 1)).Data.ToArray());
        });

        /// <summary>
        /// Writes the length of the message and some bytes of the NDEF file of a Type 4 tag by the update procedure (length 0, the data,
        /// the length), and puts the bytes that were there back; the capability container is refused by the host.
        /// </summary>
        /// <returns>The task of the test.</returns>
        [HilCardWriteFact]
        public Task AnUpdateOfTheNdefFileOfAType4Tag_IsReadBack_AndPutBack() => Run(async access =>
        {
            using var session = await OpenAsync(access);
            var tag = session.Type4 ?? throw SkipException.ForSkip("The card on the reader is no ISO 14443-4 tag. Put a DESFire card that holds the NDEF application on it.");

            if (!(await tag.SelectNdefApplicationAsync()).IsOk)
            {
                throw SkipException.ForSkip("The card has no NDEF application. Put a card that was prepared as an NFC Forum Type 4 tag on the reader.");
            }

            Ok(await tag.SelectFileAsync(0xE103));
            var cc = (await tag.ReadBinaryAsync(0, 15)).Data.ToArray();
            var fileId = (cc[9] << 8) | cc[10];
            var maxFile = (cc[11] << 8) | cc[12];
            var mlc = (cc[5] << 8) | cc[6];
            if (maxFile < 32 || mlc < 16)
            {
                throw SkipException.ForSkip("The NDEF file of this card is too small for the case (32 bytes needed).");
            }

            Ok(await tag.SelectFileAsync(fileId));
            var chunk = Math.Min(Math.Min(mlc, tag.MaxChunkLength), 16);
            var head = await tag.ReadBinaryAsync(0, 2 + chunk);
            Assert.True(head.IsOk);
            var original = head.Data.ToArray();             // NLEN and the first bytes of the message
            var payload = Enumerable.Range(0, chunk).Select(i => (byte)(0xA0 + i)).ToArray();

            // Written down before anything is changed, so that a card that is left changed can be put right by hand.
            TestContext.Current.TestOutputHelper?.WriteLine($"NDEF file {fileId:X4} from offset 0, before the case: {Convert.ToHexString(original)}");

            try
            {
                // The update procedure: the length 0 first, then the data, then the new length.
                Ok(await tag.UpdateBinaryAsync(0, new byte[] { 0x00, 0x00 }));
                Ok(await tag.UpdateBinaryAsync(2, payload));
                Ok(await tag.UpdateBinaryAsync(0, new byte[] { 0x00, (byte)chunk }));

                var back = await tag.ReadBinaryAsync(0, 2 + chunk);
                Assert.True(back.IsOk);
                Assert.Equal(new byte[] { 0x00, (byte)chunk }.Concat(payload).ToArray(), back.Data.ToArray());
            }
            finally
            {
                // The old data first, the old length last, so that an interruption leaves an empty message and not half of two. Every step
                // is tried whatever the others answered (a reader may report a failure for a command that it carried out), and the result
                // is looked at after them.
                foreach (var (offset, bytes) in new[] { (0, new byte[] { 0x00, 0x00 }), (2, original[2..]), (0, original[..2]) })
                {
                    try
                    {
                        await tag.UpdateBinaryAsync(offset, bytes);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        TestContext.Current.TestOutputHelper?.WriteLine($"restore step at offset {offset} threw {e.GetType().Name}");
                    }
                }
            }

            var restored = await tag.ReadBinaryAsync(0, 2 + chunk);
            Assert.True(
                restored.IsOk && restored.Data.Span.SequenceEqual(original),
                $"THE CARD WAS LEFT CHANGED. The NDEF file {fileId:X4} held {Convert.ToHexString(original)} from offset 0 before the case; it holds {Convert.ToHexString(restored.Data.Span)} now (read {restored.Status}). Write the first bytes back, the length last.");

            // The capability container is never written by an extension: refused by the host, nothing sent.
            Ok(await tag.SelectFileAsync(0xE103));
            Assert.Equal(CardIoStatus.NotAllowed, (await tag.UpdateBinaryAsync(0, cc.AsMemory(0, 2))).Status);
            Assert.Equal(cc, (await tag.ReadBinaryAsync(0, 15)).Data.ToArray());
        });

        // A call that must have worked: the failure says which one, and what the card or the reader answered.
        private static void Ok(CardIoResult result, [System.Runtime.CompilerServices.CallerArgumentExpression("result")] string? call = null) =>
            Assert.True(result.IsOk, $"{call} answered {result.Status} (status word {result.StatusWord:X4}).");

        private static async Task<ICardSession> OpenAsync(ICardAccessHost access, string? expectedUid = null)
        {
            var result = await access.OpenSessionAsync(new CardSessionRequest { ExpectedUid = expectedUid });

            switch (result.Status)
            {
                case CardSessionOpenStatus.Opened:
                    return result.Session!;

                case CardSessionOpenStatus.NoCard:
                    throw SkipException.ForSkip("There is no card on the reader. Put an NFC tag on it (a Type 2 tag or a DESFire card with the NDEF application).");

                case CardSessionOpenStatus.ReaderNotSupported:
                    throw SkipException.ForSkip("This reader cannot give a session on this card yet (a PC/SC reader carries ISO 14443-4 cards, a Type 2 tag on it comes with M2d; the Elatec TWN4 carries both). Put a DESFire card on it, or set \"readerKind\" to \"elatec\".");

                case CardSessionOpenStatus.CardNotSupported:
                    throw SkipException.ForSkip("The card on the reader is no NFC Forum tag that a session can carry (a Classic card, say).");

                default:
                    throw FailException.ForFailure($"The session was not opened: {result.Status}.");
            }
        }

        // Every test gets the card access of a host on the reader that was found, on the STA thread the reader SDKs need.
        private Task Run(Func<ICardAccessHost, Task> scenario) =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                if (HilSettings.Current.ReaderKind == HilReaderKind.Pcsc)
                {
                    // The fixture decides by the read of RFiDGear itself, which cannot read a DESFire card with the generic ATR on PC/SC
                    // (the library does not know the card, see the notes). These cases do not read the card that way: they find the
                    // contactless reader by the ATR of the card on it, and give the host a provider for that reader. The reader of the
                    // SAM (the contact slot of a pair) is never chosen, because a contact card has no contactless ATR.
                    var name = FindContactlessReader()
                        ?? throw SkipException.ForSkip("No PC/SC reader with a contactless card on it was found. Put a DESFire card on the reader, close every program that uses it, and run the case again.");

                    using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, name, string.Empty);
                    using var pcscHost = new HeadlessExtensionHost("hardware test");
                    pcscHost.UseCardLinkProvider(new ReaderDeviceCardLinkProvider(() => provider));

                    await scenario(pcscHost.CardAccess);

                    return;
                }

                using var host = _fixture.NewHost();

                await scenario(host.CardAccess);
            });

        // The first PC/SC reader whose ATR is that of a contactless card (an ISO 14443-4 card or a tag of part 3), or null.
        private static string? FindContactlessReader()
        {
            var source = new LlaSamReaderSource();

            return source.GetReaderNames().FirstOrDefault(name => PcscCardAtr.KindOf(source.ReadAtr(name)) != PcscCardKind.Unknown);
        }
    }

    /// <summary>The collection of the card access cases: one reader, one card, one case at a time.</summary>
    [CollectionDefinition("HILNfc")]
    public sealed class HilNfcCollection : ICollectionFixture<HilReaderFixture> { }
}
