namespace RFiDGear.Infrastructure.DI.Interfaces
{
    /// <summary>
    /// The metadata view of a view model that was exported with <see cref="ExportViewModel"/>: what MEF reads from the
    /// attribute without creating the view model.
    /// </summary>
    public interface IViewModelMetadata
    {
        /// <summary>
        /// The name that the view model is exported under.
        /// </summary>
        string Name { get; }
    }
}
