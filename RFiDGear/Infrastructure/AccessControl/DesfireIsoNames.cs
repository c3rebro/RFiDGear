#nullable enable
using System;
using System.Globalization;
using System.Linq;

namespace RFiDGear.Infrastructure.AccessControl
{
    /// <summary>Why the ISO names of a DESFire application or file are not usable.</summary>
    internal enum DesfireIsoNamesProblem
    {
        /// <summary>The names are usable.</summary>
        None,

        /// <summary>No ISO file ID is given: an application with ISO names needs the ISO ID of its DF, and a file with one needs it.</summary>
        FileIdMissing,

        /// <summary>The ISO file ID is one that ISO 7816-4 keeps: <c>0000</c>, <c>FFFF</c>, <c>3F00</c> (the master file) and <c>3FFF</c> (the current DF).</summary>
        FileIdReserved,

        /// <summary>The DF name is empty or longer than 16 bytes.</summary>
        DfNameLength,

        /// <summary>A file has no DF name: only an application has.</summary>
        DfNameOnAFile
    }

    /// <summary>
    /// The names that ISO 7816-4 gives to what a DESFire card holds (the cards of EV1 and later, which answer ISO commands next to
    /// their native ones): the ISO file ID of an application (its DF ID) or of a file, and the DF name of an application. An NFC Forum
    /// Type 4 tag is such a card: the application has the DF name <c>D2760000850101</c>, the capability container is the file
    /// <c>E103</c> and the NDEF file is <c>E104</c>.
    /// <para>
    /// They are fixed when the application or file is created and cannot be changed later. The type only holds the values and says
    /// whether they can be used; the readers that create applications and files take it as one argument.
    /// </para>
    /// </summary>
    internal sealed class DesfireIsoNames
    {
        private readonly byte[]? _dfName;

        /// <summary>Creates the names.</summary>
        /// <param name="fileId">The ISO file ID (the DF ID of an application), or <see langword="null"/> for none.</param>
        /// <param name="dfName">The DF name of an application (1 to 16 bytes), or <see langword="null"/> for none. The bytes are copied.</param>
        internal DesfireIsoNames(ushort? fileId, byte[]? dfName)
        {
            FileId = fileId;
            _dfName = dfName == null ? null : (byte[])dfName.Clone();
        }

        /// <summary>Gets the ISO file ID (the DF ID of an application), or <see langword="null"/> for none.</summary>
        internal ushort? FileId { get; }

        /// <summary>Gets a copy of the DF name of an application, or <see langword="null"/> for none.</summary>
        internal byte[]? DfName => _dfName == null ? null : (byte[])_dfName.Clone();

        /// <summary>The longest DF name of an application, in bytes.</summary>
        internal static int MaxDfNameLength => 16;

        /// <summary>Gets whether neither name is given.</summary>
        internal bool IsEmpty => FileId == null && _dfName == null;

        /// <summary>
        /// Says whether the names can be used for an application (<paramref name="forApplication"/>) or for a file. An application with ISO
        /// names has the ISO ID of its DF (the DF name goes with it, never without), a file has the ISO file ID and no DF name.
        /// </summary>
        /// <param name="forApplication"><see langword="true"/> for the names of an application, <see langword="false"/> for those of a file.</param>
        /// <returns><see cref="DesfireIsoNamesProblem.None"/> when they can be used.</returns>
        internal DesfireIsoNamesProblem Check(bool forApplication)
        {
            if (FileId == null)
            {
                return DesfireIsoNamesProblem.FileIdMissing;
            }

            if (IsReserved(FileId.Value))
            {
                return DesfireIsoNamesProblem.FileIdReserved;
            }

            if (_dfName == null)
            {
                return DesfireIsoNamesProblem.None;
            }

            if (!forApplication)
            {
                return DesfireIsoNamesProblem.DfNameOnAFile;
            }

            return _dfName.Length < 1 || _dfName.Length > MaxDfNameLength ? DesfireIsoNamesProblem.DfNameLength : DesfireIsoNamesProblem.None;
        }

        /// <summary>Says whether an ISO file ID is one that ISO 7816-4 keeps for itself.</summary>
        /// <param name="fileId">The ISO file ID.</param>
        /// <returns><see langword="true"/> for <c>0000</c>, <c>FFFF</c>, <c>3F00</c> and <c>3FFF</c>.</returns>
        internal static bool IsReserved(ushort fileId) => fileId is 0x0000 or 0xFFFF or 0x3F00 or 0x3FFF;

        /// <summary>Reads an ISO file ID typed as 4 hexadecimal digits (<c>E104</c>; a leading <c>0x</c> and spaces are accepted).</summary>
        /// <param name="text">What was typed.</param>
        /// <param name="fileId">The ISO file ID.</param>
        /// <returns><see langword="true"/> when the text is exactly 2 bytes of hexadecimal digits.</returns>
        internal static bool TryParseFileId(string? text, out ushort fileId)
        {
            fileId = 0;

            if (!TryParseHexBytes(text, out var bytes) || bytes.Length != 2)
            {
                return false;
            }

            fileId = (ushort)((bytes[0] << 8) | bytes[1]);

            return true;
        }

        /// <summary>Reads a DF name typed as hexadecimal digits (<c>D2760000850101</c>; a leading <c>0x</c> and spaces are accepted).</summary>
        /// <param name="text">What was typed.</param>
        /// <param name="dfName">The bytes.</param>
        /// <returns><see langword="true"/> when the text is whole bytes of hexadecimal digits; the length is checked by <see cref="Check"/>.</returns>
        internal static bool TryParseDfName(string? text, out byte[] dfName) => TryParseHexBytes(text, out dfName);


        private static bool TryParseHexBytes(string? text, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var digits = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());

            if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                digits = digits.Substring(2);
            }

            if (digits.Length == 0 || digits.Length % 2 != 0 || !digits.All(Uri.IsHexDigit))
            {
                return false;
            }

            bytes = Convert.FromHexString(digits);

            return true;
        }

        /// <summary>Formats the names for a log or a status text: the ISO ID as 4 hexadecimal digits and the length of the DF name, never the name.</summary>
        /// <returns>For example <c>ID E110, DF name of 7 bytes</c>.</returns>
        public override string ToString() =>
            string.Format(
                CultureInfo.InvariantCulture,
                "ID {0}, DF name of {1} bytes",
                FileId == null ? "none" : FileId.Value.ToString("X4", CultureInfo.InvariantCulture),
                _dfName?.Length ?? 0);
    }
}
