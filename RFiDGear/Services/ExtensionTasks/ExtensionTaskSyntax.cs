#nullable enable
using System;
using System.Buffers;
using System.Text;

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
        // The characters that XML 1.0 allows in a text: tab, line feed, carriage return, and everything from the space on but the
        // surrogates and the two non-characters at the end of the first plane.
        private static bool IsXmlCharacter(int value) =>
            value is 0x9 or 0xA or 0xD
            || (value >= 0x20 && value <= 0xD7FF)
            || (value >= 0xE000 && value <= 0xFFFD)
            || (value >= 0x10000 && value <= 0x10FFFF);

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

            var at = 0;

            while (at < payload.Length)
            {
                // A surrogate pair is one character; a lone surrogate is no character at all (the status says so).
                if (Rune.DecodeFromUtf16(payload.AsSpan(at), out var rune, out var consumed) != OperationStatus.Done || !IsXmlCharacter(rune.Value))
                {
                    return false;
                }

                at += consumed;
            }

            return true;
        }
    }
}
