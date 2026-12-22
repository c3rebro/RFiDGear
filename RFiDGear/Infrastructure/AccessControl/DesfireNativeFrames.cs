#nullable enable
using System;

using RFiDGear.Infrastructure.Tasks;

namespace RFiDGear.Infrastructure.AccessControl
{
    /// <summary>
    /// The native commands of a MIFARE DESFire card (the ones that start with the command byte of the card, not an ISO APDU) that a
    /// reader without a DESFire library of its own sends as plain frames: select an application, create an application and create a
    /// file, with the ISO names of an NFC Forum Type 4 tag. Pure: no reader, no state; the Elatec provider sends what this builds and
    /// reads the answer with <see cref="ErrorOf"/>.
    /// <para>
    /// These frames carry no secure messaging. They are right for a card that is not authenticated, which is the case that the TWN4
    /// path supports (a card or an application that allows creating without its master key).
    /// </para>
    /// </summary>
    internal static class DesfireNativeFrames
    {
        private const byte SelectApplicationCommand = 0x5A;
        private const byte CreateApplicationCommand = 0xCA;
        private const byte CreateStdDataFileCommand = 0xCD;
        private const byte CreateBackupFileCommand = 0xCB;

        /// <summary>The bit of the second key settings byte that says that the application has ISO file IDs.</summary>
        private const byte IsoFileIdsBit = 0x20;

        /// <summary>The longest application number: 3 bytes.</summary>
        internal static int MaxApplicationId => 0xFFFFFF;

        /// <summary>The most keys that an application has: the second key settings byte has 4 bits for the count (and the card allows 14).</summary>
        internal static int MaxKeyCount => 14;

        /// <summary>The highest file number: an application holds 32 files, 0 to 31.</summary>
        internal static int MaxFileNumber => 31;

        /// <summary>The largest file: the size is 3 bytes.</summary>
        internal static int MaxFileSize => 0xFFFFFF;

        /// <summary>Builds the frame that selects an application (<c>5A</c>, the application number in 3 bytes, least significant first).</summary>
        /// <param name="appId">The application, 0 for the card itself (the PICC level).</param>
        /// <param name="frame">The frame.</param>
        /// <returns><see langword="false"/> when the number does not fit in 3 bytes.</returns>
        internal static bool TrySelectApplication(int appId, out byte[] frame)
        {
            frame = Array.Empty<byte>();

            if (appId < 0 || appId > MaxApplicationId)
            {
                return false;
            }

            frame = new[] { SelectApplicationCommand, LowByte(appId), LowByte(appId >> 8), LowByte(appId >> 16) };

            return true;
        }

        /// <summary>
        /// Builds the frame that creates an application with the ISO file ID of its DF and, when given, a DF name: <c>CA</c>, the number,
        /// the key settings, the second key settings byte (the cryptographic method, the bit for ISO file IDs and the number of keys), the
        /// ISO ID (least significant byte first) and the DF name.
        /// </summary>
        /// <param name="appId">The application number, 1 to 0xFFFFFF (0 is the card itself).</param>
        /// <param name="keySettings">The first key settings byte, which goes to the card as it is.</param>
        /// <param name="keyType">The cryptographic method of the keys of the application.</param>
        /// <param name="maxKeys">The number of keys, 1 to 14.</param>
        /// <param name="names">The ISO names: the ISO file ID is required, the DF name is 1 to 16 bytes or none.</param>
        /// <param name="frame">The frame.</param>
        /// <returns><see langword="false"/> when something cannot be sent (nothing is built then).</returns>
        internal static bool TryCreateApplication(
            int appId, DESFireKeySettings keySettings, DESFireKeyType keyType, int maxKeys, DesfireIsoNames names, out byte[] frame)
        {
            frame = Array.Empty<byte>();

            if (appId < 1 || appId > MaxApplicationId
                || maxKeys < 1 || maxKeys > MaxKeyCount
                || !Enum.IsDefined(typeof(DESFireKeyType), keyType)
                || names.Check(forApplication: true) != DesfireIsoNamesProblem.None
                || names.FileId is not { } fileId)
            {
                return false;
            }

            var dfName = names.DfName ?? Array.Empty<byte>();
            var bytes = new byte[8 + dfName.Length];

            bytes[0] = CreateApplicationCommand;
            bytes[1] = LowByte(appId);
            bytes[2] = LowByte(appId >> 8);
            bytes[3] = LowByte(appId >> 16);
            bytes[4] = (byte)keySettings;
            bytes[5] = LowByte((int)keyType | IsoFileIdsBit | maxKeys);
            bytes[6] = LowByte(fileId);
            bytes[7] = LowByte(fileId >> 8);
            dfName.CopyTo(bytes, 8);

            frame = bytes;

            return true;
        }

        /// <summary>
        /// Builds the frame that creates a standard data file or a backup file with an ISO file ID: the command (<c>CD</c> or <c>CB</c>), the
        /// file number, the ISO file ID (least significant byte first), the communication mode, the access rights (2 bytes: the keys of
        /// read/write and change first, then those of read and write) and the size (3 bytes, least significant first).
        /// </summary>
        /// <param name="fileType">The kind of file: <see cref="FileType_MifareDesfireFileType.StdDataFile"/> or <see cref="FileType_MifareDesfireFileType.BackupFile"/>.</param>
        /// <param name="fileNo">The file number, 0 to 31.</param>
        /// <param name="isoFileId">The ISO file ID; the ones that ISO 7816-4 keeps are refused.</param>
        /// <param name="mode">The communication mode: plain, MACed or encrypted.</param>
        /// <param name="rights">The access rights, a key number 0 to 13, free (14) or never (15) for each of the four.</param>
        /// <param name="size">The size in bytes, 1 to 0xFFFFFF.</param>
        /// <param name="frame">The frame.</param>
        /// <returns><see langword="false"/> when something cannot be sent (nothing is built then).</returns>
        internal static bool TryCreateDataFile(
            FileType_MifareDesfireFileType fileType, int fileNo, ushort isoFileId, EncryptionMode mode, DESFireAccessRights rights, int size, out byte[] frame)
        {
            frame = Array.Empty<byte>();

            var command = fileType switch
            {
                FileType_MifareDesfireFileType.StdDataFile => CreateStdDataFileCommand,
                FileType_MifareDesfireFileType.BackupFile => CreateBackupFileCommand,
                _ => (byte)0
            };

            if (command == 0
                || fileNo < 0 || fileNo > MaxFileNumber
                || DesfireIsoNames.IsReserved(isoFileId)
                || mode is not (EncryptionMode.CM_PLAIN or EncryptionMode.CM_MAC or EncryptionMode.CM_ENCRYPT)
                || size < 1 || size > MaxFileSize
                || !IsKeyNumberOrFreeOrNever(rights.readAccess) || !IsKeyNumberOrFreeOrNever(rights.writeAccess)
                || !IsKeyNumberOrFreeOrNever(rights.readAndWriteAccess) || !IsKeyNumberOrFreeOrNever(rights.changeAccess))
            {
                return false;
            }

            frame = new[]
            {
                command,
                LowByte(fileNo),
                LowByte(isoFileId),
                LowByte(isoFileId >> 8),
                LowByte((int)mode),
                LowByte(((int)rights.readAndWriteAccess << 4) | (int)rights.changeAccess),
                LowByte(((int)rights.readAccess << 4) | (int)rights.writeAccess),
                LowByte(size),
                LowByte(size >> 8),
                LowByte(size >> 16)
            };

            return true;
        }

        /// <summary>
        /// Says what the card's answer to a native command means: the first byte of the answer is the status of the card.
        /// </summary>
        /// <param name="status">The status byte.</param>
        /// <returns>
        /// <see cref="ERROR.NoError"/> for <c>00</c>; <see cref="ERROR.AuthFailure"/> when the card wants an authentication (<c>AE</c>) or
        /// refuses the access (<c>9D</c>); <see cref="ERROR.ProtocolConstraint"/> for what the card says about the request itself (it exists,
        /// does not fit, is not found, a parameter or the length is wrong, the command is not known); <see cref="ERROR.Unknown"/> for
        /// every other status, which is not guessed at.
        /// </returns>
        internal static ERROR ErrorOf(byte status) => status switch
        {
            0x00 => ERROR.NoError,
            0xAE or 0x9D => ERROR.AuthFailure,
            0xDE or 0x0E or 0xEE or 0xA0 or 0x7E or 0x9E or 0x1C or 0xBE or 0xF0 or 0xCE => ERROR.ProtocolConstraint,
            _ => ERROR.Unknown
        };

        private static bool IsKeyNumberOrFreeOrNever(TaskAccessRights access) => (int)access >= 0 && (int)access <= 15;

        /// <summary>The lowest byte of a number. The project checks for overflow, so a plain cast of a larger number would throw.</summary>
        private static byte LowByte(int value) => (byte)(value & 0xFF);
    }
}
