#nullable enable
using System;
using System.Threading.Tasks;

using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.Tasks;

using Xunit;

namespace RFiDGear.Tests.Reader
{
    /// <summary>
    /// The TWN4 creates an application and a file with ISO names through native frames of <c>ISO14443_4_Tdx</c> (the reader has no call for
    /// it), without authentication: what goes out, in which order, that nothing goes out that cannot be sent, that every frame goes once,
    /// and what each answer of the card ends as. The tag is in memory (<see cref="Type4TestReader"/>).
    /// </summary>
    public class ElatecDesfireIsoNamesTests
    {
        private const string SelectPicc = "5A000000";
        private const string CreateNdefApplication = "CA0100000F2110E1D2760000850101";
        private const string SelectApplication1 = "5A010000";
        private const string CreateCcFile = "CD0103E100EEEE0F0000";

        private static readonly DesfireIsoNames NdefNames = new DesfireIsoNames(0xE110, Convert.FromHexString("D2760000850101"));

        private static readonly DESFireKeySettings FreeCreate = DESFireKeySettings.Default | DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey;

        private static DESFireAccessRights Free() => new DESFireAccessRights
        {
            readAccess = TaskAccessRights.AR_FREE,
            writeAccess = TaskAccessRights.AR_FREE,
            readAndWriteAccess = TaskAccessRights.AR_FREE,
            changeAccess = TaskAccessRights.AR_FREE
        };

        private static byte[] Status(byte status) => new[] { status };

        // A call that keeps the lock of the port makes the next call wait for ever: every call is bounded, so that it fails the test instead
        // (a mutant that never released the lock hung a whole run for an hour and a half).
        private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(10);

        private static Task<OperationResult> CreateApplication(Type4TestReader reader, bool authenticate = false, int appId = 1, int keys = 1, DesfireIsoNames? names = null) =>
            reader.CreateMifareDesfireApplicationWithIsoNames("00112233445566778899AABBCCDDEEFF", FreeCreate, DESFireKeyType.DF_KEY_DES, DESFireKeyType.DF_KEY_DES, keys, appId, names ?? NdefNames, authenticate)
                .WaitAsync(CallLimit);

        private static Task<ERROR> CreateFile(
            Type4TestReader reader, int appId = 1, int fileNo = 1, int size = 15, ushort isoId = 0xE103, FileType_MifareDesfireFileType type = FileType_MifareDesfireFileType.StdDataFile) =>
            reader.CreateMifareDesfireFileWithIsoId("00112233445566778899AABBCCDDEEFF", DESFireKeyType.DF_KEY_DES, type, Free(), EncryptionMode.CM_PLAIN, appId, fileNo, size, isoId)
                .WaitAsync(CallLimit);

        // ---- The application ----

        [Fact]
        public void TheTwn4_CanCreateIsoNames()
        {
            Assert.True(new Type4TestReader().SupportsDesfireIsoNames);
        }

        [Fact]
        public async Task AnApplicationWithIsoNames_IsCreatedAfterTheCardWasSelectedAtThePiccLevel_EachFrameOnce()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            var result = await CreateApplication(reader);

            Assert.Equal(ERROR.NoError, result.Code);
            Assert.False(result.WasAuthenticated);
            Assert.Equal(new[] { SelectPicc, CreateNdefApplication }, reader.Frames);
            Assert.Equal(1, reader.Searches);
        }

        [Fact]
        public async Task WhenTheCallAsksForAnAuthentication_NothingIsSent_AndTheAnswerLetsTheTaskAskAgainWithout()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            var result = await CreateApplication(reader, authenticate: true);

            Assert.Equal(ERROR.AuthFailure, result.Code);
            Assert.Empty(reader.Frames);
            Assert.Equal(0, reader.Searches);   // not even the antenna is looked at
        }

        [Fact]
        public async Task TheKeyThatWasGiven_NeverReachesTheCard()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            await CreateApplication(reader);
            await CreateFile(reader);

            Assert.DoesNotContain(reader.Frames, frame => frame.Contains("00112233", StringComparison.Ordinal) || frame.Contains("AABBCCDD", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(0, 1)]       // the card itself
        [InlineData(0x1000000, 1)]
        [InlineData(1, 0)]
        [InlineData(1, 15)]
        public async Task ValuesThatCannotBeSent_EndAsAConstraint_BeforeTheAntennaIsLookedAt(int appId, int keys)
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            var result = await CreateApplication(reader, appId: appId, keys: keys);

            Assert.Equal(ERROR.ProtocolConstraint, result.Code);
            Assert.Empty(reader.Frames);
            Assert.Equal(0, reader.Searches);
        }

        [Fact]
        public async Task NamesThatCannotBeUsed_AreRefusedByTheBaseClass_AndNothingIsSent()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            var result = await CreateApplication(reader, names: new DesfireIsoNames(0x3F00, null));

            Assert.Equal(ERROR.ProtocolConstraint, result.Code);
            Assert.Empty(reader.Frames);
            Assert.Equal(0, reader.Searches);
        }

        [Fact]
        public async Task AReaderThatIsNotConnected_EndsAsATransportError_AndNothingIsSent()
        {
            var reader = new Type4TestReader(_ => Status(0x00)) { Connected = false };

            Assert.Equal(ERROR.TransportError, (await CreateApplication(reader)).Code);
            Assert.Equal(ERROR.TransportError, await CreateFile(reader));
            Assert.Empty(reader.Frames);
            Assert.Equal(0, reader.Searches);
        }

        [Fact]
        public async Task WithNoCardOnTheAntenna_BothEndAsATransportError_AndNothingIsSent()
        {
            var reader = new Type4TestReader(_ => Status(0x00)) { TagOnReader = false };

            Assert.Equal(ERROR.TransportError, (await CreateApplication(reader)).Code);
            Assert.Equal(ERROR.TransportError, await CreateFile(reader));
            Assert.Empty(reader.Frames);
        }

        [Theory]
        [InlineData(false, 0x20, false)]   // an ISO 14443-B or other tag
        [InlineData(true, 0x08, false)]    // a MIFARE Classic: SAK 08 has no ISO 14443-4 bit
        [InlineData(true, 0x00, false)]    // an Ultralight
        [InlineData(true, null, false)]    // the reader gave no SAK: that is not guessed
        [InlineData(true, 0x20, true)]     // a DESFire card
        [InlineData(true, 0x28, true)]     // a card that talks ISO 14443-4 and is a Classic as well (a SmartMX or a Plus)
        public async Task OnlyATagThatTalksIso14443_4_IsSentAnything(bool iso14443A, int? sak, bool sends)
        {
            var reader = new Type4TestReader(_ => Status(0x00)) { IsIso14443A = iso14443A, Sak = sak == null ? null : (byte)sak };

            var application = await CreateApplication(reader);
            var file = await CreateFile(reader);

            Assert.Equal(sends ? ERROR.NoError : ERROR.ProtocolConstraint, application.Code);
            Assert.Equal(sends ? ERROR.NoError : ERROR.ProtocolConstraint, file);
            Assert.Equal(sends ? 4 : 0, reader.Frames.Count);
        }

        [Theory]
        [InlineData(0xAE, ERROR.AuthFailure)]            // the card wants the master key: that is for the task to say
        [InlineData(0x9D, ERROR.AuthFailure)]
        [InlineData(0xDE, ERROR.ProtocolConstraint)]     // the application exists
        [InlineData(0x0E, ERROR.ProtocolConstraint)]     // the card is full
        [InlineData(0x9E, ERROR.ProtocolConstraint)]
        [InlineData(0xCA, ERROR.Unknown)]
        [InlineData(0x91, ERROR.Unknown)]
        public async Task WhatTheCardSaysToTheCreation_IsTheErrorOfTheCall_AndTheFrameIsNotRepeated(int status, ERROR expected)
        {
            var reader = new Type4TestReader(frame => frame[0] == 0xCA ? Status((byte)status) : Status(0x00));

            var result = await CreateApplication(reader);

            Assert.Equal(expected, result.Code);
            Assert.Equal(new[] { SelectPicc, CreateNdefApplication }, reader.Frames);
        }

        [Fact]
        public async Task WhenTheSelectIsRefused_TheApplicationIsNotCreated()
        {
            var reader = new Type4TestReader(_ => Status(0xAE));

            var result = await CreateApplication(reader);

            Assert.Equal(ERROR.AuthFailure, result.Code);
            Assert.Equal(new[] { SelectPicc }, reader.Frames);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public async Task AnAnswerThatIsMissing_OrEmpty_OrAnExceptionOfTheReader_IsATransportError_AndNothingIsRepeated(int kind)
        {
            var reader = new Type4TestReader(_ => kind == 0 ? null! : Array.Empty<byte>());

            Assert.Equal(ERROR.TransportError, (await CreateApplication(reader)).Code);
            Assert.Single(reader.Frames);

            var throwing = new Type4TestReader(_ => Status(0x00)) { ExchangeThrows = new InvalidOperationException("text of the reader with 0123456789ABCDEF") };

            Assert.Equal(ERROR.TransportError, (await CreateApplication(throwing)).Code);
            Assert.Single(throwing.Frames);
        }

        [Fact]
        public async Task ASearchThatThrows_IsATransportError()
        {
            var reader = new Type4TestReader(_ => Status(0x00)) { SearchThrows = new TimeoutException() };

            Assert.Equal(ERROR.TransportError, (await CreateApplication(reader)).Code);
            Assert.Equal(ERROR.TransportError, await CreateFile(reader));
            Assert.Empty(reader.Frames);
        }

        [Fact]
        public async Task TheResultOfAFailure_HoldsNoTextOfTheReaderException()
        {
            var reader = new Type4TestReader(_ => Status(0x00)) { ExchangeThrows = new InvalidOperationException("secret-text-0123456789ABCDEF") };

            var result = await CreateApplication(reader);

            Assert.DoesNotContain("secret", result.Message ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", result.Details ?? string.Empty, StringComparison.Ordinal);
        }

        // ---- The file ----

        [Fact]
        public async Task AFileWithAnIsoId_IsCreatedInTheSelectedApplication_EachFrameOnce()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            var result = await CreateFile(reader);

            Assert.Equal(ERROR.NoError, result);
            Assert.Equal(new[] { SelectApplication1, CreateCcFile }, reader.Frames);
            Assert.Equal(1, reader.Searches);
        }

        [Fact]
        public async Task ABackupFile_UsesItsOwnCommand()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            Assert.Equal(ERROR.NoError, await CreateFile(reader, appId: 2, fileNo: 4, size: 32, isoId: 0xE105, type: FileType_MifareDesfireFileType.BackupFile));
            Assert.Equal(new[] { "5A020000", "CB0405E100EEEE200000" }, reader.Frames);
        }

        [Fact]
        public async Task AnApplicationThatIsNotThere_IsAConstraint_AndTheFileIsNotCreated()
        {
            var reader = new Type4TestReader(_ => Status(0xA0));

            Assert.Equal(ERROR.ProtocolConstraint, await CreateFile(reader));
            Assert.Equal(new[] { SelectApplication1 }, reader.Frames);
        }

        [Fact]
        public async Task AnApplicationThatWantsItsMasterKey_IsAnAuthFailure_AndTheFrameIsNotRepeated()
        {
            var reader = new Type4TestReader(frame => frame[0] == 0xCD ? Status(0xAE) : Status(0x00));

            Assert.Equal(ERROR.AuthFailure, await CreateFile(reader));
            Assert.Equal(new[] { SelectApplication1, CreateCcFile }, reader.Frames);
        }

        [Theory]
        [InlineData(0, 1, 15, 0xE103)]            // the card itself
        [InlineData(1, 32, 15, 0xE103)]
        [InlineData(1, 1, 0, 0xE103)]
        [InlineData(1, 1, 15, 0x3F00)]
        [InlineData(1, 1, 15, 0x0000)]
        public async Task ValuesThatCannotBeSent_ForAFile_EndAsAConstraint_BeforeTheAntennaIsLookedAt(int appId, int fileNo, int size, int isoId)
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            Assert.Equal(ERROR.ProtocolConstraint, await CreateFile(reader, appId: appId, fileNo: fileNo, size: size, isoId: (ushort)isoId));
            Assert.Empty(reader.Frames);
            Assert.Equal(0, reader.Searches);
        }

        [Fact]
        public async Task AFileThatIsNeitherStandardNorBackup_IsRefusedByTheBaseClass()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            Assert.Equal(ERROR.ProtocolConstraint, await CreateFile(reader, type: FileType_MifareDesfireFileType.ValueFile));
            Assert.Empty(reader.Frames);
        }

        // ---- The port ----

        [Fact]
        public async Task TheCallsWaitForTheLockOfThePort_AndLetGoOfItAfterwards()
        {
            var reader = new Type4TestReader(_ => Status(0x00));

            Assert.True(await reader.PortLock.WaitAsync(CallLimit));

            var application = CreateApplication(reader);
            var file = CreateFile(reader);

            await Task.Delay(150);

            Assert.False(application.IsCompleted);
            Assert.False(file.IsCompleted);
            Assert.Empty(reader.Frames);

            reader.PortLock.Release();

            Assert.Equal(ERROR.NoError, (await application).Code);
            Assert.Equal(ERROR.NoError, await file);
            Assert.Equal(1, reader.PortLock.CurrentCount);
            Assert.Equal(4, reader.Frames.Count);
        }

        [Fact]
        public async Task EveryEndOfTheCall_LetsGoOfTheLockOfThePort()
        {
            var failing = new Type4TestReader(_ => Status(0xAE)) { ExchangeThrows = new InvalidOperationException() };

            await CreateApplication(failing);
            await CreateApplication(failing, authenticate: true);
            await CreateApplication(failing, appId: 0);
            await CreateFile(failing);
            await CreateFile(failing, fileNo: 99);

            Assert.Equal(1, failing.PortLock.CurrentCount);
        }
    }
}
