#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RFiDGear.Services.ExtensionTasks
{
    /// <summary>
    /// One entry of the menu "Extension tasks": either a kind of task that a person can add (it has a <see cref="KindId"/>), or a group of
    /// them that opens another list (it has <see cref="Children"/> and no kind).
    /// </summary>
    public sealed class ExtensionTaskMenuNode
    {
        /// <summary>Creates an entry.</summary>
        /// <param name="header">The text of the entry.</param>
        /// <param name="kindId">The id of the kind of task that the entry adds; <see langword="null"/> for a group.</param>
        /// <param name="children">The entries below a group; none for a kind of task.</param>
        public ExtensionTaskMenuNode(string header, string? kindId, IReadOnlyList<ExtensionTaskMenuNode>? children = null)
        {
            Header = header ?? throw new ArgumentNullException(nameof(header));
            KindId = kindId;
            Children = children ?? Array.Empty<ExtensionTaskMenuNode>();
        }

        /// <summary>Gets the text of the entry.</summary>
        public string Header { get; }

        /// <summary>Gets the id of the kind of task that the entry adds, or <see langword="null"/> for a group.</summary>
        public string? KindId { get; }

        /// <summary>Gets the entries below a group; empty for a kind of task.</summary>
        public IReadOnlyList<ExtensionTaskMenuNode> Children { get; }

        /// <summary>Gets a value indicating whether the entry is a group (it adds nothing itself).</summary>
        public bool IsGroup => KindId == null;
    }

    /// <summary>
    /// Makes the menu of the kinds of task that extensions add. An extension names a kind <c>"Group: Name"</c> to have it listed under a
    /// submenu <c>Group</c> as <c>Name</c> (the NFC extension names its six kinds <c>"NFC: Read NDEF message"</c> and so on); a name
    /// without that form stays an entry of its own. The name is not changed anywhere else: the list of tasks and the dialog show it whole.
    /// </summary>
    public static class ExtensionTaskMenuBuilder
    {
        /// <summary>What separates the group from the name in the display name of a kind: a colon and a space.</summary>
        internal const string GroupSeparator = ": ";

        /// <summary>Makes the entries of the menu, in the order of the kinds: a group stands where its first kind stands.</summary>
        /// <param name="kinds">The kinds of task that are installed.</param>
        /// <returns>The entries: groups with their kinds below them, and the kinds that have no group.</returns>
        public static IReadOnlyList<ExtensionTaskMenuNode> Build(IEnumerable<ExtensionTaskKindInfo> kinds)
        {
            ArgumentNullException.ThrowIfNull(kinds);

            var slots = new List<(string? Group, ExtensionTaskMenuNode? Single, List<ExtensionTaskMenuNode> Members)>();

            foreach (var kind in kinds)
            {
                var (group, name) = Split(kind.DisplayName);

                if (group == null)
                {
                    slots.Add((null, new ExtensionTaskMenuNode(kind.DisplayName, kind.Id), new List<ExtensionTaskMenuNode>()));

                    continue;
                }

                var existing = slots.FindIndex(slot => slot.Group != null && string.Equals(slot.Group, group, StringComparison.OrdinalIgnoreCase));
                if (existing < 0)
                {
                    slots.Add((group, null, new List<ExtensionTaskMenuNode>()));
                    existing = slots.Count - 1;
                }

                slots[existing].Members.Add(new ExtensionTaskMenuNode(name, kind.Id));
            }

            return slots
                .Select(slot => slot.Single ?? new ExtensionTaskMenuNode(slot.Group!, null, slot.Members))
                .ToList();
        }

        /// <summary>
        /// Splits a display name at its first <see cref="GroupSeparator"/>. A name that has none, or whose group or name would be empty,
        /// has no group.
        /// </summary>
        /// <param name="displayName">The display name of a kind.</param>
        /// <returns>The group and the name, or no group and the whole name.</returns>
        internal static (string? Group, string Name) Split(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return (null, displayName ?? string.Empty);
            }

            var at = displayName.IndexOf(GroupSeparator, StringComparison.Ordinal);
            if (at <= 0)
            {
                return (null, displayName);
            }

            var group = displayName.Substring(0, at).Trim();
            var name = displayName.Substring(at + GroupSeparator.Length).Trim();

            return group.Length == 0 || name.Length == 0 ? (null, displayName) : (group, name);
        }
    }
}
