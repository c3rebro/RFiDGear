#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.Tasks;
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
    /// Creates an NFC Forum Type 4 tag on a DESFire card through the provider of the application on a PC/SC reader: the application with
    /// the ISO ID <c>E110</c> and the DF name <c>D2760000850101</c>, the capability container as the file <c>E103</c> and the NDEF file as
    /// <c>E104</c>, with ISO file IDs (<c>DesfireIsoNames</c>, <c>CreateMifareDesfireApplicationWithIsoNames</c>,
    /// <c>CreateMifareDesfireFileWithIsoId</c>). Then a session of an extension reads it back the way an NFC reader does.
    /// <para>
    /// <strong>It erases the card.</strong> It formats the PICC first (every application and file of the card is gone, the memory comes
    /// back) with the default key of the PICC, 16 zero bytes, and it leaves the card as an empty Type 4 tag with free
    /// access rights: no key is changed. It needs <c>cardFormat</c>, <c>cardWrites</c> and <c>readerScan</c> in <c>hil.settings.json</c> and a DESFire card
    /// that you can spare, with the generic ATR <c>3B 81 80 01 80 80</c> on a PC/SC reader. Every step is one attempt, and the case
    /// stops at the first that does not answer as expected, with the answer.
    /// </para>
    /// </summary>
    [Collection("HILPcscProvider")]
    public sealed class DesfireIsoNamesHardwareTests
    {
        // 16 bytes of zeros; the PICC key is of the first generation (2K3DES), the key of the new application is AES.
        private const string DefaultAesKey = "00000000000000000000000000000000";
        private const DESFireKeyType PiccKeyType = DESFireKeyType.DF_KEY_DES;

        // The application of a Type 4 tag, and its files: the capability container E103 (file 1) and the NDEF file E104 (file 2).
        private const int NdefAppId = 1;
        private const ushort DfId = 0xE110;
        private const ushort CcFileId = 0xE103;
        private const ushort NdefFileId = 0xE104;
        private static readonly byte[] DfName = Convert.FromHexString("D2760000850101");

        // The capability container of mapping version 2.0 with the NDEF file E104 of 2048 bytes, free read and write (what a card that
        // another program had prepared held, read on 2026-12-21): CCLEN 000F, version 20, MLe 003A, MLc 0034, the NDEF file control TLV.
        private static readonly byte[] CapabilityContainer = Convert.FromHexString("000F20003A00340406E10408000000");

        /// <summary>Erases the card and builds a Type 4 tag on it with ISO names, then reads it back with a session of an extension.</summary>
        /// <returns>The task of the test.</returns>
        [HilCardFormatFact]
        public Task ADesfireCard_IsFormatted_AndBecomesAType4Tag_ThatASessionCanRead() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                // The case uses a PC/SC reader of its own choice: it must not erase a card on a reader that readerKind excludes.
                if (HilSettings.Current.ReaderKind == HilReaderKind.Elatec)
                {
                    throw SkipException.ForSkip("This case builds a Type 4 tag through a PC/SC reader, and readerKind says that only an Elatec reader is used.");
                }

                var source = new LlaSamReaderSource();
                var name = source.GetReaderNames().FirstOrDefault(reader => PcscCardTypeSelector.IsGenericIsoDepAtr(source.ReadAtr(reader)))
                    ?? throw SkipException.ForSkip("No PC/SC reader has a card with the generic ATR 3B 81 80 01 80 80 on it. Put a DESFire card that you can spare on the reader.");

                using var provider = new LibLogicalAccessProvider(ReaderTypes.PCSC, name, string.Empty);
                Assert.True(provider.SupportsDesfireIsoNames);

                Step("read the chip", await provider.ReadChipPublic());
                Assert.IsType<MifareDesfireChipModel>(provider.GenericChip);

                // The PICC key of a card that nobody changed is the key of zeros of the first generation (2K3DES), also on an EV2 or EV3 as
                // delivered: that is the one the format authenticates with (an AES key of zeros was refused by this card).
                Step("format the card", await provider.FormatDesfireCard(DefaultAesKey, PiccKeyType));

                var app = await provider.CreateMifareDesfireApplicationWithIsoNames(
                    DefaultAesKey,
                    (DESFireKeySettings)0x0F,
                    PiccKeyType,
                    DESFireKeyType.DF_KEY_AES,
                    1,
                    NdefAppId,
                    new DesfireIsoNames(DfId, DfName));
                Step("create the application with its ISO names", app.Code, app.Message);

                var free = new DESFireAccessRights
                {
                    changeAccess = TaskAccessRights.AR_FREE,
                    readAccess = TaskAccessRights.AR_FREE,
                    writeAccess = TaskAccessRights.AR_FREE,
                    readAndWriteAccess = TaskAccessRights.AR_FREE
                };

                Step(
                    "create the capability container file",
                    await provider.CreateMifareDesfireFileWithIsoId(DefaultAesKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, free, EncryptionMode.CM_PLAIN, NdefAppId, 1, CapabilityContainer.Length, CcFileId));
                Step(
                    "create the NDEF file",
                    await provider.CreateMifareDesfireFileWithIsoId(DefaultAesKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, free, EncryptionMode.CM_PLAIN, NdefAppId, 2, 2048, NdefFileId));
                Step(
                    "write the capability container",
                    await provider.WriteMiFareDESFireChipFile(DefaultAesKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_PLAIN, 1, NdefAppId, CapabilityContainer));

                // The plain file is read back through the provider too, in its own mode: the calls used the mode ENCRYPT whatever the
                // file was, and this is the step that fails when they do again.
                Step(
                    "read the capability container with the provider",
                    await provider.ReadMiFareDESFireChipFile(DefaultAesKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_PLAIN, 1, NdefAppId, CapabilityContainer.Length));
                Assert.Equal(Convert.ToHexString(CapabilityContainer), Convert.ToHexString(provider.MifareDESFireData));

                // The way an NFC reader finds it: by the DF name, then the files by their ISO file IDs.
                using var host = new HeadlessExtensionHost("hardware test");
                host.UseCardLinkProvider(new ReaderDeviceCardLinkProvider(() => provider));

                var opened = await host.CardAccess.OpenSessionAsync();
                Assert.True(opened.Status == CardSessionOpenStatus.Opened, $"The session was not opened: {opened.Status}.");
                using var session = opened.Session!;
                var tag = session.Type4 ?? throw FailException.ForFailure("The session is no ISO 14443-4 session.");

                Ok("select the application by its DF name", await tag.SelectNdefApplicationAsync());
                Ok("select the capability container by its ISO file ID", await tag.SelectFileAsync(CcFileId));
                var cc = await tag.ReadBinaryAsync(0, CapabilityContainer.Length);
                Ok("read the capability container", cc);
                Assert.Equal(Convert.ToHexString(CapabilityContainer), Convert.ToHexString(cc.Data.Span));

                Ok("select the NDEF file by its ISO file ID", await tag.SelectFileAsync(NdefFileId));
                var length = await tag.ReadBinaryAsync(0, 2);
                Ok("read the length of the NDEF message", length);
                Assert.Equal("0000", Convert.ToHexString(length.Data.Span));

                session.Dispose();

                // The file of the first application is plain. A file in the mode ENCRYPT, in an application of its own that is deleted again,
                // is written and read back through the same calls: they used the mode ENCRYPT whatever the file's mode was, and a plain file
                // (which the capability container is) could not be written.
                await WriteAndReadAnEncryptedFileAsync(provider);
            });

        private static async Task WriteAndReadAnEncryptedFileAsync(LibLogicalAccessProvider provider)
        {
            const int app = 2;
            var data = HilConstants.TestPayload;
            var keyOnly = new DESFireAccessRights
            {
                changeAccess = TaskAccessRights.AR_KEY0,
                readAccess = TaskAccessRights.AR_KEY0,
                writeAccess = TaskAccessRights.AR_KEY0,
                readAndWriteAccess = TaskAccessRights.AR_KEY0
            };

            var created = await provider.CreateMifareDesfireApplication(DefaultAesKey, (DESFireKeySettings)0x0F, PiccKeyType, DESFireKeyType.DF_KEY_AES, 1, app);
            Step("create the second application", created.Code, created.Message);

            ERROR deleted;

            try
            {
                Step("create the encrypted file", await provider.CreateMifareDesfireFile(DefaultAesKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, keyOnly, EncryptionMode.CM_ENCRYPT, app, 1, data.Length));
                Step("write the encrypted file", await provider.WriteMiFareDESFireChipFile(DefaultAesKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_ENCRYPT, 1, app, data));
                Step("read the encrypted file", await provider.ReadMiFareDESFireChipFile(DefaultAesKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_ENCRYPT, 1, app, data.Length));
                Assert.Equal(Convert.ToHexString(data), Convert.ToHexString(provider.MifareDESFireData));
            }
            finally
            {
                // The card is left as the Type 4 tag, with the application that this step needed gone again. When a step above failed, the
                // failure is what the case reports, and this only says what became of the application.
                deleted = await provider.DeleteMifareDesfireApplication(DefaultAesKey, PiccKeyType, app);
                TestContext.Current.TestOutputHelper?.WriteLine($"Second application deleted again: {deleted}.");
            }

            Step("delete the second application again", deleted);
        }

        private static void Step(string what, ERROR answer, string? detail = null) =>
            Assert.True(answer == ERROR.NoError, $"Step '{what}' answered {answer}{(string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})")}.");

        private static void Ok(string what, CardIoResult result) =>
            Assert.True(result.IsOk, $"Step '{what}' answered {result.Status} (status word {result.StatusWord:X4}).");
    }
}
