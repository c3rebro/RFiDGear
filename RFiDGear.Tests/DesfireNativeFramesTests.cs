#nullable enable
using System;

using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.Tasks;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The native DESFire frames that the TWN4 sends for an application and a file with ISO names (<see cref="DesfireNativeFrames"/>):
    /// the three that were sent to a real EV3 in the S3 spike are pinned byte for byte, and everything that cannot be sent is refused
    /// before a frame exists.
    /// </summary>
    public class DesfireNativeFramesTests
    {
        private static readonly byte[] NdefDfName = Convert.FromHexString("D2760000850101");

        private static DESFireAccessRights Rights(TaskAccessRights readWrite, TaskAccessRights change, TaskAccessRights read, TaskAccessRights write) =>
            new DESFireAccessRights { readAndWriteAccess = readWrite, changeAccess = change, readAccess = read, writeAccess = write };

        private static DESFireAccessRights Free() => Rights(TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE);

        private static string Hex(byte[] frame) => Convert.ToHexString(frame);

        private static string Application(int appId, DESFireKeySettings settings, DESFireKeyType type, int keys, ushort? fileId, byte[]? dfName)
        {
            Assert.True(DesfireNativeFrames.TryCreateApplication(appId, settings, type, keys, new DesfireIsoNames(fileId, dfName), out var frame));

            return Hex(frame);
        }

        // ---- What was sent to a real card ----

        [Fact]
        public void TheApplicationOfAType4Tag_IsTheFrameThatCreatedItOnAnEv3()
        {
            var settings = DESFireKeySettings.Default | DESFireKeySettings.AllowFreeCreateDeleteWithoutMasterKey;

            Assert.Equal(0x0F, (byte)settings);
            Assert.Equal("CA010000" + "0F" + "21" + "10E1" + "D2760000850101", Application(1, settings, DESFireKeyType.DF_KEY_DES, 1, 0xE110, NdefDfName));
        }

        [Fact]
        public void TheTwoFilesOfAType4Tag_AreTheFramesThatCreatedThemOnAnEv3()
        {
            Assert.True(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, EncryptionMode.CM_PLAIN, Free(), 15, out var cc));
            Assert.True(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 2, 0xE104, EncryptionMode.CM_PLAIN, Free(), 2048, out var ndef));

            Assert.Equal("CD0103E100EEEE0F0000", Hex(cc));
            Assert.Equal("CD0204E100EEEE000800", Hex(ndef));
        }

        [Theory]
        [InlineData(0, "5A000000")]
        [InlineData(1, "5A010000")]
        [InlineData(0x010203, "5A030201")]
        [InlineData(0xFFFFFF, "5AFFFFFF")]
        public void SelectingAnApplication_IsTheCommandAndTheNumberLeastSignificantByteFirst(int appId, string expected)
        {
            Assert.True(DesfireNativeFrames.TrySelectApplication(appId, out var frame));
            Assert.Equal(expected, Hex(frame));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(0x1000000)]
        public void ANumberThatDoesNotFitInThreeBytes_IsNotSelected(int appId)
        {
            Assert.False(DesfireNativeFrames.TrySelectApplication(appId, out var frame));
            Assert.Empty(frame);
        }

        // ---- The application ----

        [Fact]
        public void TheNumberOfTheApplication_IsThreeBytes_LeastSignificantFirst()
        {
            Assert.StartsWith("CA563412", Application(0x123456, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, 0xE110, null), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(DESFireKeyType.DF_KEY_DES, 1, "21")]       // the method is the top two bits, ISO file IDs are bit 5, the number of keys the low four
        [InlineData(DESFireKeyType.DF_KEY_3K3DES, 3, "63")]
        [InlineData(DESFireKeyType.DF_KEY_AES, 1, "A1")]
        [InlineData(DESFireKeyType.DF_KEY_AES, 14, "AE")]
        public void TheSecondKeySettingsByte_HoldsTheMethodTheIsoBitAndTheNumberOfKeys(DESFireKeyType type, int keys, string expected)
        {
            Assert.Equal(expected, Application(1, DESFireKeySettings.Default, type, keys, 0xE110, null).Substring(10, 2));
        }

        [Theory]
        [InlineData(DESFireKeySettings.Default, "0B")]
        [InlineData(DESFireKeySettings.ChangeKeyFrozen, "F0")]
        [InlineData(DESFireKeySettings.ChangeKeyWithTargetedKeyNumber | DESFireKeySettings.AllowChangeMasterKey, "E1")]
        public void TheFirstKeySettingsByte_GoesToTheCardAsItIs(DESFireKeySettings settings, string expected)
        {
            Assert.Equal(expected, Application(1, settings, DESFireKeyType.DF_KEY_DES, 1, 0xE110, null).Substring(8, 2));
        }

        [Fact]
        public void TheIsoIdIsLeastSignificantFirst_AndTheDfNameFollowsIt_Whole()
        {
            var sixteen = new byte[16];

            for (var i = 0; i < sixteen.Length; i++)
            {
                sixteen[i] = (byte)(0xA0 + i);
            }

            var frame = Application(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, 0x1234, sixteen);

            Assert.Equal("CA010000" + "0B" + "21" + "3412" + Convert.ToHexString(sixteen), frame);
        }

        [Fact]
        public void WithoutADfName_TheFrameEndsWithTheIsoId()
        {
            Assert.Equal("CA010000" + "0B" + "21" + "10E1", Application(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, 0xE110, null));
        }

        [Fact]
        public void TheDfNameIsCopied_NotTakenByReference()
        {
            var name = (byte[])NdefDfName.Clone();
            var names = new DesfireIsoNames(0xE110, name);

            Assert.True(DesfireNativeFrames.TryCreateApplication(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, names, out var first));

            name[0] = 0x00;

            Assert.True(DesfireNativeFrames.TryCreateApplication(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, names, out var second));
            Assert.Equal(first, second);
        }

        [Theory]
        [InlineData(0, 1, 0xE110, 7)]            // 0 is the card itself
        [InlineData(-1, 1, 0xE110, 7)]
        [InlineData(0x1000000, 1, 0xE110, 7)]    // not 3 bytes
        [InlineData(1, 0, 0xE110, 7)]            // no keys
        [InlineData(1, 15, 0xE110, 7)]           // the count has 4 bits and the card allows 14
        [InlineData(1, 1, 0x3F00, 7)]            // the master file
        [InlineData(1, 1, 0xFFFF, 7)]
        [InlineData(1, 1, 0x0000, 7)]
        [InlineData(1, 1, 0xE110, 0)]            // an empty DF name
        [InlineData(1, 1, 0xE110, 17)]           // longer than 16
        public void WhatCannotBeSent_IsRefusedBeforeAFrameIsBuilt(int appId, int keys, int fileId, int nameLength)
        {
            var names = new DesfireIsoNames((ushort)fileId, new byte[nameLength]);

            Assert.False(DesfireNativeFrames.TryCreateApplication(appId, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, keys, names, out var frame));
            Assert.Empty(frame);
        }

        [Fact]
        public void ANameWithoutAnIsoId_AndAMethodThatTheCardDoesNotKnow_AreRefused()
        {
            Assert.False(DesfireNativeFrames.TryCreateApplication(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, new DesfireIsoNames(null, NdefDfName), out _));
            Assert.False(DesfireNativeFrames.TryCreateApplication(1, DESFireKeySettings.Default, DESFireKeyType.DF_KEY_DES, 1, new DesfireIsoNames(null, null), out _));
            Assert.False(DesfireNativeFrames.TryCreateApplication(1, DESFireKeySettings.Default, (DESFireKeyType)5, 1, new DesfireIsoNames(0xE110, null), out _));
        }

        // ---- The file ----

        [Fact]
        public void TheAccessRights_AreReadWriteAndChangeFirst_ThenReadAndWrite()
        {
            Assert.True(DesfireNativeFrames.TryCreateDataFile(
                FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, EncryptionMode.CM_PLAIN,
                Rights(TaskAccessRights.AR_KEY1, TaskAccessRights.AR_KEY2, TaskAccessRights.AR_KEY3, TaskAccessRights.AR_KEY4), 16, out var frame));

            Assert.Equal("CD0103E100" + "12" + "34" + "100000", Hex(frame));
        }

        [Theory]
        [InlineData(EncryptionMode.CM_PLAIN, "00")]
        [InlineData(EncryptionMode.CM_MAC, "01")]
        [InlineData(EncryptionMode.CM_ENCRYPT, "03")]
        public void TheCommunicationMode_IsTheByteThatTheCardKnows(EncryptionMode mode, string expected)
        {
            Assert.True(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, mode, Free(), 16, out var frame));
            Assert.Equal(expected, Hex(frame).Substring(8, 2));
        }

        [Theory]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, "CD")]
        [InlineData(FileType_MifareDesfireFileType.BackupFile, "CB")]
        public void AStandardFileAndABackupFile_DifferInTheCommandOnly(FileType_MifareDesfireFileType type, string expected)
        {
            Assert.True(DesfireNativeFrames.TryCreateDataFile(type, 3, 0xE105, EncryptionMode.CM_PLAIN, Free(), 16, out var frame));
            Assert.Equal(expected + "0305E100EEEE100000", Hex(frame));
        }

        [Theory]
        [InlineData(1, "010000")]
        [InlineData(0x0102, "020100")]
        [InlineData(0x010203, "030201")]
        [InlineData(0xFFFFFF, "FFFFFF")]
        public void TheSizeIsThreeBytes_LeastSignificantFirst(int size, string expected)
        {
            Assert.True(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 0, 0xE103, EncryptionMode.CM_PLAIN, Free(), size, out var frame));
            Assert.Equal(expected, Hex(frame).Substring(14));
        }

        [Theory]
        [InlineData(FileType_MifareDesfireFileType.ValueFile, 1, 0xE103, 16)]       // a value file has no ISO file ID here
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, -1, 0xE103, 16)]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 32, 0xE103, 16)]    // an application holds 32 files, 0 to 31
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 1, 0x3FFF, 16)]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 1, 0x0000, 16)]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, 0)]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, -5)]
        [InlineData(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, 0x1000000)]
        public void WhatCannotBeSent_ForAFile_IsRefusedBeforeAFrameIsBuilt(FileType_MifareDesfireFileType type, int fileNo, int isoFileId, int size)
        {
            Assert.False(DesfireNativeFrames.TryCreateDataFile(type, fileNo, (ushort)isoFileId, EncryptionMode.CM_PLAIN, Free(), size, out var frame));
            Assert.Empty(frame);
        }

        [Fact]
        public void AModeThatTheCardDoesNotKnow_AndARightThatIsNoKeyNumber_AreRefused()
        {
            Assert.False(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, EncryptionMode.CM_UNKNOWN, Free(), 16, out _));
            Assert.False(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, (EncryptionMode)2, Free(), 16, out _));

            var broken = new[]
            {
                Rights((TaskAccessRights)16, TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE),
                Rights(TaskAccessRights.AR_FREE, (TaskAccessRights)(-1), TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE),
                Rights(TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, (TaskAccessRights)99, TaskAccessRights.AR_FREE),
                Rights(TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, TaskAccessRights.AR_FREE, (TaskAccessRights)16)
            };

            foreach (var rights in broken)
            {
                Assert.False(DesfireNativeFrames.TryCreateDataFile(FileType_MifareDesfireFileType.StdDataFile, 1, 0xE103, EncryptionMode.CM_PLAIN, rights, 16, out _));
            }
        }

        // ---- What the card answers ----

        [Theory]
        [InlineData(0x00, ERROR.NoError)]
        [InlineData(0xAE, ERROR.AuthFailure)]                // it wants an authentication
        [InlineData(0x9D, ERROR.AuthFailure)]                // it refuses the access
        [InlineData(0xDE, ERROR.ProtocolConstraint)]         // it exists already
        [InlineData(0x0E, ERROR.ProtocolConstraint)]         // out of memory
        [InlineData(0xEE, ERROR.ProtocolConstraint)]
        [InlineData(0xA0, ERROR.ProtocolConstraint)]         // no such application
        [InlineData(0xF0, ERROR.ProtocolConstraint)]
        [InlineData(0x7E, ERROR.ProtocolConstraint)]
        [InlineData(0x9E, ERROR.ProtocolConstraint)]
        [InlineData(0x1C, ERROR.ProtocolConstraint)]
        [InlineData(0xBE, ERROR.ProtocolConstraint)]
        [InlineData(0xCE, ERROR.ProtocolConstraint)]         // too many applications
        [InlineData(0xAF, ERROR.Unknown)]                    // more frames: no create command says that
        [InlineData(0xCA, ERROR.Unknown)]
        [InlineData(0x91, ERROR.Unknown)]                    // an ISO status word is not a native status
        [InlineData(0xFF, ERROR.Unknown)]
        public void TheStatusByteOfTheCard_IsTurnedIntoOneErrorEachTimeAndNeverGuessedAt(int status, ERROR expected)
        {
            Assert.Equal(expected, DesfireNativeFrames.ErrorOf((byte)status));
        }
    }
}
