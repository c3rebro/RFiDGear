using System;
using System.ComponentModel.Composition.Hosting;
using System.Dynamic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

using RFiDGear.Infrastructure.DI;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// What the application relies on from <see cref="ViewModelLocator"/>: a member that was set is found again by its name, by
    /// every instance, and a WPF binding to the locator resolves it. The application declares two instances in XAML (the
    /// application resources and the DESFire task view) and binds the main window with
    /// <c>{Binding Source={StaticResource Locator}, Path=MainWin}</c>; these tests pin that contract, so the way the locator
    /// exposes its members to WPF may change without the window losing its data context.
    /// </summary>
    public class ViewModelLocatorTests
    {
        [Fact]
        public void AMemberThatWasSet_IsFoundByNameThroughAnotherInstance()
        {
            var name = UniqueName();
            var viewModel = new SampleViewModel("shared");

            Assert.True(Set(new ViewModelLocator(), name, viewModel));

            // The cache is shared by every locator of the process.
            Assert.True(Get(new ViewModelLocator(), name, out var found));
            Assert.Same(viewModel, found);
        }

        [Fact]
        public void Count_GrowsByOneForANewMember_AndNotForAReplacedOne()
        {
            var locator = new ViewModelLocator();
            var name = UniqueName();
            var before = locator.Count;

            Set(locator, name, new SampleViewModel("first"));
            Assert.Equal(before + 1, locator.Count);

            Set(locator, name, new SampleViewModel("second"));
            Assert.Equal(before + 1, locator.Count);
        }

        [Fact]
        public void ASetMember_ReplacesTheOneBefore()
        {
            var locator = new ViewModelLocator();
            var name = UniqueName();
            var second = new SampleViewModel("second");

            Set(locator, name, new SampleViewModel("first"));
            Set(locator, name, second);

            Assert.True(Get(locator, name, out var found));
            Assert.Same(second, found);
        }

        [Fact]
        public async Task AWpfBinding_ToTheLocator_ResolvesAMemberByName()
        {
            var name = UniqueName();
            var viewModel = new SampleViewModel("bound");
            Set(new ViewModelLocator(), name, viewModel);

            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                // The shape of the main window: the view model is the data context, taken from the locator by name.
                var target = new FrameworkElement();
                BindingOperations.SetBinding(
                    target,
                    FrameworkElement.DataContextProperty,
                    new Binding(name) { Source = new ViewModelLocator() });

                Assert.Same(viewModel, target.DataContext);
            });
        }

        [Fact]
        public async Task AWpfBinding_ThroughTheLocator_ReadsAPropertyOfTheViewModel()
        {
            var name = UniqueName();
            Set(new ViewModelLocator(), name, new SampleViewModel("read through"));

            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var target = new TextBlock();
                BindingOperations.SetBinding(
                    target,
                    TextBlock.TextProperty,
                    new Binding(name + "." + nameof(SampleViewModel.Title)) { Source = new ViewModelLocator() });

                Assert.Equal("read through", target.Text);
            });
        }

        [Fact]
        public void Cleanup_LeavesTheMembersAndRaisesNothing()
        {
            var name = UniqueName();
            var viewModel = new SampleViewModel("kept");
            Set(new ViewModelLocator(), name, viewModel);

            ViewModelLocator.Cleanup();

            Assert.True(Get(new ViewModelLocator(), name, out var found));
            Assert.Same(viewModel, found);
        }

        [Fact]
        public void TheFirstLookup_TakesTheViewModelFromTheContainer_AndAnotherLocatorHandsOutTheSameOne()
        {
            using var container = new CompositionContainer(new TypeCatalog(typeof(ExportedByLookup)));

            // Nothing was set before: the view model comes out of the exports, by the name of its [ExportViewModel].
            Assert.True(Get(new ViewModelLocator(() => container), ExportedByLookup.ExportName, out var first));
            Assert.IsType<ExportedByLookup>(first);

            // The application has more than one locator in XAML. The second one has no container to ask and still finds it.
            Assert.True(Get(new ViewModelLocator(() => null!), ExportedByLookup.ExportName, out var second));
            Assert.Same(first, second);
        }

        [Fact]
        public async Task AWpfBinding_ResolvesTheViewModelFromTheContainerOnTheFirstLookup()
        {
            using var container = new CompositionContainer(new TypeCatalog(typeof(ExportedByBinding)));

            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                // The shape of the main window, with a container of the test in place of the one of the application.
                var window = new FrameworkElement();
                BindingOperations.SetBinding(
                    window,
                    FrameworkElement.DataContextProperty,
                    new Binding(ExportedByBinding.ExportName) { Source = new ViewModelLocator(() => container) });
                Assert.IsType<ExportedByBinding>(window.DataContext);

                // The locator that the DESFire task view declares hands out the same instance.
                var other = new FrameworkElement();
                BindingOperations.SetBinding(
                    other,
                    FrameworkElement.DataContextProperty,
                    new Binding(ExportedByBinding.ExportName) { Source = new ViewModelLocator(() => null!) });
                Assert.Same(window.DataContext, other.DataContext);
            });
        }

        [Fact]
        public void ALookupWithoutAContainer_LogsTheFailureAndAnswersWithNothing()
        {
            using var logs = CapturedLogs.Install();
            var name = UniqueName();

            var handled = new ViewModelLocator(() => null!).TryGetMember(new NameOnlyGetBinder(name), out var resolved);

            Assert.True(handled);
            Assert.Null(resolved);
            Assert.Single(logs.From(nameof(ViewModelLocator)), e => e.Level == Serilog.Events.LogEventLevel.Error);
        }

        [Fact]
        public void TheContainerSource_MustBeGiven()
        {
            Assert.Throws<ArgumentNullException>(() => new ViewModelLocator(null!));
        }

        /// <summary>A view model that only the first lookup test exports.</summary>
        [ExportViewModel(ExportedByLookup.ExportName)]
        public sealed class ExportedByLookup
        {
            internal const string ExportName = "ExportedByLookupViewModel";

            public string Title => nameof(ExportedByLookup);
        }

        /// <summary>A view model that only the binding test exports.</summary>
        [ExportViewModel(ExportedByBinding.ExportName)]
        public sealed class ExportedByBinding
        {
            internal const string ExportName = "ExportedByBindingViewModel";

            public string Title => nameof(ExportedByBinding);
        }

        private static string UniqueName() => "Vm_" + Guid.NewGuid().ToString("N");

        private static bool Set(ViewModelLocator locator, string name, object? value) =>
            locator.TrySetMember(new NameOnlySetBinder(name), value);

        private static bool Get(ViewModelLocator locator, string name, out object? value) =>
            locator.TryGetMember(new NameOnlyGetBinder(name), out value);

        private sealed class SampleViewModel
        {
            public SampleViewModel(string title)
            {
                Title = title;
            }

            public string Title { get; }
        }

        /// <summary>Carries just a member name, which is all <see cref="ViewModelLocator.TryGetMember"/> reads.</summary>
        private sealed class NameOnlyGetBinder : GetMemberBinder
        {
            public NameOnlyGetBinder(string name)
                : base(name, false)
            {
            }

            public override DynamicMetaObject FallbackGetMember(DynamicMetaObject target, DynamicMetaObject? errorSuggestion) =>
                throw new NotSupportedException();
        }

        /// <summary>Carries just a member name, which is all <see cref="ViewModelLocator.TrySetMember"/> reads.</summary>
        private sealed class NameOnlySetBinder : SetMemberBinder
        {
            public NameOnlySetBinder(string name)
                : base(name, false)
            {
            }

            public override DynamicMetaObject FallbackSetMember(DynamicMetaObject target, DynamicMetaObject value, DynamicMetaObject? errorSuggestion) =>
                throw new NotSupportedException();
        }
    }
}
