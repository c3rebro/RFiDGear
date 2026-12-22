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

using RFiDGear.Infrastructure.Tasks;
using RFiDGear.View;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests
{
    /// <summary>
    /// The two tabs of the DESFire dialog that got boxes for the ISO names (the application: the ISO ID of the DF and the DF name; the
    /// file: the ISO file ID): the boxes are there, bound to the right properties, in the mode that shows them, and nothing of what the tab
    /// shows lies on top of anything else (a box in a wrong row of the grid would). Set <c>RFIDGEAR_RENDER_DIR</c> to a folder to get the
    /// tabs as pictures.
    /// </summary>
    public class DesfireIsoDialogLayoutTests
    {
        private static UserControl Show(UserControl view, MifareDesfireSetupViewModel model)
        {
            view.DataContext = model;
            view.Measure(new Size(760, 560));
            view.Arrange(new Rect(0, 0, 760, 560));
            view.UpdateLayout();

            var folder = Environment.GetEnvironmentVariable("RFIDGEAR_RENDER_DIR");

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
                var bitmap = new RenderTargetBitmap(760, 560, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(folder, $"{view.GetType().Name}-{model.SelectedTaskType}.png"));
                encoder.Save(stream);
            }

            return view;
        }

        // Every control that is shown and takes room, with the rectangle it fills in the tab.
        private static List<(FrameworkElement Control, Rect Bounds)> Shown(UserControl view)
        {
            var found = new List<(FrameworkElement, Rect)>();

            void Walk(DependencyObject parent)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);

                    if (child is FrameworkElement element && (element is Label || element is TextBox || element is ComboBox || element is Button || element is CheckBox)
                        && element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0)
                    {
                        var origin = element.TransformToAncestor(view).Transform(new Point(0, 0));
                        found.Add((element, new Rect(origin, new Size(element.ActualWidth, element.ActualHeight))));

                        continue;   // what is inside a control (the box in a combo box) is part of it
                    }

                    Walk(child);
                }
            }

            Walk(view);

            return found;
        }

        private static void AssertNothingOverlaps(UserControl view)
        {
            var shown = Shown(view);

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

        private static TextBox BoxBoundTo(UserControl view, string property) =>
            Shown(view).Select(entry => entry.Control).OfType<TextBox>()
                .Single(box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == property);

        [Fact]
        public async Task TheApplicationTab_ShowsTheIsoBoxesWhenAnApplicationIsCreated_AndNothingLiesOnAnythingElse()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var model = new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.CreateApplication, IsoAppFileId = "E110", IsoAppDfName = "D2760000850101" };
                var view = Show(new TabPageMifareDesfireAppCreationView(), model);

                Assert.Equal("E110", BoxBoundTo(view, nameof(MifareDesfireSetupViewModel.IsoAppFileId)).Text);
                Assert.Equal("D2760000850101", BoxBoundTo(view, nameof(MifareDesfireSetupViewModel.IsoAppDfName)).Text);
                AssertNothingOverlaps(view);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheApplicationTab_HidesTheIsoBoxesWhenAnApplicationIsDeleted_AndNothingLiesOnAnythingElse()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var model = new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.DeleteApplication };
                var view = Show(new TabPageMifareDesfireAppCreationView(), model);

                Assert.DoesNotContain(Shown(view).Select(entry => entry.Control).OfType<TextBox>(), box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(MifareDesfireSetupViewModel.IsoAppFileId));
                AssertNothingOverlaps(view);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public async Task TheFileTab_ShowsTheIsoBoxWhenAFileIsCreated_AndNothingLiesOnAnythingElse()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var model = new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.CreateFile, IsoNewFileId = "E103" };
                var view = Show(new TabPageMifareDesfireFileMasteringView(), model);

                Assert.Equal("E103", BoxBoundTo(view, nameof(MifareDesfireSetupViewModel.IsoNewFileId)).Text);
                AssertNothingOverlaps(view);

                return Task.CompletedTask;
            });
        }
    }
}
