using System;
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
