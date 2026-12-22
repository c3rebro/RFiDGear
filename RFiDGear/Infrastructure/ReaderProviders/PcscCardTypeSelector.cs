#nullable enable
using System;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    /// <summary>
    /// Decides which card type LibLogicalAccess is told before it connects to the card on a PC/SC reader. The library names a card by
    /// its ATR and cannot name the generic one that a reader makes for a card that talks ISO 14443-4 and has one historical byte
    /// (<c>3B 81 80 01 80 80</c>: a DESFire card on an OMNIKEY 5422CL, the 5x21-CL and the SCL3711): without a type it throws
    /// "Wrong Class" at the connect and leaves the card silent until it is taken away. Told that the card is a DESFire EV1 (EV1 mode)
    /// it connects, and the chip then answers as a DESFire chip, whichever generation it is.
    /// <para>
    /// Only that one ATR is matched on purpose: another ISO 14443-4 card (a Java card, a SmartMX with its own historical bytes) keeps
    /// what the library makes of it. The type is put back when the next card is another one, so a Classic card or a tag after a DESFire
    /// card is never connected as a DESFire card.
    /// </para>
    /// </summary>
    internal sealed class PcscCardTypeSelector
    {
        /// <summary>The card type that a card with the generic ATR is connected as.</summary>
        internal const string DesfireEv1Mode = "DESFireEV1";

        // What LibLogicalAccess calls a unit that has been told nothing.
        private const string DefaultType = "UNKNOWN";

        // The type that the unit had before this selector set one; null while it has set none.
        private string? _typeBeforeForcing;

        /// <summary>Gets whether a type of this selector is set on the unit now.</summary>
        internal bool IsForcing => _typeBeforeForcing != null;

        /// <summary>
        /// Says whether an ATR is the generic one of an ISO 14443-4 card: <c>3B 8N 80 01</c> with one historical byte, <c>80</c>, and the
        /// check byte.
        /// </summary>
        /// <param name="atr">The ATR, or <see langword="null"/> when the reader gave none.</param>
        /// <returns><see langword="true"/> for the generic ATR.</returns>
        internal static bool IsGenericIsoDepAtr(byte[]? atr)
        {
            // The kind says that the ATR is made from an ATS (its length is 5 plus the historical bytes); one historical byte makes it 6.
            return PcscCardAtr.KindOf(atr) == PcscCardKind.Iso14443Part4
                && (atr![1] & 0x0F) == 1
                && atr[4] == 0x80;
        }

        /// <summary>
        /// Step two of a connect, after the library has seen the card (<c>waitInsertion</c>) and before it connects: works out whether the
        /// card on the reader is the one with the generic ATR.
        /// </summary>
        /// <param name="atr">The ATR of the card on the reader, or <see langword="null"/> when it could not be read.</param>
        /// <param name="currentType">The card type that the unit has now.</param>
        /// <returns>The card type to set, or <see langword="null"/> to leave the unit as it is.</returns>
        internal string? Force(byte[]? atr, string? currentType)
        {
            if (!IsGenericIsoDepAtr(atr) || string.Equals(currentType, DesfireEv1Mode, StringComparison.Ordinal))
            {
                return null;
            }

            // What the unit had before is put back later; a type that this selector set itself is never taken for it.
            _typeBeforeForcing ??= string.IsNullOrEmpty(currentType) ? DefaultType : currentType;

            return DesfireEv1Mode;
        }

        /// <summary>
        /// Step one of a connect, before the library waits for the card: gives back the type that was set for the card before. The library
        /// makes the chip of a card from the type of the unit at the moment it sees the card, so a type that stayed from a DESFire card would
        /// make the chip of a Classic card or a tag a DESFire chip, and the connect to it would probe it with DESFire commands.
        /// </summary>
        /// <param name="currentType">The card type that the unit has now.</param>
        /// <returns>The card type to set, or <see langword="null"/> when this selector set none or it is back already.</returns>
        internal string? Release(string? currentType)
        {
            if (_typeBeforeForcing == null)
            {
                return null;
            }

            var before = _typeBeforeForcing;
            _typeBeforeForcing = null;

            return string.Equals(currentType, before, StringComparison.Ordinal) ? null : before;
        }
    }
}
