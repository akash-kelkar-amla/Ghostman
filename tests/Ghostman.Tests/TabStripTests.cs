using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The request tabs stay on one line however many are open; a drop-down lists them all and switches to the one picked.</summary>
public class TabStripTests
{
    static TabItem Container(TabControl strip, object tab) => (TabItem)strip.ItemContainerGenerator.ContainerFromItem(tab);

    static void OpenMany(Window w, MainViewModel vm)
    {
        for (var i = 0; i < 30; i++) vm.Tabs.Open().Editor.Name = $"Request number {i}";
        UiHarness.Pump(w);
    }

    [Fact]
    public void More_tabs_than_fit_stay_on_one_line_with_the_selected_tab_and_the_plus_in_view() => UiHarness.InWindow((w, vm) =>
    {
        var strip = (TabControl)w.FindName("TabStrip");
        var plus = (Button)w.FindName("NewTabButton");
        var list = (Button)w.FindName("TabListButton");
        var oneLine = strip.ActualHeight;

        OpenMany(w, vm);

        Assert.Equal(oneLine, strip.ActualHeight);
        double Left(FrameworkElement e) => e.TranslatePoint(new Point(0, 0), w).X;
        Assert.True(Left(plus) + plus.ActualWidth <= Left(list), "the + is pushed off the row");
        var selected = Container(strip, vm.Tabs.Selected);   // the last one opened
        Assert.InRange(selected.TranslatePoint(new Point(selected.ActualWidth, 0), strip).X, 0, strip.ActualWidth + 0.5);

        w.Width = 900;   // a narrower window keeps the selected tab in view
        UiHarness.Pump(w);
        Assert.InRange(selected.TranslatePoint(new Point(selected.ActualWidth, 0), strip).X, 0, strip.ActualWidth + 0.5);

        vm.Tabs.Selected = vm.Tabs.Items[0];
        UiHarness.Pump(w);

        Assert.InRange(Container(strip, vm.Tabs.Items[0]).TranslatePoint(new Point(0, 0), strip).X, -0.5, strip.ActualWidth);
    });

    [Fact]
    public void Hovering_a_tab_shows_the_full_name_its_title_cuts_short() => UiHarness.InWindow((w, vm) =>
    {
        var name = "Bulk Update Cart Custom Data by Parent Order Number";
        vm.Tabs.Selected.Editor.Name = name;
        UiHarness.Pump(w);

        var tab = Container((TabControl)w.FindName("TabStrip"), vm.Tabs.Selected);

        Assert.EndsWith("…", vm.Tabs.Selected.Title);
        Assert.Equal("GET " + name, tab.ToolTip);
    });

    [Fact]
    public void Tab_list_shows_every_open_tab_and_picking_one_switches_to_it() => UiHarness.InWindow((w, vm) =>
    {
        OpenMany(w, vm);
        var button = (Button)w.FindName("TabListButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(w);
        var menu = button.ContextMenu;
        try
        {
            Assert.True(menu.IsOpen);
            Assert.Equal(vm.Tabs.Items, menu.Items.Cast<RequestTabViewModel>());
            var entry = (MenuItem)menu.ItemContainerGenerator.ContainerFromItem(vm.Tabs.Items[3]);
            Assert.Equal(vm.Tabs.Items[3].Title, entry.Header);
            Assert.Equal(vm.Tabs.Items[3].FullTitle, entry.ToolTip);
            Assert.NotNull(entry.Template.FindName("Box", entry));   // the themed menu item, not the system one

            entry.Command.Execute(entry.CommandParameter);

            Assert.Same(vm.Tabs.Items[3], vm.Tabs.Selected);
        }
        finally { menu.IsOpen = false; }
    });
}
