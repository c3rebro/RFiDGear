#nullable enable
using System;

using RFiDGear.Infrastructure.ReaderProviders;

using Xunit;

namespace RFiDGear.Tests.CardAccess
{
    /// <summary>
    /// The card type that LibLogicalAccess is told before it connects on a PC/SC reader. The generic ATR of an ISO 14443-4 card makes
    /// its connect throw "Wrong Class" (seen with a DESFire EV3 on an OMNIKEY 5422CL), and DESFire EV1 mode makes it work; every other
    /// card keeps what the library makes of it, and the type is put back when the next card is another one.
    /// </summary>
    public class PcscCardTypeSelectorTests
    {
        private static byte[] Atr(string hex) => Convert.FromHexString(hex.Replace(" ", string.Empty));

        private const string Generic = "3B8180018080";

        [Theory]
        [InlineData(Generic, true)]                                                       // a DESFire EV3 on the OMNIKEY 5422CL, the 5x21-CL and the SCL3711
        [InlineData("3B 81 80 01 80 80", true)]
        [InlineData("3B8D80018073C021C057597562694B6579F9", false)]                       // an ISO 14443-4 card with 13 historical bytes (it keeps the library's choice)
        [InlineData("3B8280018080 80", false)]                                            // two historical bytes
        [InlineData("3B8180018180", false)]                                               // another single historical byte
        [InlineData("3B8F8001804F0CA0000003060300 3D00000000 56", false)]                 // an NTAG215 (part 3, no ISO-DEP)
        [InlineData("3B8F8001804F0CA0000003060300 0100000000 6A", false)]                 // a MIFARE Classic
        [InlineData("3BDF18FF81F1FE43003F07834D494641524520 53414D204156333011", false)]  // a SAM
        [InlineData("3F8180018080", false)]                                               // the inverse convention is no contactless ATR
        [InlineData("3B81800180", false)]                                                 // cut off
        [InlineData("", false)]
        public void OnlyTheGenericAtrOfAnIsoDepCard_IsOneThatTheLibraryCannotName(string atrHex, bool generic)
        {
            Assert.Equal(generic, PcscCardTypeSelector.IsGenericIsoDepAtr(Atr(atrHex)));
        }

        [Fact]
        public void NoAtr_IsNotTheGenericOne()
        {
            Assert.False(PcscCardTypeSelector.IsGenericIsoDepAtr(null));
        }

        [Fact]
        public void TheGenericCard_IsConnectedInEv1Mode_AndTheTypeIsSetOnlyOnce()
        {
            var selector = new PcscCardTypeSelector();

            Assert.Equal("DESFireEV1", selector.Decide(Atr(Generic), "UNKNOWN"));
            Assert.True(selector.IsForcing);

            // The unit has the type now: the next connect to the same kind of card leaves it.
            Assert.Null(selector.Decide(Atr(Generic), "DESFireEV1"));
            Assert.True(selector.IsForcing);
        }

        [Fact]
        public void TheTypeThatTheUnitHadBefore_IsPutBack_WhenTheNextCardIsAnotherOne_AndOnlyOnce()
        {
            var selector = new PcscCardTypeSelector();
            selector.Decide(Atr(Generic), "UNKNOWN");

            // A tag after the DESFire card must not be connected as a DESFire card.
            Assert.Equal("UNKNOWN", selector.Decide(Atr("3B8F8001804F0CA0000003060300 3D00000000 56"), "DESFireEV1"));
            Assert.False(selector.IsForcing);

            Assert.Null(selector.Decide(Atr("3B8F8001804F0CA0000003060300 3D00000000 56"), "UNKNOWN"));
        }

        [Fact]
        public void AnotherCardThanTheGenericOne_IsLeftAlone_WhenNothingWasSet()
        {
            var selector = new PcscCardTypeSelector();

            Assert.Null(selector.Decide(Atr("3B8D80018073C021C057597562694B6579F9"), "UNKNOWN"));
            Assert.Null(selector.Decide(Atr("3B8F8001804F0CA0000003060300 0100000000 6A"), "SomeTypeOfSomeoneElse"));
            Assert.Null(selector.Decide(null, "UNKNOWN"));
            Assert.False(selector.IsForcing);
        }

        [Fact]
        public void AUnitThatHadNoType_IsGivenTheDefaultBack_NotAnEmptyText()
        {
            var selector = new PcscCardTypeSelector();
            selector.Decide(Atr(Generic), null);

            Assert.Equal("UNKNOWN", selector.Decide(Atr("3B8F8001804F0CA0000003060300 0100000000 6A"), "DESFireEV1"));
        }

        [Fact]
        public void AUnitThatSomebodyElseSetToTheSameType_IsNeverTouchedByTheSelector()
        {
            var selector = new PcscCardTypeSelector();

            // The type is the one that the selector would set: nothing is set, nothing is remembered, nothing is put back.
            Assert.Null(selector.Decide(Atr(Generic), "DESFireEV1"));
            Assert.False(selector.IsForcing);
            Assert.Null(selector.Decide(Atr("3B8F8001804F0CA0000003060300 0100000000 6A"), "DESFireEV1"));
        }

        [Fact]
        public void ATypeThatWasAlreadyPutBackByWhoeverElse_IsNotSetAgain()
        {
            var selector = new PcscCardTypeSelector();
            selector.Decide(Atr(Generic), "UNKNOWN");

            // The card session of an extension puts its own type back after it: the unit has the old type again already.
            Assert.Null(selector.Decide(Atr("3B8F8001804F0CA0000003060300 0100000000 6A"), "UNKNOWN"));
            Assert.False(selector.IsForcing);
        }

        [Fact]
        public void AFirstTypeIsRemembered_NotTheOneThatTheSelectorSetItself()
        {
            var selector = new PcscCardTypeSelector();
            selector.Decide(Atr(Generic), "SomeType");

            // The connect fails, the unit is asked again with a type it holds from the first time: the original type is still the one put back.
            selector.Decide(Atr(Generic), "UNKNOWN");

            Assert.Equal("SomeType", selector.Decide(Atr("3B8F8001804F0CA0000003060300 0100000000 6A"), "DESFireEV1"));
        }
    }
}
