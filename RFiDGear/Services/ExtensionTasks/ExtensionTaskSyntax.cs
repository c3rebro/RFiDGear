#nullable enable
using System.Xml;

namespace RFiDGear.Services.ExtensionTasks
{
    /// <summary>
    /// The shape of a kind id, which ends up in project files. It is checked by hand, character by character: a regular expression
    /// would let a trailing line feed through <c>$</c>.
    /// </summary>
    internal static class ExtensionTaskKindSyntax
    {
        /// <summary>Gets the longest kind id.</summary>
        internal static int MaxKindIdLength => 64;

        /// <summary>
        /// Returns whether <paramref name="id"/> is a valid kind id: 1 to 64 lower-case ASCII letters, digits, <c>.</c>, <c>_</c> or
        /// <c>-</c>, compared ordinally.
        /// </summary>
        /// <param name="id">The text to check.</param>
        /// <returns><see langword="true"/> when it is a valid id.</returns>
        internal static bool IsValidKindId(string? id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxKindIdLength)
            {
                return false;
            }

            foreach (var c in id)
            {
                var allowed = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-';

                if (!allowed)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The settings text of a task of an extension: what the project can keep.</summary>
    internal static class ExtensionTaskPayload
    {
        /// <summary>Gets the longest payload, in characters.</summary>
        internal static int MaxLength => 1_048_576;

        /// <summary>
        /// Returns whether a payload can be saved in a project and read back as it was: it has no character that XML 1.0 forbids
        /// (control characters but tab, line feed and carriage return, lone surrogates), and it is not longer than
        /// <see cref="MaxLength"/>.
        /// </summary>
        /// <param name="payload">The text.</param>
        /// <returns><see langword="true"/> when it can be saved.</returns>
        internal static bool IsStorable(string? payload)
        {
            if (payload == null || payload.Length > MaxLength)
            {
                return false;
            }

            for (var i = 0; i < payload.Length; i++)
            {
                var c = payload[i];

                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= payload.Length || !char.IsLowSurrogate(payload[i + 1]))
                    {
                        return false;
                    }

                    i++;
                }
                else if (char.IsLowSurrogate(c) || !XmlConvert.IsXmlChar(c))
                {
                    // A low surrogate without its high one is not text; XmlConvert does not say so for a single char.
                    return false;
                }
            }

            return true;
        }
    }
}
