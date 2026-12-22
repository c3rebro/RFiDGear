#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using RFiDGear.Contracts;
using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.View;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// The window of a task of an extension (<see cref="ExtensionTaskView"/>) as it is laid out: the editor of the extension where there is
    /// one and the text of the settings where there is none, the notice for a kind that is not installed, the boxes of the indexes that turn
    /// red when they are wrong, and nothing that lies on top of anything else. Set <c>RFIDGEAR_RENDER_DIR</c> to a folder to get the window
    /// as pictures.
    /// </summary>
    public class ExtensionTaskViewLayoutTests
    {
        private sealed class OneBoxEditor : IExtensionTaskEditor, IExtensionTaskEditorSource
        {
            private readonly TextBox _box = new TextBox { Name = "ExtensionEditorBox", MinHeight = 80, AcceptsReturn = true };

            public FrameworkElement View => _box;

            public string GetPayload() => _box.Text;

            public IExtensionTaskEditor CreateEditor(string payload)
            {
                _box.Text = payload;

                return this;
            }
        }

        private sealed class EditorKind : IExtensionTask, IExtensionTaskEditorSource
        {
            public string CreateDefaultPayload() => "<default/>";

            public string? Validate(string payload)
            {
                _ = payload;

                return null;
            }

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, System.Threading.CancellationToken cancellationToken)
            {
                _ = context;
                _ = cancellationToken;

                return Task.FromResult(ExtensionTaskResult.Success);
            }

            public IExtensionTaskEditor CreateEditor(string payload) => new OneBoxEditor().CreateEditor(payload);
        }

        private static ExtensionTaskView Show(ExtensionTaskDialogViewModel model, string picture)
        {
            var window = new ExtensionTaskView { DataContext = model };
            var content = (FrameworkElement)window.Content;

            // The window is measured and arranged without being shown: what a window does when it opens, without the screen.
            content.Measure(new Size(860, 640));
            content.Arrange(new Rect(0, 0, 860, 640));
            content.UpdateLayout();

            var folder = Environment.GetEnvironmentVariable("RFIDGEAR_RENDER_DIR");

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
                var bitmap = new RenderTargetBitmap(860, 640, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(folder, $"ExtensionTaskView-{picture}.png"));
                encoder.Save(stream);
            }

            return window;
        }

        private static List<(FrameworkElement Control, Rect Bounds)> Shown(FrameworkElement root)
        {
            var found = new List<(FrameworkElement, Rect)>();

            void Walk(DependencyObject parent)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);

                    if (child is FrameworkElement element && (element is Label || element is TextBox || element is ComboBox || element is Button || element is TextBlock)
                        && element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0)
                    {
                        var origin = element.TransformToAncestor(root).Transform(new Point(0, 0));
                        found.Add((element, new Rect(origin, new Size(element.ActualWidth, element.ActualHeight))));

                        continue;
                    }

                    Walk(child);
                }
            }

            Walk(root);

            return found;
        }

        private static void AssertNothingOverlaps(FrameworkElement root)
        {
            var shown = Shown(root);

            for (var i = 0; i < shown.Count; i++)
            {
                for (var j = i + 1; j < shown.Count; j++)
                {
                    var overlap = Rect.Intersect(shown[i].Bounds, shown[j].Bounds);

                    Assert.False(
                        !overlap.IsEmpty && overlap.Width > 1 && overlap.Height > 1,
                        $"{shown[i].Control.GetType().Name} and {shown[j].Control.GetType().Name} overlap at {shown[i].Bounds} and {shown[j].Bounds}.");
                }
            }
        }

        private static ExtensionTaskDialogViewModel Dialog(IExtensionTask? kind, string? kindId = "a.task", ExtensionTaskViewModel? edited = null, params object[] tasks)
        {
            var registry = kind == null
                ? ExtensionTaskRegistry.Empty
                : ExtensionTaskRegistry.Create(new[] { ExtensionTaskRegistryTests.Export("a.task", kind, "The Task") });

            return new ExtensionTaskDialogViewModel(registry, edited, kindId, "<default/>", tasks) { Caption = "Add / Edit Extension Task" };
        }

        [Fact]
        public async Task AKindWithAnEditor_ShowsTheEditor_AndNotTheText()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var window = Show(Dialog(new EditorKind()), "with-editor");
                var root = (FrameworkElement)window.Content;

                var editor = Shown(root).Select(entry => entry.Control).OfType<TextBox>().Single(box => box.Name == "ExtensionEditorBox");
                Assert.Equal("<default/>", editor.Text);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("PayloadBox")).Visibility);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("EditorHost")).Visibility);
                AssertNothingOverlaps(root);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task AKindWithoutAnEditor_ShowsTheSettingsAsText()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var window = Show(Dialog(new ExtensionTaskRegistryTests.ScriptedTask()), "text");
                var root = (FrameworkElement)window.Content;

                var box = (TextBox)window.FindName("PayloadBox");
                Assert.Equal(Visibility.Visible, box.Visibility);
                Assert.Equal("<default/>", box.Text);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("EditorHost")).Visibility);
                Assert.Contains(Shown(root), entry => entry.Control is TextBlock text && text.Text == "The Task");
                AssertNothingOverlaps(root);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task AKindThatIsNotInstalled_ShowsTheNoticeAndTheSettingsAsText()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var edited = new ExtensionTaskViewModel { KindId = "only.on.another.pc", Payload = "{\"x\":1}", CurrentTaskIndex = "1" };
                var window = Show(Dialog(null, null, edited, edited), "not-installed");
                var root = (FrameworkElement)window.Content;

                Assert.Contains(Shown(root), entry => entry.Control is TextBlock text && text.Text == ResourceLoader.GetResource("labelContentExtensionTaskMissing"));
                Assert.Contains(Shown(root), entry => entry.Control is TextBlock text && text.Text == "only.on.another.pc");
                Assert.Equal("{\"x\":1}", ((TextBox)window.FindName("PayloadBox")).Text);
                AssertNothingOverlaps(root);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task AKindThatIsInstalled_ShowsNoNotice()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var window = Show(Dialog(new ExtensionTaskRegistryTests.ScriptedTask()), "installed");
                var root = (FrameworkElement)window.Content;

                Assert.DoesNotContain(Shown(root), entry => entry.Control is TextBlock text && text.Text == ResourceLoader.GetResource("labelContentExtensionTaskMissing"));

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheBoxesOfTheIndexes_TurnRedWhenTheIndexIsWrong_AndGreenWhenItIsRight()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var taken = new ExtensionTaskViewModel { KindId = "a.task", CurrentTaskIndex = "1" };
                var model = Dialog(new ExtensionTaskRegistryTests.ScriptedTask(), "a.task", null, taken);
                var window = Show(model, "indexes");
                var index = (TextBox)window.FindName("TaskIndexBox");
                var condition = (TextBox)window.FindName("ConditionIndexBox");

                Assert.Equal("2", index.Text);
                Assert.Equal(Brushes.Green, index.Foreground);

                model.Draft.CurrentTaskIndex = "1";
                model.Draft.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                model.Draft.SelectedExecuteConditionTaskIndex = "77";
                ((FrameworkElement)window.Content).UpdateLayout();

                Assert.Equal("1", index.Text);
                Assert.Equal(Brushes.Red, index.Background);
                Assert.Equal(Brushes.Red, condition.Background);

                model.Draft.SelectedExecuteConditionTaskIndex = "1";
                ((FrameworkElement)window.Content).UpdateLayout();

                Assert.Equal(Brushes.Green, condition.Foreground);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheMessageOfAConfirmationThatFailed_IsShown()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var model = Dialog(new ExtensionTaskRegistryTests.ScriptedTask { ValidateWith = _ => "The text is wrong." });
                var window = Show(model, "status");

                Assert.False(await model.PrepareAsync());
                ((FrameworkElement)window.Content).UpdateLayout();

                Assert.Contains(Shown((FrameworkElement)window.Content), entry => entry.Control is TextBlock text && text.Text == "The text is wrong.");
            });
        }
    }
}
