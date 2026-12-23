#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Models;
using RFiDGear.Services.Sam;

using System;
using System.Linq;
using System.Threading.Tasks;

using Xunit;
using Xunit.Sdk;

namespace RFiDGear.HIL.Tests
{
    /// <summary>The collection of the cases that use the provider of the application on a PC/SC reader: no fixture, so that no other provider holds the reader.</summary>
    [CollectionDefinition("HILPcscProvider")]
    public sealed class HilPcscProviderCollection { }

    /// <summary>
    /// A DESFire card that a PC/SC reader gives the generic ATR <c>3B 81 80 01 80 80</c> (a DESFire EV3 on an OMNIKEY 5422CL), read by
    /// the provider of the application. LibLogicalAccess cannot name that ATR: without the card type DESFire EV1 ("EV1 mode", see
    /// <c>PcscCardTypeSelector</c>) its connect throws "Wrong Class" and every DESFire task on that reader failed. The case reads the
    /// chip (the version only: no key is sent, nothing is written).
    /// <para>
    /// It needs <c>readerScan</c> in <c>hil.settings.json</c> and a DESFire card with the generic ATR on a PC/SC reader. The reader that
    /// the application has selected is not used: the case finds the contactless reader by the ATR of the card on it.
    /// </para>
    /// </summary>
    [Collection("HILPcscProvider")]
    public sealed class PcscDesfireGenericAtrTests
    {
        /// <summary>Reads the chip of a DESFire card with the generic ATR twice, the second time on the session of the first.</summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task ADesfireCardWithTheGenericAtr_IsReadByTheProvider_InEv1Mode() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                if (HilSettings.Current.ReaderKind == HilReaderKind.Elatec)
                {
                    throw SkipException.ForSkip("This case uses a PC/SC reader, and readerKind says that only an Elatec reader is used.");
                }

                var source = new LlaSamReaderSource();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("No PC/SC reader has a card with the generic ATR 3B 81 80 01 80 80 on it. Put a DESFire card on the reader (a SAM in the contact slot of a pair is no such card) and close every program that uses it.");

                await ReadTwiceAsync(name);
            });

        /// <summary>
        /// A session of an extension right after the provider read the chip with native DESFire frames, on the same provider (the
        /// application has one): the order of a project that creates a Type 4 tag with DESFire tasks and then checks it as an NFC tag.
        /// </summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task ASessionOfAnExtension_RightAfterTheProviderReadTheChip_ReadsTheCapabilityContainer() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                if (HilSettings.Current.ReaderKind == HilReaderKind.Elatec)
                {
                    throw SkipException.ForSkip("This case uses a PC/SC reader, and readerKind says that only an Elatec reader is used.");
                }

                var source = new LlaSamReaderSource();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("No PC/SC reader has a card with the generic ATR 3B 81 80 01 80 80 on it. Put a DESFire card with the NDEF application on the reader.");

                using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, name, string.Empty);
                using var host = new HeadlessExtensionHost("hardware test");
                host.UseCardLinkProvider(new ReaderDeviceCardLinkProvider(() => provider));

                Assert.Equal(ERROR.NoError, await provider.ReadChipPublic());

                var opened = await host.CardAccess.OpenSessionAsync();
                Assert.True(opened.Status == CardSessionOpenStatus.Opened, $"The session was not opened: {opened.Status}.");
                using var session = opened.Session!;
                var tag = session.Type4 ?? throw SkipException.ForSkip("The card is no ISO 14443-4 tag.");

                // Only "not found" means that the card has no NDEF application. A 6E00 or a transport error here is the failure that this case is for.
                var application = await tag.SelectNdefApplicationAsync();
                if (application.Status == CardIoStatus.CardStatus && application.StatusWord == 0x6A82)
                {
                    throw SkipException.ForSkip("The card has no NDEF application (file or application not found).");
                }

                Assert.True(application.IsOk, $"SelectNdefApplication answered {application.Status} (status word {application.StatusWord:X4}).");

                var file = await tag.SelectFileAsync(0xE103);
                Assert.True(file.IsOk, $"SelectFile E103 answered {file.Status} (status word {file.StatusWord:X4}).");
                var cc = await tag.ReadBinaryAsync(0, 15);
                Assert.True(cc.IsOk && cc.Data.Length == 15, $"ReadBinary of the CC answered {cc.Status}.");
            });

        /// <summary>
        /// The sequence of a run of a project, repeated on one provider: the read of the chip and the listing of the applications (native
        /// frames, the listing may log in with a default key and changes nothing), then a session of an extension, ten times with the
        /// pause of the reader timer. It exists because a fault showed only when a run followed a run: with a READ BINARY in front of
        /// the first SELECT every second run on an SCL3711 failed. Each run must complete; the failures are listed with the run number.
        /// <para>
        /// The OMNIKEY 5422CL is a known problem with a DESFire card (see <c>DEVELOPER_NOTES.md</c>) and is expected to fail this case on
        /// some runs; it is no defect of the link. The result for a reader is worth writing down.
        /// </para>
        /// </summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task TenRunsOfTheChipReadTheListingAndASession_AreAllCompleted() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                if (HilSettings.Current.ReaderKind == HilReaderKind.Elatec)
                {
                    throw SkipException.ForSkip("This case uses a PC/SC reader, and readerKind says that only an Elatec reader is used.");
                }

                var source = new LlaSamReaderSource();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("No PC/SC reader has a card with the generic ATR 3B 81 80 01 80 80 on it. Put a DESFire card with the NDEF application on the reader.");

                using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, name, string.Empty);
                using var host = new HeadlessExtensionHost("hardware test");
                host.UseCardLinkProvider(new ReaderDeviceCardLinkProvider(() => provider));

                var failures = new System.Collections.Generic.List<string>();
                for (var run = 1; run <= 10; run++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    var read = await provider.ReadChipPublic();
                    var listing = await ((ReaderDevice)provider).GetMiFareDESFireChipAppIDs();
                    var session = await OneSessionAsync(host.CardAccess);

                    if (session == "no-ndef-application")
                    {
                        throw SkipException.ForSkip("The card has no NDEF application (file or application not found).");
                    }

                    if (read != ERROR.NoError || listing != ERROR.NoError || session != "ok")
                    {
                        failures.Add($"run {run}: read {read}, listing {listing}, session {session}");
                    }
                }

                // Never a UID or a key in the text: only the numbers and the kinds of the answers.
                Assert.True(failures.Count == 0, $"{failures.Count} of 10 runs were not complete: {string.Join("; ", failures)}.");
            });

        /// <summary>
        /// One provider reads a DESFire card (EV1 mode is set), the person puts a tag of the Ultralight family on the reader, and the
        /// same provider reads that: the chip is made from the type of the unit when the library sees the card, so a type that stayed
        /// from the DESFire card would make a DESFire chip of the tag. Then the DESFire card comes back and is read again.
        /// </summary>
        /// <returns>The task of the test.</returns>
        [HilInteractiveFact]
        public Task ATagAfterADesfireCard_IsNotMadeIntoADesfireChip_AndTheDesfireCardIsReadAgainAfterIt() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                if (HilSettings.Current.ReaderKind == HilReaderKind.Elatec)
                {
                    throw SkipException.ForSkip("This case uses a PC/SC reader, and readerKind says that only an Elatec reader is used.");
                }

                var source = new LlaSamReaderSource();
                var person = new MessageBoxOperator();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("Start with a DESFire card with the generic ATR 3B 81 80 01 80 80 on a PC/SC reader.");

                using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, name, string.Empty);

                Assert.Equal(ERROR.NoError, await provider.ReadChipPublic());
                var desfire = Assert.IsType<MifareDesfireChipModel>(provider.GenericChip);
                var desfireUid = desfire.UID;

                // To a tag of the family (an NTAG, an Ultralight), which the reader tells by its ATR.
                var toTag = await person.WaitAsync(
                    "Take the DESFire card off the reader and put an NTAG or an Ultralight on it. The case goes on when the reader sees it.",
                    SlowLookAtTheReader(() => PcscCardAtr.KindOf(source.ReadAtr(name)) == PcscCardKind.StorageTag),
                    TimeSpan.FromMinutes(3));

                if (toTag != WaitOutcome.Done)
                {
                    throw SkipException.ForSkip($"The tag was not put on the reader ({toTag}).");
                }

                // A card that has just been put on the reader: the field and the card need a moment before the first command.
                await Task.Delay(TimeSpan.FromSeconds(1));
                var tag = await provider.ReadChipPublic();

                Assert.True(tag == ERROR.NoError, $"The read of the tag answered {tag}.");
                Assert.IsNotType<MifareDesfireChipModel>(provider.GenericChip);
                Assert.False(string.IsNullOrEmpty(provider.GenericChip.UID));
                Assert.NotEqual(desfireUid, provider.GenericChip.UID);
                TestContext.Current.TestOutputHelper?.WriteLine($"Tag read after the DESFire card: {provider.GenericChip.GetType().Name}, type {provider.GenericChip.CardType}.");

                // And back to the DESFire card: EV1 mode is set again, after the type was given back for the tag.
                var back = await person.WaitAsync(
                    "Take the tag off the reader and put the DESFire card on it again.",
                    SlowLookAtTheReader(() => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(name))),
                    TimeSpan.FromMinutes(3));

                if (back != WaitOutcome.Done)
                {
                    throw SkipException.ForSkip($"The DESFire card was not put back ({back}).");
                }

                await Task.Delay(TimeSpan.FromSeconds(1));
                var again = await provider.ReadChipPublic();

                Assert.True(again == ERROR.NoError, $"The read of the DESFire card after the tag answered {again}.");
                Assert.Equal(desfireUid, Assert.IsType<MifareDesfireChipModel>(provider.GenericChip).UID);
            });

        // One session as the NFC tasks make it: the application, the capability container, the NDEF file and its length. Read only.
        private static async Task<string> OneSessionAsync(ICardAccessHost access)
        {
            var opened = await access.OpenSessionAsync();
            if (!opened.IsOpened)
            {
                return "open:" + opened.Status;
            }

            using var session = opened.Session!;
            var tag = session.Type4;
            if (tag == null)
            {
                return "not-type4";
            }

            var application = await tag.SelectNdefApplicationAsync();
            if (application.Status == CardIoStatus.CardStatus && application.StatusWord == 0x6A82)
            {
                return "no-ndef-application";
            }

            if (!application.IsOk)
            {
                return $"application:{application.Status}:{application.StatusWord:X4}";
            }

            var cc = await tag.SelectFileAsync(0xE103);
            if (!cc.IsOk)
            {
                return $"select-cc:{cc.Status}:{cc.StatusWord:X4}";
            }

            var ccData = await tag.ReadBinaryAsync(0, 15);
            if (!ccData.IsOk)
            {
                return $"read-cc:{ccData.Status}:{ccData.StatusWord:X4}";
            }

            var file = await tag.SelectFileAsync(0xE104);
            if (!file.IsOk)
            {
                return $"select-ndef:{file.Status}:{file.StatusWord:X4}";
            }

            var length = await tag.ReadBinaryAsync(0, 2);

            return length.IsOk ? "ok" : $"read-length:{length.Status}:{length.StatusWord:X4}";
        }

        // The window asks twice a second; each look at the ATR connects to the reader (the LED of a reader flickers), so only every
        // two seconds is the reader asked, and in between the answer is no.
        private static Func<Task<bool>> SlowLookAtTheReader(Func<bool> look)
        {
            var next = DateTime.MinValue;

            return () =>
            {
                if (DateTime.UtcNow < next)
                {
                    return Task.FromResult(false);
                }

                next = DateTime.UtcNow.AddSeconds(2);

                return Task.FromResult(look());
            };
        }

        private static async Task ReadTwiceAsync(string readerName)
        {
            using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, readerName, string.Empty);

            var first = await provider.ReadChipPublic();

            Assert.True(first == ERROR.NoError, $"The first read answered {first}: LibLogicalAccess did not connect to the card.");
            var chip = Assert.IsType<MifareDesfireChipModel>(provider.GenericChip);
            Assert.False(string.IsNullOrEmpty(chip.UID));

            // EV1 mode makes a chip of the generation EV1 (with its commands: the key types AES and the ISO calls need them), not the
            // generic DESFire chip that the library makes of a card whose ATR it cannot name.
            Assert.Equal(CARD_TYPE.DESFireEV1, chip.CardType);

            // For the person who runs it (never the UID): what the provider made of the card.
            TestContext.Current.TestOutputHelper?.WriteLine($"DESFire card read: type {chip.CardType}, UID of {chip.UID.Length / 2} bytes.");

            var second = await provider.ReadChipPublic();

            Assert.True(second == ERROR.NoError, $"The second read answered {second}.");
            Assert.Equal(chip.UID, provider.GenericChip.UID);
        }
    }
}
