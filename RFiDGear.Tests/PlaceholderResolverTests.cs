#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

using RFiDGear.Contracts;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The placeholders <c>{{Group.Name}}</c> of the texts of a task (<see cref="PlaceholderResolver"/>): what is a placeholder, what
    /// it stands for, and that a placeholder that cannot be replaced is never written as the text <c>{{...}}</c>.
    /// </summary>
    public class PlaceholderResolverTests
    {
        private static readonly DateTime Day = new DateTime(2026, 11, 21, 23, 59, 59);

        private static PlaceholderValues Values(IReadOnlyDictionary<string, string>? variables = null) => new PlaceholderValues
        {
            CardUid = "04AABBCC",
            CardType = "NTAG 215",
            Today = Day,
            Variables = variables,
            PreviousTaskResult = "NoError",
            TaskResults = new Dictionary<string, string> { ["1"] = "NoError", ["3"] = "IsNotTrue", ["100"] = "AuthFailure" }
        };

        private static string Resolved(string? text, PlaceholderValues? values = null)
        {
            var resolution = PlaceholderResolver.Resolve(text, values ?? Values());

            Assert.True(resolution.IsComplete, "the text has a placeholder that was not replaced");

            return resolution.Text!;
        }

        [Theory]
        [InlineData("{{Card.UID}}", "04AABBCC")]
        [InlineData("{{Card.Type}}", "NTAG 215")]
        [InlineData("{{Date.Today}}", "2026-11-21")]
        [InlineData("{{Task.Result}}", "NoError")]
        [InlineData("{{Task.3.Result}}", "IsNotTrue")]
        [InlineData("{{Task.100.Result}}", "AuthFailure")]
        public void EachGroup_StandsForItsValue(string text, string expected)
        {
            Assert.Equal(expected, Resolved(text));
        }

        [Theory]
        [InlineData("{{card.uid}}")]
        [InlineData("{{CARD.UID}}")]
        [InlineData("{{ Card.UID }}")]
        [InlineData("{{\tCard.UID\t}}")]
        [InlineData("{{   Card.Uid}}")]
        public void CaseAndSpaceInsideTheBraces_DoNotMatter(string text)
        {
            Assert.Equal("04AABBCC", Resolved(text));
        }

        [Fact]
        public void ManyPlaceholders_AreReplacedInOneText_AndTheTextAroundThemIsKept()
        {
            var resolution = PlaceholderResolver.Resolve("uid={{Card.UID}};type={{Card.Type}};day={{Date.Today}}; fixed text", Values());

            Assert.True(resolution.IsComplete);
            Assert.Equal(3, resolution.PlaceholderCount);
            Assert.Equal("uid=04AABBCC;type=NTAG 215;day=2026-11-21; fixed text", resolution.Text);
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("th-TH")]
        [InlineData("ar-SA")]
        [InlineData("en-US")]
        public void TheDay_IsWrittenTheSameWhateverTheCultureOfTheComputerIs(string culture)
        {
            var previous = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);

                // A card is written with it: a Buddhist or Hijri year, or a day that is written backwards, would be wrong data.
                Assert.Equal("2026-11-21", Resolved("{{Date.Today}}"));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Fact]
        public void ATextWithoutAPlaceholder_ComesBackAsItIs()
        {
            Assert.Equal("plain text, 100% sure, $NAME and %UID stay", Resolved("plain text, 100% sure, $NAME and %UID stay"));
            Assert.Equal(string.Empty, Resolved(string.Empty));
            Assert.Equal(string.Empty, Resolved(null));
            Assert.Equal(0, PlaceholderResolver.Resolve("plain", Values()).PlaceholderCount);
        }

        [Theory]
        [InlineData("{{\"a\":1}}")]                  // a JSON text
        [InlineData("{{ }}")]
        [InlineData("{{}}")]
        [InlineData("{{Card UID}}")]                  // a space inside the path
        [InlineData("{{Card}}")]                      // one part is no path
        [InlineData("{{.UID}}")]
        [InlineData("{{Card.}}")]
        [InlineData("{{Card..UID}}")]
        [InlineData("{{1Card.UID}}")]                 // a path starts with a letter
        [InlineData("{{Card.UID")]                    // never closed
        [InlineData("Card.UID}}")]                    // never opened
        [InlineData("{Card.UID}")]
        [InlineData("{ {Card.UID} }")]
        [InlineData("{{Card.UID}")]
        [InlineData("{{Card-Type.UID}}")]
        [InlineData("{{Card.U/ID}}")]
        public void ATextThatIsNoPlaceholder_IsPlainText(string text)
        {
            var resolution = PlaceholderResolver.Resolve(text, Values());

            Assert.True(resolution.IsComplete);
            Assert.Equal(0, resolution.PlaceholderCount);
            Assert.Equal(text, resolution.Text);
            Assert.False(PlaceholderResolver.ContainsPlaceholders(text));
        }

        [Fact]
        public void FourOpeningBraces_AreTwoBracesOfText_AndNoPlaceholder()
        {
            var resolution = PlaceholderResolver.Resolve("{{{{Card.UID}} and {{Card.UID}}", Values());

            Assert.True(resolution.IsComplete);
            Assert.Equal(1, resolution.PlaceholderCount);
            Assert.Equal("{{Card.UID}} and 04AABBCC", resolution.Text);
            Assert.False(PlaceholderResolver.ContainsPlaceholders("{{{{Card.UID}}"));
        }

        [Theory]
        [InlineData("{{{Card.UID}}}", "{04AABBCC}")]
        [InlineData("[{{Card.UID}}]", "[04AABBCC]")]
        [InlineData("{{Card.UID}}{{Card.UID}}", "04AABBCC04AABBCC")]
        [InlineData("a{{{{b", "a{{b")]
        [InlineData("{{{{{{{{", "{{{{")]
        public void BracesNextToAPlaceholder_AreText(string text, string expected)
        {
            Assert.Equal(expected, Resolved(text));
        }

        [Theory]
        [InlineData("{{Cart.UID}}", PlaceholderIssueKind.UnknownGroup)]
        [InlineData("{{Cards.UID}}", PlaceholderIssueKind.UnknownGroup)]
        [InlineData("{{Date1.Today}}", PlaceholderIssueKind.UnknownGroup)]
        [InlineData("{{Card.Colour}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Card.UID.X}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Date.Tomorrow}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Var.A.B}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Task.Foo}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Task.3.Status}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Task.3.4.Result}}", PlaceholderIssueKind.UnknownName)]
        [InlineData("{{Var.MISSING}}", PlaceholderIssueKind.NoValue)]
        [InlineData("{{Task.7.Result}}", PlaceholderIssueKind.NoValue)]
        [InlineData("{{Task.003.Result}}", PlaceholderIssueKind.NoValue)]          // the number as the project shows it, not as a number
        public void APlaceholderThatCannotBeReplaced_IsNeverWrittenAsText_AndSaysWhy(string text, PlaceholderIssueKind kind)
        {
            var resolution = PlaceholderResolver.Resolve("x " + text + " y", Values(new Dictionary<string, string> { ["$JOB"] = "J" }));

            Assert.False(resolution.IsComplete);
            Assert.Null(resolution.Text);
            Assert.Equal(1, resolution.PlaceholderCount);
            var issue = Assert.Single(resolution.Issues);
            Assert.Equal(kind, issue.Kind);
            Assert.Equal(2, issue.Start);
            Assert.Equal(text.Length, issue.Length);
        }

        [Fact]
        public void EveryUnresolvedPlaceholder_IsListed_InTheOrderOfTheText_AndTheOnesThatWorkAreNot()
        {
            const string text = "{{Card.UID}} {{Cart.UID}} {{Var.NONE}} {{Date.Today}} {{Card.Colour}}";

            var resolution = PlaceholderResolver.Resolve(text, Values());

            Assert.Equal(5, resolution.PlaceholderCount);
            Assert.Collection(
                resolution.Issues,
                first => Assert.Equal((PlaceholderIssueKind.UnknownGroup, "{{Cart.UID}}"), (first.Kind, text.Substring(first.Start, first.Length))),
                second => Assert.Equal((PlaceholderIssueKind.NoValue, "{{Var.NONE}}"), (second.Kind, text.Substring(second.Start, second.Length))),
                third => Assert.Equal((PlaceholderIssueKind.UnknownName, "{{Card.Colour}}"), (third.Kind, text.Substring(third.Start, third.Length))));
        }

        [Fact]
        public void ARunThatKnowsNothing_LeavesEveryPlaceholderUnresolved_NeverEmpty()
        {
            foreach (var values in new PlaceholderValues?[] { null, new PlaceholderValues() })
            {
                foreach (var text in new[] { "{{Card.UID}}", "{{Card.Type}}", "{{Date.Today}}", "{{Var.JOB}}", "{{Task.Result}}", "{{Task.1.Result}}" })
                {
                    var resolution = PlaceholderResolver.Resolve(text, values);

                    Assert.False(resolution.IsComplete);
                    Assert.Null(resolution.Text);
                    Assert.Equal(PlaceholderIssueKind.NoValue, Assert.Single(resolution.Issues).Kind);
                }
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void ACardWithoutAUid_IsNoCard(string? uid)
        {
            var resolution = PlaceholderResolver.Resolve("{{Card.UID}}", new PlaceholderValues { CardUid = uid, CardType = uid });

            Assert.False(resolution.IsComplete);
            Assert.False(PlaceholderResolver.Resolve("{{Card.Type}}", new PlaceholderValues { CardType = uid }).IsComplete);
        }

        [Fact]
        public void AVariable_IsTheNameOfTheCallerWithItsDollarSign_AndIsFoundWithoutRegardToCase()
        {
            var variables = new Dictionary<string, string> { ["$job"] = "J-7", ["REPORTTARGETPATH"] = @"C:\out", ["JOB$ID"] = "x" };

            Assert.Equal("J-7", Resolved("{{Var.JOB}}", Values(variables)));
            Assert.Equal("J-7", Resolved("{{var.Job}}", Values(variables)));

            // A setting of the run (no dollar sign) and a name with a dollar sign inside are no variables of this syntax.
            Assert.False(PlaceholderResolver.Resolve("{{Var.REPORTTARGETPATH}}", Values(variables)).IsComplete);
            Assert.False(PlaceholderResolver.Resolve("{{Var.ID}}", Values(variables)).IsComplete);
        }

        [Fact]
        public void TwoSpellingsOfOneName_KeepTheirOwnValues_AndTheVerySpellingWins()
        {
            var variables = new Dictionary<string, string> { ["$job"] = "lower", ["$JOB"] = "upper" };

            Assert.Equal("upper", Resolved("{{Var.JOB}}", Values(variables)));
            Assert.Equal("lower", Resolved("{{Var.job}}", Values(variables)));
        }

        [Fact]
        public void AVariableThatTheCallerSetToTheEmptyText_IsAValue()
        {
            Assert.Equal("[]", Resolved("[{{Var.NOTE}}]", Values(new Dictionary<string, string> { ["$NOTE"] = string.Empty })));
        }

        [Fact]
        public void WhatAValueHolds_IsNeverReplacedAgain()
        {
            var variables = new Dictionary<string, string>
            {
                ["$A"] = "{{Card.UID}}",
                ["$B"] = "{{Var.A}}",
                ["$C"] = "{{{{",
                ["$D"] = "{{Cart.UID}}"
            };

            Assert.Equal("{{Card.UID}}|{{Var.A}}|{{{{|{{Cart.UID}}", Resolved("{{Var.A}}|{{Var.B}}|{{Var.C}}|{{Var.D}}", Values(variables)));
        }

        [Fact]
        public void ContainsPlaceholders_SaysWhetherAnythingIsToBeReplaced()
        {
            Assert.True(PlaceholderResolver.ContainsPlaceholders("x {{Card.UID}}"));
            Assert.True(PlaceholderResolver.ContainsPlaceholders("{{Cart.UID}}"));    // it is a placeholder, and an unresolved one
            Assert.False(PlaceholderResolver.ContainsPlaceholders("{{{{Card.UID}}"));
            Assert.False(PlaceholderResolver.ContainsPlaceholders("{{\"a\":1}}"));
            Assert.False(PlaceholderResolver.ContainsPlaceholders(null));
            Assert.False(PlaceholderResolver.ContainsPlaceholders(string.Empty));
        }

        [Fact]
        public void ThePathHasALimit_AndALongerOneIsText()
        {
            var longest = "Var." + new string('A', PlaceholderResolver.MaxPlaceholderLength - 4);
            var tooLong = "Var." + new string('A', PlaceholderResolver.MaxPlaceholderLength - 3);

            Assert.True(PlaceholderResolver.ContainsPlaceholders("{{" + longest + "}}"));
            Assert.False(PlaceholderResolver.ContainsPlaceholders("{{" + tooLong + "}}"));
            Assert.Equal("{{" + tooLong + "}}", Resolved("{{" + tooLong + "}}"));
        }

        [Fact]
        public void ALongTextWithManyOpeningBracesAndNoEnd_IsReadInLinearTime()
        {
            var text = string.Concat(Enumerable.Repeat("{{a ", 200_000));
            var watch = Stopwatch.StartNew();

            var resolution = PlaceholderResolver.Resolve(text, Values());

            Assert.True(resolution.IsComplete);
            Assert.Equal(text, resolution.Text);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "the text is not scanned to its end for every opening braces");
        }

        [Fact]
        public void TheTypedTextBetweenPlaceholders_CanBeTransformed_AndNothingElseIs()
        {
            var calls = new List<string>();
            var values = Values(new Dictionary<string, string> { ["$V"] = "%X" });

            var resolution = PlaceholderResolver.Resolve(
                "a %X {{Card.UID}} %X {{Var.V}} {{{{ %X {{Card.UID}}",
                values,
                literal =>
                {
                    calls.Add(literal);

                    return literal.Replace("%X", "!", StringComparison.Ordinal);
                });

            // The value of the variable is %X and stays; the escaped braces are put in as they are; the typed text around them is transformed.
            Assert.True(resolution.IsComplete);
            Assert.Equal("a ! 04AABBCC ! %X {{ ! 04AABBCC", resolution.Text);
            Assert.Equal(new[] { "a %X ", " %X ", " ", " %X " }, calls);
        }

        [Fact]
        public void ATextWithoutAPlaceholder_IsTransformedAsAWhole_AndEmptyStretchesAreNotPassed()
        {
            var calls = new List<string>();

            var plain = PlaceholderResolver.Resolve("all of it", Values(), literal => { calls.Add(literal); return literal.ToUpperInvariant(); });
            var adjacent = PlaceholderResolver.Resolve("{{Card.UID}}{{Card.UID}}", Values(), literal => { calls.Add(literal); return "?"; });

            Assert.Equal("ALL OF IT", plain.Text);
            Assert.Equal("04AABBCC04AABBCC", adjacent.Text);
            Assert.Equal(new[] { "all of it" }, calls);
        }

        [Fact]
        public void ATransformedText_WithAnUnresolvedPlaceholder_StillHasNoText()
        {
            var resolution = PlaceholderResolver.Resolve("%X {{Cart.UID}}", Values(), literal => literal.Replace("%X", "!", StringComparison.Ordinal));

            Assert.False(resolution.IsComplete);
            Assert.Null(resolution.Text);
        }

        [Fact]
        public void TheAnswer_NamesNoValueAndNoVariable()
        {
            var resolution = PlaceholderResolver.Resolve("{{Var.SECRETNAME}} {{Card.UID}}", Values());

            // What goes into a log is the kind and a position: no member of an issue can hold a name or a value.
            Assert.Equal(PlaceholderIssueKind.NoValue, Assert.Single(resolution.Issues).Kind);
            Assert.Equal(
                new[] { "Kind", "Length", "Start" },
                typeof(PlaceholderIssue).GetProperties().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }
    }
}
