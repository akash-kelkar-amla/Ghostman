using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>Request tabs in the shown window (step 5.3, tabs): strip, +, x, unsaved dot, close question, menus, keys.</summary>
public class TabStripTests
{
    static (MainWindow Window, MainViewModel Vm, ListBox Strip) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm, window.FindControl<ListBox>("TabStrip")!);
    }

    static ListBoxItem[] Items(ListBox strip)
    {
        strip.UpdateLayout();
        return strip.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
    }

    static T In<T>(Control item, string? name = null) where T : Control =>
        item.GetVisualDescendants().OfType<T>().First(c => name == null || c.Name == name);

    /// <summary>What a click does: the bound command, or the Click handlers (the message dialog's buttons).</summary>
    static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    static Button Named(Control root, string name) => root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    [AvaloniaFact]
    public void Strip_shows_each_tab_with_its_method_in_colour_and_plus_opens_a_selected_tab()
    {
        var (window, vm, strip) = Shown();
        vm.Editor.Method = "POST";
        var item = Items(strip).Single();
        var badge = In<TextBlock>(item).Inlines!.OfType<Run>().First();
        Assert.Equal("POST", badge.Text);
        Assert.Equal(Color.FromRgb(0xE0, 0x8A, 0x00), (badge.Foreground as ISolidColorBrush)?.Color);
        Assert.Equal(vm.Tabs.Selected.FullTitle, ToolTip.GetTip(item));

        Click(window.FindControl<Button>("NewTabButton")!);

        Assert.Equal(2, vm.Tabs.Items.Count);
        Assert.Equal(2, Items(strip).Length);
        Assert.Same(vm.Tabs.Items[1], vm.Tabs.Selected);
        Assert.Same(vm.Tabs.Selected, strip.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public void Selecting_a_tab_in_the_strip_switches_the_request_shown()
    {
        var (window, vm, strip) = Shown();
        var first = vm.Tabs.Selected;
        vm.Tabs.NewCommand.Execute(null);
        vm.Editor.Url = "https://second.example";

        strip.SelectedItem = first;

        Assert.Same(first, vm.Tabs.Selected);
        Assert.Equal(first.Editor.Url, window.FindControl<VariableTextBox>("UrlBox")!.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Unsaved_dot_shows_only_while_the_tab_has_unsaved_edits()
    {
        var (window, vm, strip) = Shown();
        vm.Tabs.NewCommand.Execute(null); // a fresh tab is clean (the test shell edited the first one)
        var dot = In<Ellipse>(Items(strip)[1], "UnsavedDot");
        Assert.False(dot.IsVisible);

        vm.Editor.Url = "https://changed.example";
        Assert.True(dot.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_a_tab_with_unsaved_edits_asks_and_No_keeps_it_Yes_closes_it()
    {
        var (window, vm, strip) = Shown();
        vm.Tabs.NewCommand.Execute(null);
        var dirty = vm.Tabs.Items[0];
        Assert.True(dirty.IsDirty);

        foreach (var (answer, stays) in new[] { ("NoButton", true), ("YesButton", false) })
        {
            Click(In<Button>(Items(strip)[0], "CloseTabButton"));
            Dispatcher.UIThread.RunJobs();
            var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Contains("unsaved changes", dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            Click(Named(dialog, answer));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(stays, vm.Tabs.Items.Contains(dirty));
        }
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_a_clean_tab_asks_nothing_and_the_last_tab_is_replaced_by_a_fresh_one()
    {
        var (window, vm, strip) = Shown();
        vm.Tabs.ForceCloseCommand.Execute(vm.Tabs.Selected); // drop the edited tab: one fresh tab remains
        var fresh = vm.Tabs.Selected;

        Click(In<Button>(Items(strip).Single(), "CloseTabButton"));

        Assert.Empty(window.OwnedWindows);
        Assert.Single(vm.Tabs.Items);
        Assert.NotSame(fresh, vm.Tabs.Selected);
        window.Close();
    }

    [AvaloniaFact]
    public void Tab_menu_acts_on_the_tab_that_was_right_clicked()
    {
        var (window, vm, strip) = Shown();
        vm.Tabs.NewCommand.Execute(null);
        vm.Tabs.NewCommand.Execute(null);
        var keep = vm.Tabs.Items[1];
        var menu = Items(strip)[1].ContextMenu!;
        Assert.Equal(["New Request", "Duplicate Tab", "Close Tab", "Force Close Tab", "Close Other Tabs", "Close All Tabs", "Force Close All Tabs"],
                     menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!));

        MenuIconTests.AllHaveIcons(menu.Items);
        var closeOthers = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Close Other Tabs");
        Assert.Same(keep, closeOthers.CommandParameter);
        closeOthers.Command!.Execute(closeOthers.CommandParameter);
        Dispatcher.UIThread.RunJobs();

        // The first tab has unsaved edits, so it waits on a question; the clean third one is gone.
        Assert.DoesNotContain(vm.Tabs.Items, t => t != keep && !t.IsDirty);
        Assert.Contains(keep, vm.Tabs.Items);
        window.OwnedWindows.OfType<MessageDialog>().Single().Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Open_tabs_drop_down_is_hidden_when_tabs_fit_and_lists_every_tab_when_overflowing()
    {
        var (window, vm, _) = Shown();
        var button = window.FindControl<Button>("TabListButton")!;
        Assert.False(button.IsVisible);

        for (var i = 0; i < 20; i++) vm.Tabs.NewCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.IsVisible);

        var first = vm.Tabs.Items[0];
        first.Editor.Method = "POST";
        first.Editor.Name = "Customer Create";
        var flyout = (MenuFlyout)button.Flyout!;
        flyout.ShowAt(button);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // What the popup shows, not just the flyout's list: filled only on opening, the first show stayed blank.
        var entries = window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().Single()
            .GetVisualDescendants().OfType<MenuItem>().ToArray();
        Assert.Equal(vm.Tabs.Items.Select(t => t.Title), entries.Select(e => string.Concat(((TextBlock)e.Header!).Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text))));
        var postRun = ((TextBlock)entries[0].Header!).Inlines!.OfType<Avalonia.Controls.Documents.Run>().First();
        Assert.Equal("POST", postRun.Text);
        Assert.Equal(MethodBrush.Instance.Convert("POST", typeof(Avalonia.Media.IBrush), null, System.Globalization.CultureInfo.InvariantCulture), postRun.Foreground);
        entries[0].Command!.Execute(entries[0].CommandParameter);
        Assert.Same(first, vm.Tabs.Selected);
        flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public void With_more_tabs_than_fit_the_selected_tab_and_its_x_are_fully_visible_left_of_plus() // #184
    {
        var (window, vm, strip) = Shown();
        for (var i = 0; i < 12; i++)
        {
            vm.Tabs.NewCommand.Execute(null);
            window.UpdateLayout(); // the new tab is laid out (and scrolled to) as "New request", as in the app ...
            Dispatcher.UIThread.RunJobs();
            vm.Editor.Url = $"https://a-rather-long-host-name-{i}.example/with/a/long/path"; // ... then its title grows
        }
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var plus = window.FindControl<Button>("NewTabButton")!;
        var selected = Items(strip).Single(i => i.IsSelected);
        var close = In<Button>(selected, "CloseTabButton");
        var closeRight = close.TranslatePoint(new Avalonia.Point(close.Bounds.Width, 0), window)!.Value.X;
        var plusLeft = plus.TranslatePoint(new Avalonia.Point(0, 0), window)!.Value.X;
        var stripRight = strip.TranslatePoint(new Avalonia.Point(strip.Bounds.Width, 0), window)!.Value.X;

        var items = Items(strip);
        Assert.True(items.Sum(i => i.Bounds.Width) > strip.Bounds.Width, $"the tabs ({items.Sum(i => i.Bounds.Width)}) must overflow the strip ({strip.Bounds.Width}) for this test to mean anything");
        Assert.True(closeRight <= plusLeft + 0.5, $"selected tab's x ends at {closeRight}, under + which starts at {plusLeft}");
        Assert.True(closeRight <= stripRight + 0.5, $"selected tab's x ends at {closeRight}, past the strip's visible edge {stripRight}");
        Assert.True(plusLeft < window.FindControl<Button>("ToggleLayoutButton")!.TranslatePoint(new Avalonia.Point(0, 0), window)!.Value.X,
            "+ is pushed under the layout toggle");
        window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_T_opens_a_tab_and_Ctrl_W_closes_the_selected_one()
    {
        var (window, vm, _) = Shown();
        vm.Tabs.ForceCloseCommand.Execute(vm.Tabs.Selected); // start from one clean tab

        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
        Assert.Equal(2, vm.Tabs.Items.Count);

        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        Assert.Single(vm.Tabs.Items);
        window.Close();
    }
}
