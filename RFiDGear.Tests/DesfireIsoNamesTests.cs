#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.ReaderProviders;
using RFiDGear.Infrastructure.Tasks;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The ISO names of a DESFire application and file (the DF ID and DF name of an application, the ISO file ID of a file), which an NFC
    /// Forum Type 4 tag has: what can be typed, what can be used, and that a reader is asked only with names that can.
    /// </summary>
    public class DesfireIsoNamesTests
    {
        private static readonly byte[] NdefDfName = Convert.FromHexString("D2760000850101");

        [Fact]
        public void TheNamesOfAType4Tag_AreUsable_ForTheApplicationAndTheFile()
        {
            Assert.Equal(DesfireIsoNamesProblem.None, new DesfireIsoNames(0xE110, NdefDfName).Check(forApplication: true));
            Assert.Equal(DesfireIsoNamesProblem.None, new DesfireIsoNames(0xE103, null).Check(forApplication: false));
            Assert.Equal(DesfireIsoNamesProblem.None, new DesfireIsoNames(0xE110, null).Check(forApplication: true));
        }

        [Fact]
        public void WithoutAnIsoFileId_NothingIsUsable_NotEvenADfName()
        {
            Assert.Equal(DesfireIsoNamesProblem.FileIdMissing, new DesfireIsoNames(null, NdefDfName).Check(forApplication: true));
            Assert.Equal(DesfireIsoNamesProblem.FileIdMissing, new DesfireIsoNames(null, null).Check(forApplication: true));
            Assert.Equal(DesfireIsoNamesProblem.FileIdMissing, new DesfireIsoNames(null, null).Check(forApplication: false));
            Assert.True(new DesfireIsoNames(null, null).IsEmpty);
            Assert.False(new DesfireIsoNames(0xE110, null).IsEmpty);
            Assert.False(new DesfireIsoNames(null, NdefDfName).IsEmpty);
        }

        [Theory]
        [InlineData((ushort)0x0000)]
        [InlineData((ushort)0xFFFF)]
        [InlineData((ushort)0x3F00)]
        [InlineData((ushort)0x3FFF)]
        public void TheIsoIdsThatIso7816Keeps_AreNeverUsable(ushort fileId)
        {
            Assert.True(DesfireIsoNames.IsReserved(fileId));
            Assert.Equal(DesfireIsoNamesProblem.FileIdReserved, new DesfireIsoNames(fileId, null).Check(forApplication: true));
            Assert.Equal(DesfireIsoNamesProblem.FileIdReserved, new DesfireIsoNames(fileId, null).Check(forApplication: false));
        }

        [Theory]
        [InlineData((ushort)0x0001)]
        [InlineData((ushort)0x3F01)]
        [InlineData((ushort)0xE103)]
        [InlineData((ushort)0xFFFE)]
        public void AnyOtherIsoId_IsUsable(ushort fileId)
        {
            Assert.False(DesfireIsoNames.IsReserved(fileId));
            Assert.Equal(DesfireIsoNamesProblem.None, new DesfireIsoNames(fileId, null).Check(forApplication: false));
        }

        [Theory]
        [InlineData(0, "DfNameLength")]
        [InlineData(1, "None")]
        [InlineData(16, "None")]
        [InlineData(17, "DfNameLength")]
        public void ADfName_HasOneToSixteenBytes(int length, string expected)
        {
            Assert.Equal(16, DesfireIsoNames.MaxDfNameLength);
            Assert.Equal(expected, new DesfireIsoNames(0xE110, new byte[length]).Check(forApplication: true).ToString());
        }

        [Fact]
        public void AFile_HasNoDfName()
        {
            Assert.Equal(DesfireIsoNamesProblem.DfNameOnAFile, new DesfireIsoNames(0xE103, NdefDfName).Check(forApplication: false));
        }

        [Theory]
        [InlineData("E104", (ushort)0xE104)]
        [InlineData("e104", (ushort)0xE104)]
        [InlineData("0xE104", (ushort)0xE104)]
        [InlineData("0XE104", (ushort)0xE104)]
        [InlineData(" E1 04 ", (ushort)0xE104)]
        [InlineData("0001", (ushort)0x0001)]
        public void AnIsoFileId_IsTwoBytesOfHexadecimalDigits(string text, ushort expected)
        {
            Assert.True(DesfireIsoNames.TryParseFileId(text, out var fileId));
            Assert.Equal(expected, fileId);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("E1")]
        [InlineData("E10")]
        [InlineData("E1040")]
        [InlineData("E10400")]
        [InlineData("E10G")]
        [InlineData("E10 G")]
        [InlineData("0x")]
        [InlineData("-E104")]
        public void AnythingElse_IsNoIsoFileId(string? text)
        {
            Assert.False(DesfireIsoNames.TryParseFileId(text, out var fileId));
            Assert.Equal(0, fileId);
        }

        [Fact]
        public void ADfName_IsWholeBytesOfHexadecimalDigits()
        {
            Assert.True(DesfireIsoNames.TryParseDfName("D2760000850101", out var name));
            Assert.Equal(NdefDfName, name);
            Assert.True(DesfireIsoNames.TryParseDfName("0xD2 76 00 00 85 01 01", out var spaced));
            Assert.Equal(NdefDfName, spaced);

            Assert.False(DesfireIsoNames.TryParseDfName("D276000085010", out _));
            Assert.False(DesfireIsoNames.TryParseDfName("D2760000850101Z", out _));
            Assert.False(DesfireIsoNames.TryParseDfName("", out _));
            Assert.False(DesfireIsoNames.TryParseDfName(null, out _));
        }

        [Fact]
        public void TheNames_AreCopiedOnTheWayIn_AndOnTheWayOut()
        {
            var given = new byte[] { 1, 2, 3 };
            var names = new DesfireIsoNames(0xE110, given);

            given[0] = 9;
            var read = names.DfName!;
            read[1] = 9;

            Assert.Equal(new byte[] { 1, 2, 3 }, names.DfName);
        }

        [Fact]
        public void TheTextOfTheNames_HasTheIdAndTheLengthOfTheDfName_NeverTheName()
        {
            Assert.Equal("ID E110, DF name of 7 bytes", new DesfireIsoNames(0xE110, NdefDfName).ToString());
            Assert.Equal("ID none, DF name of 0 bytes", new DesfireIsoNames(null, null).ToString());
            Assert.DoesNotContain("D276", new DesfireIsoNames(0xE110, NdefDfName).ToString(), StringComparison.Ordinal);
        }

        // A reader that can create ISO names and records what it was asked to do, or one that cannot.
        private sealed class IsoReader : LibLogicalAccessProvider
        {
            public IsoReader(bool supports) => Supports = supports;

            public bool Supports { get; }

            public override bool SupportsDesfireIsoNames => Supports;

            public List<string> Asked { get; } = new List<string>();

            internal override Task<OperationResult> CreateDesfireApplicationWithIsoNamesAsync(
                string _piccMasterKey, DESFireKeySettings _keySettingsTarget, DESFireKeyType _keyTypePiccMasterKey,
                DESFireKeyType _keyTypeTargetApplication, int _maxNbKeys, int _appID, DesfireIsoNames _isoNames, bool authenticateToPICCFirst)
            {
                Asked.Add($"app {_appID} {_isoNames} auth={authenticateToPICCFirst} key={_piccMasterKey}/{_keyTypePiccMasterKey} settings={_keySettingsTarget} app key={_keyTypeTargetApplication} x{_maxNbKeys}");

                return Task.FromResult(OperationResult.Success());
            }

            internal override Task<ERROR> CreateDesfireFileWithIsoIdAsync(
                string _appMasterKey, DESFireKeyType _keyTypeAppMasterKey, FileType_MifareDesfireFileType _fileType, DESFireAccessRights _accessRights,
                EncryptionMode _encMode, int _appID, int _fileNo, int _fileSize, ushort _isoFileId)
            {
                Asked.Add($"file {_appID}/{_fileNo} {_fileType} {_fileSize} {_isoFileId:X4} key={_appMasterKey}/{_keyTypeAppMasterKey} mode={_encMode} rights={_accessRights.Equals(default(DESFireAccessRights))}");

                return Task.FromResult(ERROR.NoError);
            }
        }

        private static Task<OperationResult> CreateApp(ReaderDevice reader, DesfireIsoNames names, bool authenticate = true) =>
            reader.CreateMifareDesfireApplicationWithIsoNames("00", DESFireKeySettings.Default, DESFireKeyType.DF_KEY_AES, DESFireKeyType.DF_KEY_AES, 3, 1, names, authenticate);

        private static Task<ERROR> CreateFile(ReaderDevice reader, ushort isoId, FileType_MifareDesfireFileType type = FileType_MifareDesfireFileType.StdDataFile) =>
            reader.CreateMifareDesfireFileWithIsoId("00", DESFireKeyType.DF_KEY_AES, type, new DESFireAccessRights(), EncryptionMode.CM_PLAIN, 1, 2, 15, isoId);

        [Fact]
        public async Task AReaderThatCanCreateIsoNames_IsAskedWithNamesThatAreUsable()
        {
            var reader = new IsoReader(supports: true);

            var app = await CreateApp(reader, new DesfireIsoNames(0xE110, NdefDfName), authenticate: false);
            var file = await CreateFile(reader, 0xE103);

            Assert.Equal(ERROR.NoError, app.Code);
            Assert.Equal(ERROR.NoError, file);
            Assert.Equal(
                new[]
                {
                    "app 1 ID E110, DF name of 7 bytes auth=False key=00/DF_KEY_AES settings=Default app key=DF_KEY_AES x3",
                    "file 1/2 StdDataFile 15 E103 key=00/DF_KEY_AES mode=CM_PLAIN rights=True"
                },
                reader.Asked);
        }

        [Fact]
        public async Task AReaderIsNeverAskedWithNamesThatCannotBeUsed_AndNothingIsSent()
        {
            var reader = new IsoReader(supports: true);

            foreach (var names in new[]
            {
                new DesfireIsoNames(null, NdefDfName),
                new DesfireIsoNames(0x3F00, null),
                new DesfireIsoNames(0xE110, new byte[17]),
                new DesfireIsoNames(0xE110, Array.Empty<byte>()),
            })
            {
                var result = await CreateApp(reader, names);

                Assert.Equal(ERROR.ProtocolConstraint, result.Code);
            }

            Assert.Empty(reader.Asked);
        }

        [Theory]
        [InlineData((ushort)0x0000, FileType_MifareDesfireFileType.StdDataFile)]
        [InlineData((ushort)0x3FFF, FileType_MifareDesfireFileType.BackupFile)]
        [InlineData((ushort)0xE103, FileType_MifareDesfireFileType.ValueFile)]
        [InlineData((ushort)0xE103, FileType_MifareDesfireFileType.CyclicRecordFile)]
        [InlineData((ushort)0xE103, FileType_MifareDesfireFileType.LinearRecordFile)]
        public async Task AFileWithAReservedIdOrOfAKindThatHasNone_IsNeverAskedFor(ushort isoId, FileType_MifareDesfireFileType type)
        {
            var reader = new IsoReader(supports: true);

            Assert.Equal(ERROR.ProtocolConstraint, await CreateFile(reader, isoId, type));
            Assert.Empty(reader.Asked);
        }

        [Fact]
        public async Task ABackupFile_MayHaveAnIsoId_Too()
        {
            var reader = new IsoReader(supports: true);

            Assert.Equal(ERROR.NoError, await CreateFile(reader, 0xE104, FileType_MifareDesfireFileType.BackupFile));
            Assert.Equal(new[] { "file 1/2 BackupFile 15 E104 key=00/DF_KEY_AES mode=CM_PLAIN rights=True" }, reader.Asked);
        }

        [Fact]
        public async Task AReaderThatCannotCreateIsoNames_AnswersProtocolConstraint_AndIsNotAsked()
        {
            var reader = new IsoReader(supports: false);

            Assert.False(reader.SupportsDesfireIsoNames);
            Assert.Equal(ERROR.ProtocolConstraint, (await CreateApp(reader, new DesfireIsoNames(0xE110, NdefDfName))).Code);
            Assert.Equal(ERROR.ProtocolConstraint, await CreateFile(reader, 0xE103));
            Assert.Empty(reader.Asked);
        }

        [Fact]
        public void ThePcscReader_CanCreateIsoNames()
        {
            Assert.True(new LibLogicalAccessProvider().SupportsDesfireIsoNames);
        }

        [Fact]
        public async Task NoNames_AreRefusedWithAnException()
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => CreateApp(new IsoReader(supports: true), null!));
        }
    }
}
