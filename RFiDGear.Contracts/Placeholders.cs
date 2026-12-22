using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// What a text may name in place of a value, as a run (or a preview) knows it: the card of the run, the day, the variables the caller
    /// of the run supplied and the results of the tasks that have run. A value that is not known is <see langword="null"/>: a
    /// placeholder that needs it is then <em>unresolved</em>, never an empty text (see <see cref="PlaceholderResolver"/>).
    /// </summary>
    public sealed class PlaceholderValues
    {
        /// <summary>Gets the UID of the card of the run, as the reader read it (<c>{{Card.UID}}</c>); <see langword="null"/> or empty when there is no card.</summary>
        public string? CardUid { get; init; }

        /// <summary>Gets the name of the type of the card as a person reads it (<c>{{Card.Type}}</c>); <see langword="null"/> or empty when there is no card.</summary>
        public string? CardType { get; init; }

        /// <summary>Gets the day (<c>{{Date.Today}}</c>, written <c>yyyy-MM-dd</c> whatever the culture of the computer is); <see langword="null"/> when no day is given.</summary>
        public DateTime? Today { get; init; }

        /// <summary>
        /// Gets the variables of the run (<c>{{Var.NAME}}</c>), as the caller of the run named them: the name carries a dollar sign
        /// (<c>$NAME</c>) and is found without regard to case. A name without a dollar sign (a setting of the run, such as the target of a
        /// report) is never a variable here.
        /// </summary>
        public IReadOnlyDictionary<string, string>? Variables { get; init; }

        /// <summary>Gets the result of the task that ran just before the one that asks (<c>{{Task.Result}}</c>), as the name of the result; <see langword="null"/> when there is none.</summary>
        public string? PreviousTaskResult { get; init; }

        /// <summary>
        /// Gets the results of the tasks that have run (<c>{{Task.3.Result}}</c>): the number of the task as the project shows it, and the
        /// name of its result. A task that has not run has no entry.
        /// </summary>
        public IReadOnlyDictionary<string, string>? TaskResults { get; init; }
    }

    /// <summary>Why one placeholder of a text could not be replaced.</summary>
    public enum PlaceholderIssueKind
    {
        /// <summary>The first part is none of the groups that this version knows (<c>Card</c>, <c>Date</c>, <c>Var</c>, <c>Task</c>).</summary>
        UnknownGroup,

        /// <summary>The group is known and the name in it is not (<c>{{Card.Colour}}</c>), or the path has the wrong number of parts.</summary>
        UnknownName,

        /// <summary>The name is known and has no value in this run (no card, a variable the caller did not give, a task that has not run).</summary>
        NoValue
    }

    /// <summary>
    /// One placeholder that could not be replaced. It says where it is and why, and nothing else: no name and no value, so that it can
    /// go into a log. The text of the placeholder is <c>text.Substring(Start, Length)</c> of the text that was resolved.
    /// </summary>
    public sealed class PlaceholderIssue
    {
        /// <summary>Creates the description of one placeholder that was not replaced.</summary>
        /// <param name="kind">Why it was not replaced.</param>
        /// <param name="start">Where the placeholder starts in the text (its first brace).</param>
        /// <param name="length">How long the placeholder is, braces included.</param>
        public PlaceholderIssue(PlaceholderIssueKind kind, int start, int length)
        {
            Kind = kind;
            Start = start;
            Length = length;
        }

        /// <summary>Gets why the placeholder was not replaced.</summary>
        public PlaceholderIssueKind Kind { get; }

        /// <summary>Gets the position of the first brace of the placeholder in the text.</summary>
        public int Start { get; }

        /// <summary>Gets the length of the placeholder, braces included.</summary>
        public int Length { get; }
    }

    /// <summary>The answer of <see cref="PlaceholderResolver.Resolve"/>.</summary>
    public sealed class PlaceholderResolution
    {
        /// <summary>Creates the answer.</summary>
        /// <param name="text">The text with every placeholder replaced; <see langword="null"/> when some could not be.</param>
        /// <param name="placeholderCount">How many placeholders the text has.</param>
        /// <param name="issues">The placeholders that could not be replaced.</param>
        public PlaceholderResolution(string? text, int placeholderCount, IReadOnlyList<PlaceholderIssue> issues)
        {
            Text = text;
            PlaceholderCount = placeholderCount;
            Issues = issues ?? throw new ArgumentNullException(nameof(issues));
        }

        /// <summary>
        /// Gets the text with every placeholder replaced, or <see langword="null"/> when one could not be. There is no text with a
        /// placeholder left in it to use by mistake: a caller that skips <see cref="IsComplete"/> gets nothing to write.
        /// </summary>
        public string? Text { get; }

        /// <summary>Gets how many placeholders the text has (the escaped <c>{{{{</c> is no placeholder).</summary>
        public int PlaceholderCount { get; }

        /// <summary>Gets the placeholders that could not be replaced, in the order of the text; empty when <see cref="IsComplete"/>.</summary>
        public IReadOnlyList<PlaceholderIssue> Issues { get; }

        /// <summary>Gets whether every placeholder was replaced.</summary>
        public bool IsComplete => Issues.Count == 0;
    }

    /// <summary>
    /// Replaces the placeholders of a text, <c>{{Group.Name}}</c>, with the values of a run. It is one pass over the text as it was
    /// typed: what a value holds is put in as it is and never looked at again, so a variable that contains <c>{{Card.UID}}</c> gives
    /// exactly that text.
    /// <para>
    /// <strong>The groups.</strong> <c>Card.UID</c> and <c>Card.Type</c>, <c>Date.Today</c> (<c>yyyy-MM-dd</c>), <c>Var.NAME</c> (the
    /// variable <c>$NAME</c> of the run), <c>Task.Result</c> (the task before) and <c>Task.3.Result</c> (task 3). Case does not matter, and
    /// space or tab inside the braces is allowed: <c>{{ card.uid }}</c>.
    /// </para>
    /// <para>
    /// <strong>What a placeholder is.</strong> Two braces, a path of two or more parts made of letters, digits and underscores joined by
    /// dots, and two closing braces. Anything else with two braces in it is plain text (<c>{{"a":1}}</c> in a JSON text, <c>{{</c> with no end).
    /// A path that looks like a placeholder and is none of the above (<c>{{Cart.UID}}</c>) is an <em>unresolved placeholder</em>, never text:
    /// the answer is incomplete and has no <see cref="PlaceholderResolution.Text"/>, so a text that a card is written with never carries
    /// <c>{{...}}</c> by mistake. To write two opening braces as text, write four: <c>{{{{</c>. A closing <c>}}</c> alone is text.
    /// </para>
    /// </summary>
    public static class PlaceholderResolver
    {
        // The longest text between the braces that is taken for a placeholder.
        private const int MaxPathLength = 128;

        private const string Open = "{{";
        private const string Close = "}}";
        private const string EscapedOpen = "{{{{";

        /// <summary>Gets the longest text between the braces that is taken for a placeholder; a longer one is plain text.</summary>
        public static int MaxPlaceholderLength => MaxPathLength;

        /// <summary>Says whether a text has at least one placeholder (the escaped <c>{{{{</c> is none).</summary>
        /// <param name="text">The text.</param>
        /// <returns><see langword="true"/> when <see cref="Resolve"/> would have something to replace.</returns>
        public static bool ContainsPlaceholders(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            _ = Scan(text, null, null, null, out var count);

            return count > 0;
        }

        /// <summary>Replaces the placeholders of a text.</summary>
        /// <param name="text">The text as it was typed. <see langword="null"/> is the empty text.</param>
        /// <param name="values">What the placeholders stand for; <see langword="null"/> knows nothing, so every placeholder is unresolved.</param>
        /// <param name="transformLiteral">
        /// Applied to each stretch of the text as it was typed that lies between placeholders (the whole text when it has none), for a caller
        /// that has another syntax of its own to replace in the typed text: what a value holds, and the text of an escape, is put in as it is
        /// and never passed to it. <see langword="null"/> leaves the typed text as it is.
        /// </param>
        /// <returns>The text with every placeholder replaced, or the list of those that could not be.</returns>
        public static PlaceholderResolution Resolve(string? text, PlaceholderValues? values, Func<string, string>? transformLiteral = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                return new PlaceholderResolution(string.Empty, 0, Array.Empty<PlaceholderIssue>());
            }

            var issues = new List<PlaceholderIssue>();
            var result = Scan(text, values ?? new PlaceholderValues(), issues, transformLiteral, out var count);

            return new PlaceholderResolution(issues.Count == 0 ? result : null, count, issues);
        }

        // One pass. With values == null it only counts (no text is built that anybody reads). The typed text between placeholders goes
        // into "literal", which is the builder itself unless the caller wants it transformed.
        private static string Scan(string text, PlaceholderValues? values, List<PlaceholderIssue>? issues, Func<string, string>? transformLiteral, out int count)
        {
            count = 0;
            var builder = new StringBuilder(text.Length);
            var literal = transformLiteral == null ? builder : new StringBuilder();
            var position = 0;

            void FlushLiteral()
            {
                if (transformLiteral != null && literal.Length > 0)
                {
                    builder.Append(transformLiteral(literal.ToString()));
                    literal.Clear();
                }
            }

            while (position < text.Length)
            {
                if (string.CompareOrdinal(text, position, EscapedOpen, 0, EscapedOpen.Length) == 0)
                {
                    FlushLiteral();
                    builder.Append(Open);
                    position += EscapedOpen.Length;
                    continue;
                }

                if (string.CompareOrdinal(text, position, Open, 0, Open.Length) == 0
                    && TryReadPlaceholder(text, position, out var parts, out var end))
                {
                    count++;
                    FlushLiteral();

                    if (values != null)
                    {
                        var value = ValueOf(parts, values, out var kind);

                        if (value == null)
                        {
                            issues?.Add(new PlaceholderIssue(kind, position, end - position));
                        }
                        else
                        {
                            builder.Append(value);
                        }
                    }

                    position = end;
                    continue;
                }

                literal.Append(text[position]);
                position++;
            }

            FlushLiteral();

            return builder.ToString();
        }

        // A placeholder: "{{", a path, "}}". The path is looked for up to the first "}}" and trimmed of space and tab.
        private static bool TryReadPlaceholder(string text, int start, out string[] parts, out int end)
        {
            parts = Array.Empty<string>();
            end = start;

            // Only as far as a placeholder can reach: a text with many "{{" and no "}}" is not read to its end for each of them.
            var searchLength = Math.Min(text.Length - (start + Open.Length), MaxPathLength + Close.Length);
            var close = text.IndexOf(Close, start + Open.Length, searchLength, StringComparison.Ordinal);

            if (close < 0)
            {
                return false;
            }

            var inner = text.Substring(start + Open.Length, close - start - Open.Length).Trim(' ', '\t');

            if (!IsPath(inner))
            {
                return false;
            }

            parts = inner.Split('.');
            end = close + Close.Length;

            return true;
        }

        // Two or more parts of letters, digits and underscores; the first one starts with a letter.
        private static bool IsPath(string inner)
        {
            if (inner.Length == 0 || !char.IsAsciiLetter(inner[0]))
            {
                return false;
            }

            var parts = 1;

            for (var i = 0; i < inner.Length; i++)
            {
                var c = inner[i];

                if (c == '.')
                {
                    if (i == inner.Length - 1 || inner[i + 1] == '.')
                    {
                        return false;
                    }

                    parts++;
                }
                else if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                {
                    return false;
                }
            }

            return parts >= 2;
        }

        private static string? ValueOf(string[] parts, PlaceholderValues values, out PlaceholderIssueKind kind)
        {
            kind = PlaceholderIssueKind.NoValue;

            switch (parts[0].ToUpperInvariant())
            {
                case "CARD":
                    if (parts.Length == 2 && Is(parts[1], "UID"))
                    {
                        return NotEmpty(values.CardUid);
                    }

                    if (parts.Length == 2 && Is(parts[1], "TYPE"))
                    {
                        return NotEmpty(values.CardType);
                    }

                    break;

                case "DATE":
                    if (parts.Length == 2 && Is(parts[1], "TODAY"))
                    {
                        return values.Today?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }

                    break;

                case "VAR":
                    if (parts.Length == 2)
                    {
                        return VariableOf(values.Variables, parts[1]);
                    }

                    break;

                case "TASK":
                    if (parts.Length == 2 && Is(parts[1], "RESULT"))
                    {
                        return NotEmpty(values.PreviousTaskResult);
                    }

                    if (parts.Length == 3 && Is(parts[2], "RESULT"))
                    {
                        return ResultOf(values.TaskResults, parts[1]);
                    }

                    break;

                default:
                    kind = PlaceholderIssueKind.UnknownGroup;

                    return null;
            }

            kind = PlaceholderIssueKind.UnknownName;

            return null;
        }

        private static bool Is(string part, string upperCaseName) => string.Equals(part, upperCaseName, StringComparison.OrdinalIgnoreCase);

        private static string? NotEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        // The variable $NAME of the run; a value that is the empty text is a value (the caller said so), a missing name is none.
        // Two spellings that differ in case only ($job and $JOB) are two variables of the run: the very spelling wins.
        private static string? VariableOf(IReadOnlyDictionary<string, string>? variables, string name)
        {
            if (variables == null)
            {
                return null;
            }

            var key = "$" + name;

            if (variables.TryGetValue(key, out var exact))
            {
                return exact;
            }

            foreach (var pair in variables)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }

            return null;
        }

        private static string? ResultOf(IReadOnlyDictionary<string, string>? results, string taskNumber)
        {
            if (results == null)
            {
                return null;
            }

            if (results.TryGetValue(taskNumber, out var exact))
            {
                return NotEmpty(exact);
            }

            return null;
        }
    }
}
