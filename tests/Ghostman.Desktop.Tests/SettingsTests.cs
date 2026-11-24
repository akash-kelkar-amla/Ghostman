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
    static (MainWindow Window, MainViewModel Vm, SettingsDialog Dialog) Opened()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var button = window.FindControl<Button>("SettingsButton")!;
        button.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        return (window, vm, window.OwnedWindows.OfType<SettingsDialog>().Single());
    }

    static T Named<T>(Window dialog, string name) where T : Control => dialog.FindControl<T>(name)!;

    [AvaloniaFact]
    public void General_edits_the_live_request_settings_and_Esc_closes()
    {
        var (window, vm, dialog) = Opened();
        Assert.Equal(["General", "Appearance"], Named<TabControl>(dialog, "Categories").Items.Cast<TabItem>().Select(t => (string)t.Header!));

        Named<TextBox>(dialog, "TimeoutBox").Text = "5";
        Named<ToggleSwitch>(dialog, "FollowRedirectsCheck").IsChecked = false;
        Named<ToggleSwitch>(dialog, "VerifyTlsCheck").IsChecked = false;
        Named<ComboBox>(dialog, "BeautifyIndentPicker").SelectedItem = 4;
        Named<TextBox>(dialog, "BrowserHostsBox").Text = "https://a.example/x\nb.example\nb.example";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(5, vm.Settings.TimeoutSeconds);
        Assert.False(vm.Settings.FollowRedirects);
        Assert.False(vm.Settings.VerifyTls);
        Assert.Equal(4, vm.IndentSize);
        Assert.Equal(["a.example", "b.example"], vm.Settings.BrowserHosts);

        Named<ToggleSwitch>(dialog, "BrowserFallbackCheck").IsChecked = false;
        Assert.False(vm.Settings.BrowserFallback);
        Assert.False(Named<TextBox>(dialog, "BrowserHostsBox").IsEnabled);

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void Theme_in_settings_and_the_shell_picker_stay_in_step()
    {
        var (window, vm, dialog) = Opened();
        var inSettings = Named<ComboBox>(dialog, "SettingsThemePicker");
        var inShell = window.FindControl<ComboBox>("ThemePicker")!;

        inSettings.SelectedItem = ThemeChoice.Mocha;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeChoice.Mocha, vm.Theme);
        Assert.Equal(ThemeChoice.Mocha, inShell.SelectedItem);

        inShell.SelectedItem = ThemeChoice.Paper;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeChoice.Paper, inSettings.SelectedItem);
        dialog.Close();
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
            dialog.Close();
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
        dialog.Close();
        window.Close();
    }
}
