#nullable enable
using System;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    /// <summary>What the ATR that a PC/SC reader gives for a card on its antenna says about the card.</summary>
    internal enum PcscCardKind
    {
        /// <summary>An ATR that is neither of the two forms below (a contact card, a technology that is no NFC Forum tag, a damaged ATR). Nothing is sent to such a card.</summary>
        Unknown,

        /// <summary>A card that talks ISO 14443-4 (ISO-DEP): a DESFire card, an NTAG 424 DNA, a Java card. A candidate for an NFC Forum Type 4 tag.</summary>
        Iso14443Part4,

        /// <summary>A tag of ISO 14443-A part 3, which has no ISO-DEP: a MIFARE Ultralight or an NTAG (Type 2) and also a MIFARE Classic card.</summary>
        StorageTag
    }

    /// <summary>
    /// Reads the ATR that a PC/SC reader makes up for a contactless card (PC/SC part 3, supplemental document). A card that talks
    /// ISO 14443-4 gets the ATR that is made from its ATS: <c>3B 8N 80 01</c>, then the N historical bytes of the ATS, then the check
    /// byte. A tag of ISO 14443-A part 3 (an Ultralight, an NTAG, a Classic card) has no ATS and gets the fixed form with the
    /// registered application provider identifier of the PC/SC workgroup, <c>A0 00 00 03 06</c>, followed by the standard (03 is
    /// ISO 14443-A part 3) and the name of the card; that is what <c>3B 8F 80 01 80 4F 0C A0 00 00 03 06 03 00 3D 00 00 00 00 56</c>
    /// of an NTAG215 looks like.
    /// </summary>
    internal static class PcscCardAtr
    {
        private static readonly byte[] PcscRid = { 0xA0, 0x00, 0x00, 0x03, 0x06 };

        // The standard byte of the PC/SC ATR for ISO 14443-A part 3.
        private const byte Iso14443APart3 = 0x03;

        /// <summary>Tells what kind of card an ATR belongs to.</summary>
        /// <param name="atr">The ATR, or <see langword="null"/> when the reader gave none.</param>
        /// <returns>The kind; <see cref="PcscCardKind.Unknown"/> for anything that is not one of the two forms.</returns>
        public static PcscCardKind KindOf(byte[]? atr)
        {
            // The direct convention (3B) is the only one of a contactless card, and the shortest ATR of the two forms has 6 bytes.
            if (atr == null || atr.Length < 6 || atr[0] != 0x3B)
            {
                return PcscCardKind.Unknown;
            }

            var rid = IndexOf(atr, PcscRid);

            if (rid >= 0)
            {
                // The ATR of a storage tag, if the standard is ISO 14443-A part 3; another standard (ISO 14443-B, ISO 15693, FeliCa)
                // is no tag that a session carries.
                return rid + PcscRid.Length < atr.Length && atr[rid + PcscRid.Length] == Iso14443APart3
                    ? PcscCardKind.StorageTag
                    : PcscCardKind.Unknown;
            }

            // The ATR made from an ATS: T0 = 8N (TD1 follows, no TA1 to TC1, N historical bytes), TD1 = 80 (TD2 follows, protocol 0),
            // TD2 = 01 (protocol T=1, nothing follows), the historical bytes, and the check byte, which T=1 makes part of the ATR.
            var historical = atr[1] & 0x0F;

            if ((atr[1] & 0xF0) == 0x80 && atr[2] == 0x80 && atr[3] == 0x01 && atr.Length == 5 + historical)
            {
                return PcscCardKind.Iso14443Part4;
            }

            return PcscCardKind.Unknown;
        }

        /// <summary>
        /// Whether the ATR of a tag of part 3 names a card that works like a MIFARE Classic (the names of PC/SC part 3: 0001 Classic 1K,
        /// 0002 Classic 4K, 0026 Mini, 0036 and 0037 Plus in security level 1). Such a card is no Type 2 tag, and a read that is
        /// refused halts it, so a session never sends it anything.
        /// </summary>
        /// <param name="atr">The ATR, or <see langword="null"/>.</param>
        /// <returns><see langword="true"/> for a card of one of those names.</returns>
        public static bool IsMifareClassicFamily(byte[]? atr)
        {
            if (atr == null)
            {
                return false;
            }

            var rid = IndexOf(atr, PcscRid);

            // RID (5 bytes), the standard (1), the name (2).
            if (rid < 0 || rid + PcscRid.Length + 3 > atr.Length || atr[rid + PcscRid.Length] != Iso14443APart3)
            {
                return false;
            }

            var name = (atr[rid + PcscRid.Length + 1] << 8) | atr[rid + PcscRid.Length + 2];

            return name is 0x0001 or 0x0002 or 0x0026 or 0x0036 or 0x0037;
        }

        private static int IndexOf(byte[] data, byte[] pattern) => data.AsSpan().IndexOf(pattern);
    }
}
