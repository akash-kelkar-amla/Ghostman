using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The request tabs stay on one line however many are open; a drop-down lists them all and switches to the one picked.</summary>
public class TabStripTests
{
    static TabItem Container(TabControl strip, object tab) => (TabItem)strip.ItemContainerGenerator.ContainerFromItem(tab);

    static TextBlock? TitleOf(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as TextBlock ?? TitleOf(child)) is { } found) return found;
        }
        return null;
    }

    static Run[] Runs(DependencyObject item) => TitleOf(item)!.Inlines.OfType<Run>().ToArray();
    static string Shown(DependencyObject item) => string.Concat(Runs(item).Select(r => r.Text));
    static Color Colour(Run run) => ((SolidColorBrush)run.Foreground).Color;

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
        Assert.Equal(Visibility.Collapsed, list.Visibility);

        OpenMany(w, vm);

        Assert.Equal(Visibility.Visible, list.Visibility);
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
    public void A_new_tab_whose_title_grows_after_it_is_shown_stays_fully_in_view_left_of_plus() => UiHarness.InWindow((w, vm) => // #184
    {
        var strip = (TabControl)w.FindName("TabStrip");
        var plus = (Button)w.FindName("NewTabButton");
        OpenMany(w, vm);
        vm.Tabs.NewCommand.Execute(null);
        UiHarness.Pump(w);   // shown, and scrolled to, as "New request" ...
        vm.Tabs.Selected.Editor.Url = "https://a-rather-long-host-name.example/with/a/long/path";   // ... then its title grows
        UiHarness.Pump(w);

        var selected = Container(strip, vm.Tabs.Selected);
        var right = selected.TranslatePoint(new Point(selected.ActualWidth, 0), w).X;
        Assert.True(right <= strip.TranslatePoint(new Point(strip.ActualWidth, 0), w).X + 0.5, $"the selected tab ends at {right}, past the strip");
        Assert.True(right <= plus.TranslatePoint(new Point(0, 0), w).X + 0.5, $"the selected tab ends at {right}, under the +");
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
    public void Method_is_in_its_colour_in_the_tab_and_in_the_tab_list_and_the_name_is_not() => UiHarness.InWindow((w, vm) =>
    {
        var post = Color.FromRgb(0xE0, 0x8A, 0x00);   // POST in the method picker
        vm.Tabs.Selected.Editor.Method = "POST";
        vm.Tabs.Selected.Editor.Name = "Customer Create";
        var button = (Button)w.FindName("TabListButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(w);
        try
        {
            var tab = Runs(Container((TabControl)w.FindName("TabStrip"), vm.Tabs.Selected));
            var entry = Runs(button.ContextMenu.ItemContainerGenerator.ContainerFromItem(vm.Tabs.Selected));

            foreach (var runs in new[] { tab, entry })
            {
                Assert.Equal("POST", runs[0].Text);
                Assert.Equal(post, Colour(runs[0]));
                Assert.Equal("Customer Create", runs[^1].Text);
                Assert.NotEqual(post, Colour(runs[^1]));
            }
        }
        finally { button.ContextMenu.IsOpen = false; }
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
            Assert.Equal(vm.Tabs.Items[3].Title, Shown(entry));
            Assert.Equal(vm.Tabs.Items[3].FullTitle, entry.ToolTip);
            Assert.NotNull(entry.Template.FindName("Box", entry));   // the themed menu item, not the system one

            entry.Command.Execute(entry.CommandParameter);

            Assert.Same(vm.Tabs.Items[3], vm.Tabs.Selected);
        }
        finally { menu.IsOpen = false; }
    });

    [Fact]
    public void Right_clicking_a_tab_offers_new_duplicate_and_close_commands_for_that_tab() => UiHarness.InWindow((w, vm) =>
    {
        var first = vm.Tabs.Selected;
        vm.Tabs.Open();
        UiHarness.Pump(w);
        var menu = Container((TabControl)w.FindName("TabStrip"), first).ContextMenu;
        menu.PlacementTarget = Container((TabControl)w.FindName("TabStrip"), first);
        menu.IsOpen = true;
        UiHarness.Pump(w);
        var items = menu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);

        Assert.Equal(new[] { "New Request", "Duplicate Tab", "Close Tab", "Force Close Tab", "Close Other Tabs", "Close All Tabs", "Force Close All Tabs" }, items.Keys);
        Assert.All(items.Values, i => Assert.True(i.Command?.CanExecute(i.CommandParameter), $"{i.Header} is not wired"));

        items["Close Other Tabs"].Command.Execute(items["Close Other Tabs"].CommandParameter);   // acts on the tab right-clicked, not the selected one
        menu.IsOpen = false;

        Assert.Equal(new[] { first }, vm.Tabs.Items);
    });
}
