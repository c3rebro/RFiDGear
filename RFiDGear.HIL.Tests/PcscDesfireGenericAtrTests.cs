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
    [Collection("HILNfc")]
    public sealed class PcscDesfireGenericAtrTests
    {
        /// <summary>Reads the chip of a DESFire card with the generic ATR twice, the second time on the session of the first.</summary>
        /// <returns>The task of the test.</returns>
        [HilReaderFact]
        public Task ADesfireCardWithTheGenericAtr_IsReadByTheProvider_InEv1Mode() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var source = new LlaSamReaderSource();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("No PC/SC reader has a card with the generic ATR 3B 81 80 01 80 80 on it. Put a DESFire card on the reader (a SAM in the contact slot of a pair is no such card) and close every program that uses it.");

                await ReadTwiceAsync(name);

                // The provider has no call that lets go of the reader: its native unit does that when it is finalized. Done here and not
                // at a moment of the garbage collector's choosing, so that it cannot reset the card in the middle of the next case.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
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

                var application = await tag.SelectNdefApplicationAsync();
                if (!application.IsOk)
                {
                    throw SkipException.ForSkip($"The card has no NDEF application (status {application.Status}, word {application.StatusWord:X4}).");
                }

                var file = await tag.SelectFileAsync(0xE103);
                Assert.True(file.IsOk, $"SelectFile E103 answered {file.Status} (status word {file.StatusWord:X4}).");
                var cc = await tag.ReadBinaryAsync(0, 15);
                Assert.True(cc.IsOk && cc.Data.Length == 15, $"ReadBinary of the CC answered {cc.Status}.");
            });

        private static async Task ReadTwiceAsync(string readerName)
        {
            using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, readerName, string.Empty);

            var first = await provider.ReadChipPublic();

            Assert.True(first == ERROR.NoError, $"The first read answered {first}: LibLogicalAccess did not connect to the card.");
            var chip = Assert.IsType<MifareDesfireChipModel>(provider.GenericChip);
            Assert.False(string.IsNullOrEmpty(chip.UID));

            // For the person who runs it (never the UID): what the provider made of the card.
            TestContext.Current.TestOutputHelper?.WriteLine($"DESFire card read: type {chip.CardType}, UID of {chip.UID.Length / 2} bytes.");

            var second = await provider.ReadChipPublic();

            Assert.True(second == ERROR.NoError, $"The second read answered {second}.");
            Assert.Equal(chip.UID, provider.GenericChip.UID);
        }
    }
}
