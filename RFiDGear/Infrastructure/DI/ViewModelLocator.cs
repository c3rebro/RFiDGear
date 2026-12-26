using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.ComponentModel.Composition.Hosting;
using System.Dynamic;
using System.Linq;

using RFiDGear.Infrastructure.DI.Interfaces;

using Serilog;

namespace RFiDGear.Infrastructure.DI
{
    /// <summary>
    /// Gives XAML the view models of the application by name. A binding such as
    /// <c>{Binding Source={StaticResource Locator}, Path=MainWin}</c> asks for the view model that is exported as
    /// <c>[ExportViewModel("MainWin")]</c>; the locator looks it up in the MEF container the first time and keeps it.
    /// </summary>
    /// <remarks>
    /// The members are dynamic, so WPF reads them through <see cref="DynamicObject"/> and no type descriptor is needed. The view
    /// models that were found are kept for the whole process, not for one instance: the application declares more than one
    /// locator in XAML, and each of them has to hand out the same view model.
    /// </remarks>
    public class ViewModelLocator : DynamicObject
    {
        // The view models by their name, shared by every locator of the process.
        private static readonly ConcurrentDictionary<string, object> KnownViewModels = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);

        // Where the exports come from; the container of the application unless a test says otherwise.
        private readonly Func<CompositionContainer> _containerSource;

        /// <summary>
        /// Creates a locator that takes the view models from the container of the application.
        /// </summary>
        public ViewModelLocator()
            : this(ContainerOfTheApplication)
        {
        }

        /// <summary>
        /// Creates a locator that takes the view models from another container: the test seam.
        /// </summary>
        /// <param name="containerSource">Gives the container to compose the locator from; may give <c>null</c>.</param>
        internal ViewModelLocator(Func<CompositionContainer> containerSource)
        {
            _containerSource = containerSource ?? throw new ArgumentNullException(nameof(containerSource));
        }

        /// <summary>
        /// The exported view models, filled when this locator composes itself on its first lookup.
        /// </summary>
        [ImportMany("ViewModel", AllowRecomposition = true)]
        private IEnumerable<Lazy<object, IViewModelMetadata>> ViewModels { get; set; }

        /// <summary>
        /// The number of view models, and other members that were set, that the locators of the process know.
        /// </summary>
        public int Count => KnownViewModels.Count;

        /// <summary>
        /// Looks a view model up by the name of the member: in what is known already, otherwise among the exports.
        /// </summary>
        /// <param name="binder">The member that is asked for.</param>
        /// <param name="result">The view model; <c>null</c> when it could not be found.</param>
        /// <returns>
        /// <c>true</c> when the lookup is answered, also when it ended in a logged failure and <paramref name="result"/> is
        /// <c>null</c>, so that a binding to a missing view model shows nothing instead of throwing.
        /// <c>false</c> when the export exists and has no value.
        /// </returns>
        public override bool TryGetMember(GetMemberBinder binder, out object result)
        {
            var name = binder.Name;
            if (KnownViewModels.TryGetValue(name, out result))
            {
                return true;
            }

            try
            {
                result = Resolve(name);
                return result != null;
            }
            catch (Exception ex)
            {
                Log.ForContext<ViewModelLocator>().Error(ex, "Could not resolve the view model {ViewModelName}", name);
                result = null;
                return true;
            }
        }

        /// <summary>
        /// Puts a view model under a name, replacing the one that was there.
        /// </summary>
        /// <param name="binder">The member that is set.</param>
        /// <param name="value">The view model.</param>
        /// <returns>Always <c>true</c>.</returns>
        public override bool TrySetMember(SetMemberBinder binder, object value)
        {
            KnownViewModels[binder.Name] = value;
            return true;
        }

        /// <summary>
        /// The names of the view models that are known so far (a debugger and design tools show them).
        /// </summary>
        /// <returns>A copy of the names at this moment.</returns>
        public override IEnumerable<string> GetDynamicMemberNames()
        {
            return KnownViewModels.Keys.ToList();
        }

        /// <summary>
        /// Kept for callers of earlier versions. The view models of the application have no clean-up call of their own, so it
        /// does nothing.
        /// </summary>
        public static void Cleanup()
        {
            // Nothing to do: the view models that the locator holds have no clean-up call.
        }

        private object Resolve(string name)
        {
            if (ViewModels == null)
            {
                _containerSource()?.ComposeParts(this);
            }

            var viewModel = ViewModels
                .Single(export => string.Equals(export.Metadata.Name, name, StringComparison.Ordinal))
                .Value;

            if (viewModel != null)
            {
                KnownViewModels[name] = viewModel;
            }

            return viewModel;
        }

        private static CompositionContainer ContainerOfTheApplication()
        {
            MefHelper.Instance.EnsureCompose();
            return MefHelper.Instance.Container;
        }
    }
}
