using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>Settings grouped by category (ADR 0026); the theme lives there, cookies in the response's tab.</summary>
public class SettingsDialogTests
{
    static void InDialog(Action<SettingsDialog, Ghostman.ViewModels.MainViewModel> test) => UiHarness.InWindow((w, vm) =>
    {
        var dialog = new SettingsDialog(vm) { Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try { UiHarness.Pump(dialog); test(dialog, vm); }
        finally { dialog.Close(); }
    });

    [Fact]
    public void Categories_are_General_then_Appearance() => InDialog((d, _) =>
    {
        var categories = (TabControl)d.FindName("Categories");
        Assert.Equal(["General", "Appearance"], categories.Items.Cast<TabItem>().Select(t => (string)t.Header));
        Assert.Equal(0, categories.SelectedIndex);
    });

    [Fact]
    public void Switches_and_timeout_edit_the_live_request_settings() => InDialog((d, vm) =>
    {
        ((CheckBox)d.FindName("VerifyTlsCheck")).IsChecked = false;
        ((CheckBox)d.FindName("FollowRedirectsCheck")).IsChecked = false;
        ((TextBox)d.FindName("TimeoutBox")).Text = "5";

        Assert.False(vm.Settings.VerifyTls);
        Assert.False(vm.Settings.FollowRedirects);
        Assert.Equal(5, vm.Settings.TimeoutSeconds);
        Assert.Equal(d.FindResource("Switch"), ((CheckBox)d.FindName("VerifyTlsCheck")).Style);
    });

    [Fact]
    public void Bot_check_switch_and_host_list_edit_the_live_settings() => InDialog((d, vm) =>   // ADR 0043
    {
        var hosts = (TextBox)d.FindName("BrowserHostsBox");
        hosts.Text = "api.one.test\nhttps://api.two.test/token";
        hosts.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();   // what leaving the box does

        Assert.Equal(["api.one.test", "api.two.test"], vm.Settings.BrowserHosts);
        Assert.True(hosts.IsEnabled);

        ((CheckBox)d.FindName("BrowserFallbackCheck")).IsChecked = false;
        UiHarness.Pump(d);

        Assert.False(vm.Settings.BrowserFallback);
        Assert.False(hosts.IsEnabled);
    });

    [Fact]
    public void Beautify_indent_size_offers_2_to_10_and_edits_the_live_settings() => InDialog((d, vm) =>
    {
        var picker = (ComboBox)d.FindName("BeautifyIndentPicker");
        Assert.Equal([2, 4, 6, 8, 10], picker.Items.Cast<int>());
        Assert.Equal(2, picker.SelectedItem);

        picker.SelectedItem = 8;

        Assert.Equal(8, vm.Settings.BeautifyIndent);
    });

    // View-model side: ResponseViewerTests and RequestSettingsTests.
    [Fact]
    public void Picking_an_indent_size_reindents_the_response_shown_in_the_window() => UiHarness.InWindow((w, vm) =>
    {
        var dialog = new SettingsDialog(vm) { Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            ((ComboBox)dialog.FindName("BeautifyIndentPicker")).SelectedItem = 4;
            UiHarness.Pump(w);

            var shown = ((CodeEditor)w.FindName("ResponseBody")).Text.Replace("\r\n", "\n").TrimEnd('\n');
            Assert.Equal("{\n    \"a\": {\n        \"b\": 1\n    }\n}", shown);
        }
        finally { dialog.Close(); }
    }, body: "{\"a\":{\"b\":1}}");

    [Fact]
    public void Theme_is_picked_under_Appearance() => InDialog((d, vm) =>
    {
        ((TabControl)d.FindName("Categories")).SelectedItem = d.FindName("AppearanceCategory");
        UiHarness.Pump(d);

        ((ComboBox)d.FindName("ThemePicker")).SelectedItem = ThemeChoice.Dark;

        Assert.Equal(ThemeChoice.Dark, vm.Theme);
    });

    [Fact]
    public void Pane_layout_is_picked_under_Appearance() => InDialog((d, vm) =>
    {
        ((TabControl)d.FindName("Categories")).SelectedItem = d.FindName("AppearanceCategory");
        UiHarness.Pump(d);

        var picker = (ComboBox)d.FindName("PaneLayoutPicker");
        Assert.NotNull(picker);
        Assert.Equal(["Stacked", "Side-by-side"], picker.ItemsSource.Cast<string>());
        Assert.Equal("Stacked", picker.SelectedItem);

        picker.SelectedItem = "Side-by-side";
        Assert.Equal(PaneLayout.SideBySide, vm.PaneLayout);
        Assert.True(vm.IsSideBySide);

        picker.SelectedItem = "Stacked";
        Assert.Equal(PaneLayout.Stacked, vm.PaneLayout);
        Assert.False(vm.IsSideBySide);
    });

    [Fact]
    public void Cookies_are_a_response_tab_beside_body_and_headers() => UiHarness.InWindow((w, _) =>
    {
        var tab = (TabItem)w.FindName("ResponseCookiesTab");
        var siblings = ((TabControl)tab.Parent).Items.Cast<TabItem>().Select(t => t.Header?.ToString()).ToArray();

        Assert.Equal(["Body", "Headers", "Cookies", "Test Results", "Console"], siblings);   // script results after (ADR 0035)
        Assert.Null(w.FindName("CookiesButton"));
        Assert.Null(w.FindName("ThemePicker"));
    });
}
