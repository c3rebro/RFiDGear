namespace RFiDGear.UI.UIExtensions.Interfaces
{
    /// <summary>
    /// The metadata of an <see cref="IUIExtension"/> export: the properties that <see cref="UiExtensionAttribute"/> carries,
    /// under the same names. The host reads them to list and place an extension without creating it.
    /// </summary>
    public interface IUIExtensionDetails
    {
        /// <summary>
        /// The group that the extension is listed under.
        /// </summary>
        string Category { get; }

        /// <summary>
        /// The address of the icon of the extension.
        /// </summary>
        string IconUri { get; }

        /// <summary>
        /// The name that the host shows.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// The address of the page that the host opens for the extension.
        /// </summary>
        string Uri { get; }

        /// <summary>
        /// Where the extension comes in its list; lower numbers come first.
        /// </summary>
        int SortOrder { get; }

        /// <summary>
        /// Host region the extension targets. Defaults to <see cref="UIExtensions.HostPlacement.CardTask"/>
        /// for extensions compiled against earlier versions of the attribute.
        /// </summary>
        HostPlacement HostPlacement { get; }
    }
}
