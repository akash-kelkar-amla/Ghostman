using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>Settings in the shown window (step 5.3, RQ-5.3.5.1-2): the dialog, live values, editor font, theme sync.</summary>
public class SettingsTests
{
    static (MainWindow Window, MainViewModel Vm, SettingsView View) Opened()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var button = window.FindControl<Button>("SettingsButton")!;
        button.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        return (window, vm, window.FindControl<SettingsView>("SettingsTabView")!);
    }

    static T Named<T>(Control view, string name) where T : Control => view.FindControl<T>(name)!;

    [AvaloniaFact]
    public void Close_button_closes_the_settings_tab()
    {
        var (window, vm, view) = Opened();
        var close = Named<Button>(view, "SettingsCloseButton");
        Assert.True(close.IsEffectivelyVisible);

        close.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(vm.Tabs.Items, t => t.IsSettings);
        Assert.False(view.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void General_edits_the_live_request_settings_and_reclicking_focuses_single_tab()
    {
        var (window, vm, view) = Opened();
        Assert.True(view.IsVisible);
        Assert.True(vm.Tabs.Selected.IsSettings);
        Assert.Equal(["General", "Appearance", "GeminiCategory"], Named<TabControl>(view, "Categories").Items.Cast<TabItem>().Select(t => t.Header as string ?? t.Name));   // Gemini has an icon header (ADR 0069)

        Named<TextBox>(view, "TimeoutBox").Text = "5";
        Named<ToggleSwitch>(view, "FollowRedirectsCheck").IsChecked = false;
        Named<ToggleSwitch>(view, "VerifyTlsCheck").IsChecked = false;
        Named<ComboBox>(view, "BeautifyIndentPicker").SelectedItem = 4;
        Named<TextBox>(view, "BrowserHostsBox").Text = "https://a.example/x\nb.example\nb.example";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(5, vm.Settings.TimeoutSeconds);
        Assert.False(vm.Settings.FollowRedirects);
        Assert.False(vm.Settings.VerifyTls);
        Assert.Equal(4, vm.IndentSize);
        Assert.Equal(["a.example", "b.example"], vm.Settings.BrowserHosts);

        Named<ToggleSwitch>(view, "BrowserFallbackCheck").IsChecked = false;
        Assert.False(vm.Settings.BrowserFallback);
        Assert.False(Named<TextBox>(view, "BrowserHostsBox").IsEnabled);

        var count = vm.Tabs.Items.Count;
        vm.Tabs.Selected = vm.Tabs.Items[0];
        Dispatcher.UIThread.RunJobs();
        window.FindControl<Button>("SettingsButton")!.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Tabs.Selected.IsSettings);
        Assert.Equal(count, vm.Tabs.Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Theme_is_picked_in_settings()
    {
        // The only theme picker, as in WPF: the shell bar has none.
        var (window, vm, dialog) = Opened();
        var inSettings = Named<ComboBox>(dialog, "SettingsThemePicker");
        Assert.Null(window.FindControl<ComboBox>("ThemePicker"));

        inSettings.SelectedItem = ThemeChoice.Mocha;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeChoice.Mocha, vm.Theme);

        vm.Theme = ThemeChoice.Paper;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeChoice.Paper, inSettings.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public void Editor_font_size_and_wrap_reach_the_code_editors()
    {
        var (window, vm, dialog) = Opened();
        var body = window.FindControl<CodeEditor>("RawBodyBox")!;
        try
        {
            Named<AutoCompleteBox>(dialog, "EditorFontPicker").Text = "Courier New";
            Named<ComboBox>(dialog, "EditorFontSizePicker").SelectedItem = 18;
            Named<ToggleSwitch>(dialog, "WordWrapCheck").IsChecked = true;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Courier New", vm.EditorFont);
            Assert.Equal("Courier New", body.FontFamily.Name); // the first of the list; monospace fallbacks follow it
            Assert.Equal(18, body.FontSize);
            Assert.True(body.WordWrap);
        }
        finally
        {
            var defaults = new RequestSettings(); // the editor resources are app-wide: leave them as other tests expect
            vm.EditorFont = defaults.EditorFont;
            vm.EditorFontSize = defaults.EditorFontSize;
            vm.WordWrap = defaults.WordWrap;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Pane_layout_picker_switches_the_layout()
    {
        var (window, vm, dialog) = Opened();
        var picker = Named<ComboBox>(dialog, "PaneLayoutPicker");
        Assert.Equal("Stacked", picker.SelectedItem);

        picker.SelectedItem = "Side-by-side";
        Assert.True(vm.IsSideBySide);
        window.Close();
    }

    [AvaloniaFact]
    public void Settings_controls_fit_at_minimum_window_size_in_side_by_side_layout()
    {
        var (window, vm, view) = Opened();
        try
        {
            Named<TabControl>(view, "Categories").SelectedItem = Named<TabItem>(view, "AppearanceCategory");
            Dispatcher.UIThread.RunJobs();
            Named<ComboBox>(view, "PaneLayoutPicker").SelectedItem = "Side-by-side";
            window.Width = 820;
            window.Height = 520;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var fontPicker = Named<AutoCompleteBox>(view, "EditorFontPicker");
            var themePicker = Named<ComboBox>(view, "SettingsThemePicker");
            var fontRight = fontPicker.TranslatePoint(new Point(fontPicker.Bounds.Width, 0), window);
            var themeRight = themePicker.TranslatePoint(new Point(themePicker.Bounds.Width, 0), window);

            Assert.NotNull(fontRight);
            Assert.NotNull(themeRight);
            Assert.True(fontRight.Value.X <= window.ClientSize.Width, $"EditorFontPicker right edge {fontRight.Value.X} exceeds window width {window.ClientSize.Width}");
            Assert.True(themeRight.Value.X <= window.ClientSize.Width, $"SettingsThemePicker right edge {themeRight.Value.X} exceeds window width {window.ClientSize.Width}");
        }
        finally
        {
            window.Close();
        }
    }
}
