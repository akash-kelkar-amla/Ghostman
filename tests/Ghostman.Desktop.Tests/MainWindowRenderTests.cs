using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// The window shown for real (headless): the custom controls must get their templates and paint their text,
/// and must repaint when the theme changes. Constructing controls without showing them hides both failures.
/// </summary>
public class MainWindowRenderTests
{
    static Color ColourOf(string key, ThemeVariant theme) =>
        Application.Current!.TryFindResource(key, theme, out var r) && r is ISolidColorBrush b ? b.Color : default;

    static Color? FirstVariableRunColour(VariableTextBox box) =>
        (box.Overlay?.Inlines?.OfType<Run>().First(r => r.Text!.StartsWith("{{")).Foreground as ISolidColorBrush)?.Color;

    [AvaloniaFact]
    public void Shown_window_templates_the_url_box_and_paints_its_variables()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        var window = TestShell.NewWindow(out var vm);
        window.Show();

        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        Assert.NotNull(url.Overlay);
        Assert.Equal(vm.Editor.Url, string.Concat(url.Overlay!.Inlines!.OfType<Run>().Select(r => r.Text)));
        Assert.Equal(ColourOf("VariableBrush", ThemeVariant.Light), FirstVariableRunColour(url));
        Assert.True(url.Bounds.Height > 0);
        window.Close();
    }

    [AvaloniaFact]
    public void Shown_window_templates_the_body_editor_and_shows_its_text()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 3;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var body = window.FindControl<CodeEditor>("RawBodyBox")!;
        Assert.Equal(vm.Editor.Body, body.Text);
        Assert.Contains(body.TextArea, body.GetVisualDescendants());
        Assert.True(body.TextArea.TextView.Bounds.Height > 0);
        window.Close();
    }

    [AvaloniaFact]
    public void Theme_switch_repaints_variables_and_editor_background()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 3;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        var body = window.FindControl<CodeEditor>("RawBodyBox")!;

        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;

        Assert.Equal(ColourOf("VariableBrush", ThemeVariant.Dark), FirstVariableRunColour(url));
        Assert.Equal(ColourOf("InputBackground", ThemeVariant.Dark), (body.Background as ISolidColorBrush)?.Color);
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        window.Close();
    }
}

public class VariableSuggestionPopupTests
{
    [AvaloniaFact]
    public void Typing_double_brace_in_shown_url_box_opens_a_styled_list_of_names()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();

        url.Text = "{{ho";
        url.CaretIndex = url.Text.Length;
        url.Suggest();

        Assert.True(url.SuggestionsOpen);
        Assert.Same(url, url.Suggestions.FindLogicalAncestorOfType<VariableTextBox>());
        Assert.Contains("host", url.Suggestions.Items.Cast<string>());
        Assert.NotEmpty(url.Suggestions.GetVisualDescendants().OfType<ListBoxItem>());
        // Below the box, from its left edge, moved right to the caret (not centred on the box's corner).
        var popup = url.Suggestions.FindLogicalAncestorOfType<Avalonia.Controls.Primitives.Popup>()!;
        Assert.Equal(Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft, popup.Placement);
        Assert.Equal(url.GetRectFromCharacterIndex(url.CaretIndex).X, popup.HorizontalOffset);
        Assert.True(popup.HorizontalOffset > 0);
        window.Close();
    }
}

public class VariableSuggestionCommitTests
{
    [AvaloniaFact]
    public void Committing_a_name_inserts_it_and_closes_the_list()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();
        url.Text = "http://x/?q={{us";
        url.CaretIndex = url.Text.Length;
        url.Suggest();
        Assert.True(url.SuggestionsOpen);

        url.Commit("userId");

        Assert.Equal("http://x/?q={{userId}}", url.Text);
        Assert.False(url.SuggestionsOpen);
        window.Close();
    }
}

public class VariableTextBoxSelectionTests
{
    [AvaloniaFact]
    public void Selected_text_is_drawn_in_a_visible_brush_although_the_box_text_is_transparent()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        var presenter = url.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();

        Assert.Equal(Colors.Transparent, (presenter.Foreground as ISolidColorBrush)?.Color);
        var selected = presenter.SelectionForegroundBrush as ISolidColorBrush;
        Assert.NotNull(selected);
        Assert.NotEqual(0, selected!.Color.A);
        window.Close();
    }
}
