using System;
using System.ComponentModel.Composition;
using RFiDGear.UI.UIExtensions.Interfaces;

namespace RFiDGear.UI.UIExtensions
{
    /// <summary>
    /// Exports a class as an extension of the user interface. The properties are the metadata of the export; the host reads
    /// them through <see cref="IUIExtensionDetails"/> to list and place the extension without creating it.
    /// </summary>
    [MetadataAttribute]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false)]
    public class UiExtensionAttribute : ExportAttribute
    {
        /// <summary>
        /// Exports under the contract <see cref="IUIExtension"/>.
        /// </summary>
        public UiExtensionAttribute()
            : base(typeof(IUIExtension))
        {
        }

        /// <summary>
        /// The group that the extension is listed under.
        /// </summary>
        public string Category { get; set; }

        /// <summary>
        /// The address of the icon of the extension.
        /// </summary>
        public string IconUri { get; set; }

        /// <summary>
        /// The name that the host shows.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Where the extension comes in its list; lower numbers come first.
        /// </summary>
        public int SortOrder { get; set; }

        /// <summary>
        /// The address of the page that the host opens for the extension.
        /// </summary>
        public string Uri { get; set; }

        /// <summary>
        /// Declares which host region this extension targets.
        /// Defaults to <see cref="HostPlacement.CardTask"/> for backward compatibility.
        /// </summary>
        public HostPlacement HostPlacement { get; set; }
    }
}
