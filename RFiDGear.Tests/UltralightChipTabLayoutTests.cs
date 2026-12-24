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
    /// The tab "Chip and authentication" of the Ultralight dialog follows the tab "Create application" of the DESFire dialog: a column of
    /// labels, then the dropdowns, all starting at the same left edge and as wide as each other, with the texts under them starting at that
    /// edge too. (The dropdowns used to be in a column with a maximum width and a stretching alignment, which WPF centres: they started in
    /// the middle of the column while the texts started at its left edge.) Set <c>RFIDGEAR_RENDER_DIR</c> to a folder to get pictures.
    /// </summary>
    public class UltralightChipTabLayoutTests
    {
        private static void Layout(UserControl view, object model, double width, double height, string picture)
        {
            view.DataContext = model;
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();

            var folder = Environment.GetEnvironmentVariable("RFIDGEAR_RENDER_DIR");

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
                var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(folder, picture + ".png"));
                encoder.Save(stream);
            }
        }

        private static List<T> All<T>(DependencyObject root)
            where T : DependencyObject
        {
            var found = new List<T>();

            void Walk(DependencyObject parent)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);

                    if (child is T match)
                    {
                        found.Add(match);
                    }

                    // What is inside a dropdown (its text, its popup) is part of it.
                    if (child is not ComboBox)
                    {
                        Walk(child);
                    }
                }
            }

            Walk(root);

            return found;
        }

        // A view that is not in a window is never "visible" for WPF (IsVisible), so what is shown is what is not collapsed and has a size.
        private static bool Shown(FrameworkElement element) => element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0;

        private static double Left(FrameworkElement element, Visual ancestor) => element.TransformToAncestor(ancestor).Transform(new Point(0, 0)).X;

        private static double Right(FrameworkElement element, Visual ancestor) => Left(element, ancestor) + element.ActualWidth;

        private static MifareUltralightSetupViewModel Task() => new MifareUltralightSetupViewModel { SelectedTaskType = TaskType_MifareUltralightTask.ReadData, CurrentTaskIndex = "0" };

        [Theory]
        [InlineData(560)]
        [InlineData(760)]
        [InlineData(1100)]
        public async Task TheDropdowns_StartAtOneEdge_AreAsWideAsEachOther_AndTheTextsUnderThemStartThere(double width)
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var chip = new TabPageMifareUltralightChipView();
                Layout(chip, Task(), width, 520, "ultralight-chip-" + width);

                var dropdowns = All<ComboBox>(chip).Where(Shown).ToList();
                var grid = Assert.IsType<Grid>(dropdowns[0].Parent);
                var texts = grid.Children.OfType<TextBlock>().ToList();
                var check = grid.Children.OfType<CheckBox>().Single();
                var labels = grid.Children.OfType<Label>().ToList();

                Assert.Equal(2, dropdowns.Count);
                Assert.Equal(Left(dropdowns[0], chip), Left(dropdowns[1], chip), 0.5);
                Assert.Equal(dropdowns[0].ActualWidth, dropdowns[1].ActualWidth, 0.5);

                // The hint and the box start where the dropdowns start (they stand in the column of the dropdowns and the one after it).
                Assert.Equal(Left(dropdowns[0], chip), Left(texts[0], chip), 0.5);
                Assert.Equal(Left(dropdowns[0], chip), Left(check, chip), 0.5);

                // Right of the labels, and inside the tab.
                Assert.All(labels, label => Assert.True(Right(label, chip) <= Left(dropdowns[0], chip) + 0.5, "a label reaches into the dropdowns"));
                Assert.All(dropdowns, box => Assert.True(Right(box, chip) <= width, "a dropdown is wider than the tab"));
                Assert.All(texts, text => Assert.True(Right(text, chip) <= width + 0.5, "a text is wider than the tab"));
            });
        }

        [Fact]
        public async Task TheDropdowns_StartWhereTheKeyTypeDropdownStartsInTheCreateApplicationTabOfTheDesfireDialog()
        {
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                var chip = new TabPageMifareUltralightChipView();
                Layout(chip, Task(), 860, 520, "ultralight-chip");

                var createApp = new TabPageMifareDesfireAppCreationView();
                Layout(createApp, new MifareDesfireSetupViewModel { SelectedTaskType = TaskType_MifareDesfireTask.CreateApplication, CurrentTaskIndex = "0" }, 860, 520, "desfire-create-app");

                var ultralight = All<ComboBox>(chip).First(Shown);
                var keyType = All<ComboBox>(createApp).First(Shown);

                Assert.Equal(Left(keyType, createApp), Left(ultralight, chip), 1.0);
                Assert.Equal(keyType.Height, ultralight.Height, 0.5);
            });
        }
    }
}
