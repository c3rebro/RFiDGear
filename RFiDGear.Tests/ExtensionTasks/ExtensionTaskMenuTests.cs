#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;

using CommunityToolkit.Mvvm.Input;

using RFiDGear.Services.ExtensionTasks;
using RFiDGear.ViewModel;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// The menu of the kinds of task that extensions add: a kind named <c>"Group: Name"</c> is listed as <c>Name</c> below a submenu
    /// <c>Group</c> (the six kinds of the NFC extension below "NFC"), and the menu item of the NFC Type 4 preset stands apart at the end of
    /// the Mifare submenu, below a separator, with a tooltip (it adds five tasks at once and opens no dialog, unlike the entries above it).
    /// </summary>
    public class ExtensionTaskMenuTests
    {
        private static ExtensionTaskKindInfo Kind(string id, string displayName) => new ExtensionTaskKindInfo(id, displayName);

        private static readonly ExtensionTaskKindInfo[] NfcKinds =
        {
            Kind("nfc.check", "NFC: Check compatibility"),
            Kind("nfc.read", "NFC: Read NDEF message"),
            Kind("nfc.write", "NFC: Write NDEF message"),
            Kind("nfc.verify", "NFC: Verify NDEF message"),
            Kind("nfc.clear", "NFC: Clear NDEF message"),
            Kind("nfc.export", "NFC: Export NDEF message"),
        };

        // ── the entries ───────────────────────────────────────────────────────

        [Fact]
        public void TheSixKindsOfTheNfcExtension_AreListedBelowOneGroupNfc_InTheirOrder_WithTheirIds()
        {
            var menu = ExtensionTaskMenuBuilder.Build(NfcKinds);

            var group = Assert.Single(menu);
            Assert.Equal("NFC", group.Header);
            Assert.True(group.IsGroup);
            Assert.Null(group.KindId);
            Assert.Equal(
                new[] { "Check compatibility", "Read NDEF message", "Write NDEF message", "Verify NDEF message", "Clear NDEF message", "Export NDEF message" },
                group.Children.Select(child => child.Header));
            Assert.Equal(NfcKinds.Select(kind => kind.Id), group.Children.Select(child => child.KindId));
            Assert.All(group.Children, child => Assert.False(child.IsGroup));
            Assert.All(group.Children, child => Assert.Empty(child.Children));
        }

        [Fact]
        public void AKindWithoutAGroup_StaysAnEntryOfItsOwn_AndAGroupStandsWhereItsFirstKindStands()
        {
            var menu = ExtensionTaskMenuBuilder.Build(new[]
            {
                Kind("a.one", "Alpha: One"),
                Kind("b.solo", "Solo task"),
                Kind("a.two", "Alpha: Two"),
                Kind("c.x", "Gamma: X"),
            });

            Assert.Equal(new[] { "Alpha", "Solo task", "Gamma" }, menu.Select(node => node.Header));
            Assert.Equal(new[] { "One", "Two" }, menu[0].Children.Select(child => child.Header));
            Assert.False(menu[1].IsGroup);
            Assert.Equal("b.solo", menu[1].KindId);
            Assert.True(menu[2].IsGroup);
        }

        [Fact]
        public void TheGroupsOfTwoExtensions_AreOneGroup_WhateverTheLetterCase()
        {
            var menu = ExtensionTaskMenuBuilder.Build(new[] { Kind("x.1", "NFC: One"), Kind("y.1", "nfc: Two") });

            var group = Assert.Single(menu);
            Assert.Equal("NFC", group.Header);
            Assert.Equal(new[] { "x.1", "y.1" }, group.Children.Select(child => child.KindId));
        }

        [Theory]
        [InlineData(": no group")]
        [InlineData("no name: ")]
        [InlineData("a:b")]
        [InlineData("a :b")]
        [InlineData("plain name")]
        [InlineData("   ")]
        public void ANameThatOnlyLooksLikeAGroup_IsNotSplit(string displayName)
        {
            var menu = ExtensionTaskMenuBuilder.Build(new[] { Kind("k", displayName) });

            var entry = Assert.Single(menu);
            Assert.False(entry.IsGroup);
            Assert.Equal(displayName, entry.Header);
            Assert.Equal("k", entry.KindId);
        }

        [Fact]
        public void OnlyTheFirstSeparatorSplits()
        {
            var menu = ExtensionTaskMenuBuilder.Build(new[] { Kind("k", "A: B: C") });

            var group = Assert.Single(menu);
            Assert.Equal("A", group.Header);
            Assert.Equal("B: C", Assert.Single(group.Children).Header);
        }

        [Fact]
        public void NoKinds_GiveNoEntries()
        {
            Assert.Empty(ExtensionTaskMenuBuilder.Build(Array.Empty<ExtensionTaskKindInfo>()));
            Assert.Throws<ArgumentNullException>(() => ExtensionTaskMenuBuilder.Build(null!));
        }

        // ── the window ────────────────────────────────────────────────────────

        private static XDocument MainWindowXaml() =>
            XDocument.Load(Path.Combine(DotNetTool.RepositoryRoot(), "RFiDGear", "Views", "MainWindow.xaml"));

        private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        private static XElement MenuItemWithHeader(XDocument document, string resourceKey) =>
            document.Descendants(Presentation + "MenuItem")
                .Single(item => ((string?)item.Attribute("Header") ?? string.Empty).Contains("'" + resourceKey + "'", StringComparison.Ordinal));

        [Fact]
        public void TheType4Entry_IsTheLastOfTheMifareSubmenu_BelowASeparator_AndHasATooltip()
        {
            var mifare = MenuItemWithHeader(MainWindowXaml(), "menuItemMifareHeader");
            var children = mifare.Elements().ToList();

            var preset = children[^1];
            Assert.Equal("MenuItem", preset.Name.LocalName);
            Assert.Contains("AddType4TagTasksCommand", (string?)preset.Attribute("Command"), StringComparison.Ordinal);
            Assert.Contains("menuItemAddNfcType4TasksToolTip", (string?)preset.Attribute("ToolTip") ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal("Separator", children[^2].Name.LocalName);

            // Nothing else of the submenu opens no dialog: the entries above the separator are the ones that do.
            Assert.DoesNotContain(children.Take(children.Count - 2), item => ((string?)item.Attribute("Command") ?? string.Empty).Contains("AddType4TagTasksCommand", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void TheTooltipOfTheType4Entry_ExistsInBothLanguages_AndSaysThatNothingIsSentBeforeTheRun(string language)
        {
            var resources = new ResourceManager("RFiDGear.Resources.Manifest", typeof(MainWindowViewModel).Assembly);

            var text = resources.GetString("menuItemAddNfcType4TasksToolTip", new CultureInfo(language));

            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(resources.GetString("menuItemAddNfcType4TasksToolTip", new CultureInfo(language == "en" ? "de" : "en")), text);
        }

        [Fact]
        public void TheMenuOfExtensionTasks_ListsTheEntriesOfTheViewModel_NotTheKinds()
        {
            var item = MenuItemWithHeader(MainWindowXaml(), "menuItemCreateExtensionTaskHeader");

            Assert.Equal("{Binding ExtensionTaskMenu}", (string?)item.Attribute("ItemsSource"));
            Assert.Equal("{StaticResource ExtensionTaskMenuItemStyle}", (string?)item.Attribute("ItemContainerStyle"));
        }

        // The style of the entries, as the window has it, on a real menu: a group adds nothing (no command), a kind carries its id and the
        // command of the window, and the entries below a group get the same style (the style names itself).
        [Fact]
        public async Task TheStyleOfTheEntries_GivesAGroupNoCommand_AndAKindItsIdAndTheCommandOfTheWindow()
        {
            await StaTestRunner.RunOnStaThreadAsync(async () =>
            {
                var style = LoadStyle();
                var command = new RelayCommand<string>(_ => { });
                var window = new Window
                {
                    DataContext = new CommandHolder(command),
                    Width = 400,
                    Height = 300,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0,
                };
                window.Resources.Add("ExtensionTaskMenuItemStyle", style);

                var root = new MenuItem
                {
                    Header = "Extension tasks",
                    ItemContainerStyle = style,
                    ItemsSource = ExtensionTaskMenuBuilder.Build(NfcKinds.Concat(new[] { Kind("solo.run", "Solo") })),
                };
                window.Content = new Menu { Items = { root } };

                try
                {
                    window.Show();
                    await Flush();
                    root.IsSubmenuOpen = true;
                    await Flush();

                    var nfc = Assert.IsType<MenuItem>(root.ItemContainerGenerator.ContainerFromIndex(0));
                    var solo = Assert.IsType<MenuItem>(root.ItemContainerGenerator.ContainerFromIndex(1));

                    Assert.Equal("NFC", nfc.Header);
                    Assert.True(nfc.HasItems);
                    Assert.Null(nfc.Command);

                    Assert.Equal("Solo", solo.Header);
                    Assert.False(solo.HasItems);
                    Assert.Same(command, solo.Command);
                    Assert.Equal("solo.run", solo.CommandParameter);

                    nfc.IsSubmenuOpen = true;
                    await Flush();

                    var read = Assert.IsType<MenuItem>(nfc.ItemContainerGenerator.ContainerFromIndex(1));
                    Assert.Equal("Read NDEF message", read.Header);
                    Assert.Same(command, read.Command);
                    Assert.Equal("nfc.read", read.CommandParameter);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        // The style as written in MainWindow.xaml, made on its own.
        private static Style LoadStyle()
        {
            var element = MainWindowXaml().Descendants(Presentation + "Style").Single(style => (string?)style.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == "ExtensionTaskMenuItemStyle");
            element.SetAttributeValue(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"), null);

            var text = "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
                + element.ToString(SaveOptions.DisableFormatting).Replace(" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"", string.Empty, StringComparison.Ordinal)
                    .Replace(" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", string.Empty, StringComparison.Ordinal)
                    .Replace("<Style ", "<Style x:Key=\"ExtensionTaskMenuItemStyle\" ", StringComparison.Ordinal)
                + "</ResourceDictionary>";

            var dictionary = (ResourceDictionary)XamlReader.Parse(text);

            return (Style)dictionary["ExtensionTaskMenuItemStyle"];
        }

        private static async Task Flush()
        {
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        }

        /// <summary>The data context of the window: it has the command that the entries run.</summary>
        private sealed class CommandHolder
        {
            public CommandHolder(ICommand command) => CreateExtensionTaskCommand = command;

            public ICommand CreateExtensionTaskCommand { get; }
        }
    }
}
