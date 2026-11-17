using System.Windows.Controls;
using System.Windows.Media;
using Ghostman.Core.Models;
using Ghostman.Views;

namespace Ghostman.Tests;

public class BodyEditableTests
{
    static Color Of(object? brush) => ((SolidColorBrush)brush!).Color;

    [Theory]
    [InlineData(ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Light)]
    public void An_empty_or_plain_body_box_uses_the_theme_text_and_background_colours(ThemeChoice theme) => UiHarness.InWindow((w, vm) =>
    {
        vm.Theme = theme;
        var box = (CodeEditor)w.FindName("RawBodyBox");
        UiHarness.Pump(w);

        foreach (var (language, body) in new[] { (RawLanguage.Auto, ""), (RawLanguage.Text, "plain") })
        {
            vm.Editor.RawLanguage = language;
            vm.Editor.Body = body;
            UiHarness.Pump(w);

            Assert.Equal(Of(w.FindResource("TextBrush")), Of(box.Foreground));
            Assert.Equal(Of(w.FindResource("InputBackground")), Of(box.Background));
        }
    });

    [Fact]
    public void A_coloured_body_box_uses_span_colorizer_and_returns_to_the_theme_colours_when_the_colours_go() => UiHarness.InWindow((w, vm) =>
    {
        vm.Theme = ThemeChoice.Dark;
        var box = (CodeEditor)w.FindName("RawBodyBox");
        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "{\"a\":1}";
        UiHarness.Pump(w);
        Assert.NotNull(box.ColouredText);
        Assert.NotEmpty(box.ColouredText.Tokens);

        vm.Editor.RawLanguage = RawLanguage.Text;
        UiHarness.Pump(w);

        Assert.Equal(Of(w.FindResource("TextBrush")), Of(box.Foreground));
    });

    [Fact]
    public void Tab_in_the_body_box_types_a_tab_instead_of_moving_focus() => UiHarness.InWindow((w, vm) =>
    {
        var box = (CodeEditor)w.FindName("RawBodyBox");
        vm.Editor.Body = "ab";
        for (System.Windows.DependencyObject d = box; d != null; d = System.Windows.LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
        UiHarness.Pump(w);
        box.Focus();
        box.CaretIndex = 1;

        box.Document.Insert(1, "\t");
        UiHarness.Pump(w);

        Assert.Equal("a\tb", vm.Editor.Body);
        Assert.True(box.IsKeyboardFocusWithin);
    });
}
