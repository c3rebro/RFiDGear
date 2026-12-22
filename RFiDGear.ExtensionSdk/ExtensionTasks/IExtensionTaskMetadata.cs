namespace RFiDGear.ExtensionSdk
{
    /// <summary>
    /// The metadata of a kind of task, as <see cref="ExtensionTaskAttribute"/> exports it. The host reads the list of kinds
    /// through this view; an extension has no reason to implement it.
    /// </summary>
    public interface IExtensionTaskMetadata
    {
        /// <summary>Gets the kind id stored in projects.</summary>
        string Id { get; }

        /// <summary>Gets the name shown to the user.</summary>
        string DisplayName { get; }
    }
}
