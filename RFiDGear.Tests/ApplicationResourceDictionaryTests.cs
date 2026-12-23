using System;
using System.Threading.Tasks;
using System.Windows;
using RFiDGear;
using RFiDGear.Extensions.DesfirePluginSample.ViewModel;
using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// Isolates all tests that create or depend on a WPF Application singleton so they do not
    /// run concurrently with tests that call DatabaseReaderWriter (which checks Application.Current
    /// to decide whether to use the WPF dispatcher in ExecuteOnStaThread).
    /// </summary>
    [CollectionDefinition("WpfApplication", DisableParallelization = true)]
    public class WpfApplicationCollection { }

    [Collection("WpfApplication")]
    public class ApplicationResourceDictionaryTests
    {
        [Fact]
        public async Task DesfireSampleResourceDictionary_RegistersDesfireSampleViewModel()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var app = Application.Current ?? new Application();
                var dictionary = new ResourceDictionary
                {
                    Source = new Uri("/RFiDGear.Extensions.DesfirePluginSample;component/ResourceDictionary.xaml", UriKind.RelativeOrAbsolute)
                };

                app.Resources.MergedDictionaries.Add(dictionary);

                try
                {
                    var resource = app.TryFindResource(typeof(DesfireSampleViewModel));
                    Assert.NotNull(resource);
                }
                finally
                {
                    app.Resources.MergedDictionaries.Remove(dictionary);
                }
            });
        }

        [Fact]
        public async Task TryMergeExtensionResourceDictionary_AddsDesfireSampleResourcesWhenAssemblyAvailable()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                // WPF registers the pack: URI scheme when the first Application exists, and a dictionary cannot be loaded from a component URI
                // before that. This test used to rely on the one above having run first (the order of the tests of a class follows a hash that
                // differs from build to build, so it failed in some folders and not in others).
                _ = Application.Current ?? new Application();
                var resources = new ResourceDictionary();
                var merged = App.TryMergeExtensionResourceDictionary(
                    resources,
                    "RFiDGear.Extensions.DesfirePluginSample",
                    "/RFiDGear.Extensions.DesfirePluginSample;component/ResourceDictionary.xaml");

                Assert.True(merged);
                Assert.Single(resources.MergedDictionaries);
            });
        }
    }
}
