using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>New request: a + right after the last request tab, and a New button on the Collections / History row.</summary>
public class NewRequestButtonsTests
{
    static double RightOfLastTab(Window w)
    {
        var strip = (TabControl)w.FindName("TabStrip");
        var last = (TabItem)strip.ItemContainerGenerator.ContainerFromIndex(strip.Items.Count - 1);
        return last.TranslatePoint(new Point(last.ActualWidth, 0), w).X;
    }

    [Fact]
    public void Plus_sits_right_after_the_last_tab_and_follows_new_tabs() => UiHarness.InWindow((w, vm) =>
    {
        var plus = (Button)w.FindName("NewTabButton");
        double Gap() => plus.TranslatePoint(new Point(0, 0), w).X - RightOfLastTab(w);
        Assert.InRange(Gap(), 0, 12);

        plus.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.Equal(2, vm.Tabs.Items.Count);
        Assert.InRange(Gap(), 0, 12);   // moved along with the new tab
    });

    static (Button Button, ContextMenu Menu) OpenNewMenu(Window w)
    {
        var button = (Button)w.FindName("SidebarNewButton");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        UiHarness.Pump(w);
        return (button, button.ContextMenu);
    }

    static MenuItem Item(ContextMenu menu, string header) => menu.Items.OfType<MenuItem>().Single(m => (string)m.Header == header);

    [Fact]
    public void Sidebar_New_is_a_drop_down_of_request_folder_and_collection() => UiHarness.InWindow((w, vm) =>
    {
        var (button, menu) = OpenNewMenu(w);
        try
        {
            var row = ((TabControl)((Grid)button.Parent).Children[0]).Items.Cast<TabItem>().Select(t => (string)t.Header);
            Assert.Equal(["Collections", "History"], row);   // it sits on that tab row
            Assert.True(menu.IsOpen);
            Assert.Equal(["Request", "Folder in", "Collection", "Environment", "Import..."], menu.Items.OfType<MenuItem>().Select(m => (string)m.Header));
            Assert.IsType<Separator>(menu.Items[^2]);
            Assert.False(Item(menu, "Folder in").IsEnabled);   // no collection yet: nothing to add a folder to

            Item(menu, "Request").Command.Execute(null);
            Assert.Equal(2, vm.Tabs.Items.Count);
        }
        finally { menu.IsOpen = false; }
    });

    [Fact]
    public void New_environment_asks_for_a_name_and_adds_the_environment() => UiHarness.InWindow((w, vm) =>
    {
        var editOpened = false;
        vm.Environments.EditRequested = () => editOpened = true;
        vm.Environments.AskEnvironmentName = () => "Production";
        var (_, menu) = OpenNewMenu(w);
        try
        {
            Item(menu, "Environment").Command.Execute(null);
            Assert.Contains(vm.Environments.Items, e => e.Name == "Production");
            Assert.True(editOpened);
        }
        finally { menu.IsOpen = false; }
    });

    [Fact]
    public void New_collection_asks_for_a_unique_name() => UiHarness.InWindow((w, vm) =>
    {
        vm.Collections.Create("Knox");
        vm.Collections.AskCollectionName = () => "Knox";
        var (_, menu) = OpenNewMenu(w);
        try
        {
            Item(menu, "Collection").Command.Execute(null);
            Assert.Equal(["Knox", "Knox (2)"], vm.Collections.Items.Select(c => c.Name));
        }
        finally { menu.IsOpen = false; }
    });

    [Fact]
    public void New_folder_lists_the_collections_and_adds_the_folder_to_the_picked_one() => UiHarness.InWindow((w, vm) =>
    {
        vm.Collections.Create("Knox");
        var orders = vm.Collections.Create("Orders");
        vm.Collections.AskFolderName = () => "Cart";
        var (_, menu) = OpenNewMenu(w);
        try
        {
            var folderIn = Item(menu, "Folder in");
            Assert.True(folderIn.IsEnabled);
            folderIn.IsSubmenuOpen = true;
            UiHarness.Pump(w);
            var entries = folderIn.Items.Cast<Collection>().Select(c => c.Name);
            Assert.Equal(["Knox", "Orders"], entries);

            var ordersEntry = (MenuItem)folderIn.ItemContainerGenerator.ContainerFromItem(orders);
            ordersEntry.Command.Execute(ordersEntry.CommandParameter);

            Assert.Equal("Cart", Assert.Single(orders.Folders).Name);
            Assert.Null(orders.Folders[0].ParentId);
            Assert.Empty(vm.Collections.Items[0].Folders);
        }
        finally { menu.IsOpen = false; }
    });
}
