using System;
using System.ComponentModel.Composition;

namespace RFiDGear.Infrastructure.DI
{
    /// <summary>
    /// Exports a view model under the contract <c>"ViewModel"</c> and gives it a name, by which <see cref="ViewModelLocator"/>
    /// hands it to XAML. The name is the metadata that <see cref="Interfaces.IViewModelMetadata"/> reads.
    /// </summary>
    [MetadataAttribute]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false)]
    public class ExportViewModel : ExportAttribute
    {
        private const string ViewModelContract = "ViewModel";

        /// <summary>
        /// Exports a view model without a name. The locator cannot find it.
        /// </summary>
        public ExportViewModel()
            : base(ViewModelContract)
        {
        }

        /// <summary>
        /// Exports a view model under a name.
        /// </summary>
        /// <param name="name">The name that a binding to the locator uses, for example <c>MainWin</c>.</param>
        /// <param name="isStatic">Has no effect. It is kept so that code that passes it still compiles.</param>
        public ExportViewModel(string name, bool isStatic = false)
            : base(ViewModelContract)
        {
            Name = name;
        }

        /// <summary>
        /// The name of the exported view model; <c>null</c> when it was exported without one.
        /// </summary>
        public string Name { get; }
    }
}
