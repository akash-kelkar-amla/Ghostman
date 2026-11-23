using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class MainWindowSpikeTests
{
    [AvaloniaFact]
    public void MainWindow_initializes_with_editors_and_bound_models()
    {
        var window = new MainWindow();

        Assert.NotNull(window.Editor);
        Assert.NotNull(window.Variables);

        var urlBox = window.FindControl<VariableTextBox>("UrlBox");
        Assert.NotNull(urlBox);
        Assert.Equal(window.Editor.Url, urlBox.Text);

        var authBox = window.FindControl<VariableTextBox>("AuthTokenBox");
        Assert.NotNull(authBox);
        Assert.Equal(window.Editor.Auth.Token, authBox.Text);

        var bodyEditor = window.FindControl<CodeEditor>("RawBodyBox");
        Assert.NotNull(bodyEditor);
        Assert.True(bodyEditor.EnableVariableCompletion);

        var preScriptEditor = window.FindControl<CodeEditor>("PreRequestScriptBox");
        Assert.NotNull(preScriptEditor);
        Assert.True(preScriptEditor.EnableVariableCompletion);

        var postScriptEditor = window.FindControl<CodeEditor>("PostResponseScriptBox");
        Assert.NotNull(postScriptEditor);
        Assert.True(postScriptEditor.EnableVariableCompletion);
    }

    [AvaloniaFact]
    public void MainWindow_theme_toggle_switches_theme_variant()
    {
        var window = new MainWindow();

        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        window.OnThemeToggleClicked(null, new Avalonia.Interactivity.RoutedEventArgs());

        Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);

        window.OnThemeToggleClicked(null, new Avalonia.Interactivity.RoutedEventArgs());
        Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
    }
}
