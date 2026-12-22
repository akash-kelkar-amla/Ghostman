using System.Collections;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>Every menu item, at every submenu level, has an icon before its text. Call <see cref="AllHaveIcons"/> on each new menu.</summary>
public class MenuIconTests
{
    internal static void AllHaveIcons(IEnumerable items)
    {
        var menuItems = items.OfType<MenuItem>().ToList();
        Assert.NotEmpty(menuItems);
        foreach (var item in menuItems)
        {
            Assert.True(item.Icon is Icon { Data: not null }, $"The menu item \"{item.Header}\" has no icon.");
            if (item.Items.Count > 0) AllHaveIcons(item.Items);
        }
    }

    [AvaloniaFact]
    public void New_menu_and_tree_menus_have_icons_in_submenus_too()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Shop" };
        var folder = col.AddFolder("Cart");
        var request = new RequestDef { Name = "List" };
        col.Requests.Add(request);
        vm.Collections.Items.Add(col);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var newButton = window.Sidebar.FindControl<Button>("SidebarNewButton")!;
        newButton.Flyout!.ShowAt(newButton);
        Dispatcher.UIThread.RunJobs();
        AllHaveIcons(((MenuFlyout)newButton.Flyout).Items);
        foreach (var node in new object[] { col, folder, request, new SavedResponse { Name = "OK" } })
            AllHaveIcons(window.Sidebar.NodeContextMenu(node).Items);
        window.Close();
    }

    [AvaloniaFact]
    public void Open_tabs_list_has_an_icon_for_each_kind_of_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        vm.Tabs.NewGrpcCommand.Execute(null);
        vm.Tabs.NewGraphQLCommand.Execute(null);
        vm.Tabs.OpenEnvironments();
        vm.Tabs.OpenSettings();
        vm.Tabs.OpenTeams();
        Dispatcher.UIThread.RunJobs();

        var items = window.TabList();
        Assert.Equal(6, items.Length);
        AllHaveIcons(items);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_box_menu_has_icons_and_still_acts_on_its_own_box()
    {
        var first = new TextBox { Text = "one" };
        var second = new TextBox { Text = "two" };
        var readOnlyText = new SelectableTextBlock { Text = "three" };
        var window = new Window { Content = new StackPanel { Children = { first, second, readOnlyText } } };
        window.Show();

        var menu = Assert.IsType<MenuFlyout>(second.ContextFlyout);
        second.SelectAll();
        menu.ShowAt(second);
        Dispatcher.UIThread.RunJobs();
        AllHaveIcons(menu.Items);
        var cut = menu.Items.OfType<MenuItem>().First();
        Assert.Equal("Cut", cut.Header);
        Assert.True(cut.IsEffectivelyEnabled);
        cut.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("one", ""), (first.Text, second.Text ?? ""));
        menu.Hide();

        var readOnlyMenu = Assert.IsType<MenuFlyout>(readOnlyText.ContextFlyout);
        readOnlyMenu.ShowAt(readOnlyText);   // its resources resolve when it opens
        Dispatcher.UIThread.RunJobs();
        AllHaveIcons(readOnlyMenu.Items);
        readOnlyMenu.Hide();
        window.Close();
    }
}
