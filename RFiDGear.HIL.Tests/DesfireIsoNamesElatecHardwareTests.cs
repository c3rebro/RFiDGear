#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Models;
using RFiDGear.ViewModel.TaskSetupViewModels;

using System;
using System.Threading.Tasks;

using Xunit;
using Xunit.Sdk;

namespace RFiDGear.HIL.Tests
{
    /// <summary>
    /// Creates an NFC Forum Type 4 tag on a DESFire card through an Elatec TWN4: the application with the ISO ID <c>E110</c> and the DF
    /// name <c>D2760000850101</c>, the capability container as the file <c>E103</c> and the NDEF file as <c>E104</c>, with plain native
    /// frames through <c>ISO14443_4_Tdx</c> and <b>without authentication</b> (the reader has no call for ISO names; see
    /// <c>DesfireNativeFrames</c>). Then a session of an extension reads it back the way an NFC reader does. The same tag is made on a
    /// PC/SC reader by <see cref="DesfireIsoNamesHardwareTests"/>.
    /// <para>
    /// <strong>It erases the card.</strong> It formats the PICC first (every application and file of the card is gone) with the default key
    /// of the PICC, 16 zero bytes of the first generation (2K3DES), and it leaves the card as an empty Type 4 tag with free access rights:
    /// no key is changed. It needs <c>cardFormat</c>, <c>cardWrites</c> and <c>readerScan</c> in <c>hil.settings.json</c>, an Elatec
    /// reader that is found (<c>readerKind</c> <c>elatec</c> or <c>auto</c>) and a DESFire card that you can spare on it. Every step is
    /// one attempt, and the case stops at the first that does not answer as expected, with the answer.
    /// </para>
    /// </summary>
    [Collection("HILNfc")]
    public sealed class DesfireIsoNamesElatecHardwareTests
    {
        // 16 bytes of zeros: the PICC key of a card that nobody changed (2K3DES), and the key of the new application (AES).
        private const string ZeroKey = "00000000000000000000000000000000";
        private const DESFireKeyType PiccKeyType = DESFireKeyType.DF_KEY_DES;

        private const int NdefAppId = 1;
        private const ushort DfId = 0xE110;
        private const ushort CcFileId = 0xE103;
        private const ushort NdefFileId = 0xE104;
        private static readonly byte[] DfName = Convert.FromHexString("D2760000850101");

        // The capability container of mapping version 2.0 with the NDEF file E104 of 2048 bytes (see DesfireIsoNamesHardwareTests).
        private static readonly byte[] CapabilityContainer = Convert.FromHexString("000F20003A00340406E10408000000");

        private readonly HilReaderFixture _fixture;

        /// <summary>Creates the case with the fixture that found the reader.</summary>
        /// <param name="fixture">The fixture of the collection.</param>
        public DesfireIsoNamesElatecHardwareTests(HilReaderFixture fixture)
        {
            _fixture = fixture;
        }

        /// <summary>Erases the card and builds a Type 4 tag on it with ISO names through the TWN4, then reads it back with a session of an extension.</summary>
        /// <returns>The task of the test.</returns>
        [HilCardFormatFact]
        public Task ADesfireCard_IsFormatted_AndBecomesAType4Tag_ThroughNativeFramesOfTheTwn4() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                // NewHost sets the reader that the fixture found; no reader at all is a skip.
                using var host = _fixture.NewHost();

                if (_fixture.Kind != ReaderTypes.Elatec || ReaderDevice.Instance is not ElatecNetProvider provider || !provider.IsConnected)
                {
                    throw SkipException.ForSkip("This case needs an Elatec TWN4 reader that was found (readerKind \"elatec\" or \"auto\"), with a DESFire card on it that you can spare.");
                }

                Assert.True(provider.SupportsDesfireIsoNames);

                Step("read the chip", await provider.ReadChipPublic());

                if (provider.GenericChip is not MifareDesfireChipModel)
                {
                    throw SkipException.ForSkip("The card on the reader is no DESFire card.");
                }

                // A call that asks for an authentication is answered at once: the reader creates ISO names without one. Nothing is sent
                // (the card is not touched), and this is what lets the task ask again without.
                var asked = await provider.CreateMifareDesfireApplicationWithIsoNames(
                    ZeroKey, (DESFireKeySettings)0x0F, PiccKeyType, DESFireKeyType.DF_KEY_AES, 1, NdefAppId, new DesfireIsoNames(DfId, DfName), authenticateToPICCFirst: true);
                Assert.Equal(ERROR.AuthFailure, asked.Code);

                Step("format the card", await provider.FormatDesfireCard(ZeroKey, PiccKeyType));

                var app = await provider.CreateMifareDesfireApplicationWithIsoNames(
                    ZeroKey, (DESFireKeySettings)0x0F, PiccKeyType, DESFireKeyType.DF_KEY_AES, 1, NdefAppId, new DesfireIsoNames(DfId, DfName), authenticateToPICCFirst: false);
                Step("create the application with its ISO names", app.Code, app.Message);

                // What the card says to a second creation of the same application: it exists. Nothing changes on the card.
                var again = await provider.CreateMifareDesfireApplicationWithIsoNames(
                    ZeroKey, (DESFireKeySettings)0x0F, PiccKeyType, DESFireKeyType.DF_KEY_AES, 1, NdefAppId, new DesfireIsoNames(DfId, DfName), authenticateToPICCFirst: false);
                Assert.Equal(ERROR.ProtocolConstraint, again.Code);

                var free = new DESFireAccessRights
                {
                    changeAccess = TaskAccessRights.AR_FREE,
                    readAccess = TaskAccessRights.AR_FREE,
                    writeAccess = TaskAccessRights.AR_FREE,
                    readAndWriteAccess = TaskAccessRights.AR_FREE
                };

                // An application that is not there: the card says so, and nothing is created.
                Assert.Equal(
                    ERROR.ProtocolConstraint,
                    await provider.CreateMifareDesfireFileWithIsoId(ZeroKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, free, EncryptionMode.CM_PLAIN, 7, 1, 16, CcFileId));

                Step(
                    "create the capability container file",
                    await provider.CreateMifareDesfireFileWithIsoId(ZeroKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, free, EncryptionMode.CM_PLAIN, NdefAppId, 1, CapabilityContainer.Length, CcFileId));
                Step(
                    "create the NDEF file",
                    await provider.CreateMifareDesfireFileWithIsoId(ZeroKey, DESFireKeyType.DF_KEY_AES, FileType_MifareDesfireFileType.StdDataFile, free, EncryptionMode.CM_PLAIN, NdefAppId, 2, 2048, NdefFileId));

                // The container is written with the call of the reader's own library (authenticated with key 0, which is zeros).
                Step(
                    "write the capability container",
                    await provider.WriteMiFareDESFireChipFile(ZeroKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_PLAIN, 1, NdefAppId, CapabilityContainer));

                // The way an NFC reader finds it: by the DF name, then the files by their ISO file IDs.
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
            });

        /// <summary>
        /// Runs the five tasks of the preset "NFC Type 4 tag" (<c>Type4TagPreset</c>) one after the other on a formatted card through a TWN4,
        /// as the task dialog would run them, and reads the tag back with a session. <b>It erases the card</b> (it formats it first), and
        /// the last task makes the capability container read-only (the key 0 can still change that).
        /// </summary>
        /// <returns>The task of the test.</returns>
        [HilCardFormatFact]
        public Task ThePresetTasks_BuildAType4Tag_OnAFormattedCard_ThroughATwn4() =>
            StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                using var host = _fixture.NewHost();

                if (_fixture.Kind != ReaderTypes.Elatec || ReaderDevice.Instance is not ElatecNetProvider provider || !provider.IsConnected)
                {
                    throw SkipException.ForSkip("This case needs an Elatec TWN4 reader that was found (readerKind \"elatec\" or \"auto\"), with a DESFire card on it that you can spare.");
                }

                Step("read the chip", await provider.ReadChipPublic());

                if (provider.GenericChip is not MifareDesfireChipModel)
                {
                    throw SkipException.ForSkip("The card on the reader is no DESFire card.");
                }

                Step("format the card", await provider.FormatDesfireCard(ZeroKey, PiccKeyType));

                var tasks = Type4TagPreset.Build(0);
                var commands = new Func<Task>[]
                {
                    () => tasks[0].CreateAppCommand.ExecuteAsync(null),
                    () => tasks[1].CreateFileCommand.ExecuteAsync(null),
                    () => tasks[2].CreateFileCommand.ExecuteAsync(null),
                    () => tasks[3].WriteDataCommand.ExecuteAsync(null),
                    () => tasks[4].ChangeFileSettingsCommand.ExecuteAsync(null)
                };

                for (var i = 0; i < commands.Length; i++)
                {
                    await commands[i]();

                    Assert.True(
                        tasks[i].CurrentTaskErrorLevel == ERROR.NoError,
                        $"Task {i} ({tasks[i].SelectedTaskType}) ended {tasks[i].CurrentTaskErrorLevel}: {tasks[i].StatusText}");
                }

                // The tag reads as before: by the DF name, the container, and an NDEF file that holds no message yet.
                var opened = await host.CardAccess.OpenSessionAsync();
                Assert.True(opened.Status == CardSessionOpenStatus.Opened, $"The session was not opened: {opened.Status}.");

                using (var session = opened.Session!)
                {
                    var tag = session.Type4 ?? throw FailException.ForFailure("The session is no ISO 14443-4 session.");

                    Ok("select the application by its DF name", await tag.SelectNdefApplicationAsync());
                    Ok("select the capability container", await tag.SelectFileAsync(CcFileId));
                    var cc = await tag.ReadBinaryAsync(0, CapabilityContainer.Length);
                    Ok("read the capability container", cc);
                    Assert.Equal(Convert.ToHexString(CapabilityContainer), Convert.ToHexString(cc.Data.Span));
                    Ok("select the NDEF file", await tag.SelectFileAsync(NdefFileId));
                    var length = await tag.ReadBinaryAsync(0, 2);
                    Ok("read the length of the NDEF message", length);
                    Assert.Equal("0000", Convert.ToHexString(length.Data.Span));
                }

                // The last task closed the container: a write with key 0 is refused now, and the container is what it was.
                var refused = await provider.WriteMiFareDESFireChipFile(ZeroKey, DESFireKeyType.DF_KEY_AES, 0, EncryptionMode.CM_PLAIN, 1, NdefAppId, new byte[] { 0x00, 0x0F });
                Assert.NotEqual(ERROR.NoError, refused);

                var again = await host.CardAccess.OpenSessionAsync();
                Assert.True(again.Status == CardSessionOpenStatus.Opened, $"The session was not opened: {again.Status}.");

                using var second = again.Session!;
                var secondTag = second.Type4 ?? throw FailException.ForFailure("The session is no ISO 14443-4 session.");
                Ok("select the application again", await secondTag.SelectNdefApplicationAsync());
                Ok("select the capability container again", await secondTag.SelectFileAsync(CcFileId));
                var unchanged = await secondTag.ReadBinaryAsync(0, CapabilityContainer.Length);
                Ok("read the capability container again", unchanged);
                Assert.Equal(Convert.ToHexString(CapabilityContainer), Convert.ToHexString(unchanged.Data.Span));
            });

        private static void Step(string what, ERROR answer, string? detail = null) =>
            Assert.True(answer == ERROR.NoError, $"Step '{what}' answered {answer}{(string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})")}.");

        private static void Ok(string what, CardIoResult result) =>
            Assert.True(result.IsOk, $"Step '{what}' answered {result.Status} (status word {result.StatusWord:X4}).");
    }
}
