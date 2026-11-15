using System.Windows;
using System.Windows.Controls;
using Ghostman.Mvvm;
using Ghostman.ViewModels;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

public class TextBoxHighlightTests
{
    [Fact]
    public void Applying_span_when_textbox_is_collapsed_does_not_throw_and_sets_selection() => OnSta(() =>
    {
        var box = new TextBox { Text = "First line\r\nSecond line\r\nThird line\r\nFourth line", Visibility = Visibility.Visible };
        var window = new Window { Content = box, Width = 300, Height = 200, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
        window.Show();
        try
        {
            Pump(window);
            Assert.True(box.LineCount > 1);

            // Collapse the box (QA-044: ResponseBody is collapsed while coloured view is shown)
            box.Visibility = Visibility.Collapsed;
            Pump(window);

            // Set span while collapsed: must not throw ArgumentOutOfRangeException
            TextBoxHighlight.SetSpan(box, new TextSpan(12, 11));
            Pump(window);

            Assert.Equal(12, box.SelectionStart);
            Assert.Equal(11, box.SelectionLength);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Applying_span_with_invalid_or_out_of_bounds_offsets_resets_selection_safely() => OnSta(() =>
    {
        var box = new TextBox { Text = "Short text", Visibility = Visibility.Visible };
        var window = new Window { Content = box, Width = 300, Height = 200, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
        window.Show();
        try
        {
            Pump(window);

            // Beyond text length
            TextBoxHighlight.SetSpan(box, new TextSpan(5, 50));
            Pump(window);
            Assert.Equal(0, box.SelectionStart);
            Assert.Equal(0, box.SelectionLength);

            // Negative start
            TextBoxHighlight.SetSpan(box, new TextSpan(-1, 5));
            Pump(window);
            Assert.Equal(0, box.SelectionStart);
            Assert.Equal(0, box.SelectionLength);

            // Negative length
            TextBoxHighlight.SetSpan(box, new TextSpan(2, -3));
            Pump(window);
            Assert.Equal(0, box.SelectionStart);
            Assert.Equal(0, box.SelectionLength);

            // Null span
            TextBoxHighlight.SetSpan(box, null);
            Pump(window);
            Assert.Equal(0, box.SelectionStart);
            Assert.Equal(0, box.SelectionLength);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Becoming_visible_applies_and_scrolls_span() => OnSta(() =>
    {
        var box = new TextBox
        {
            Text = string.Join("\r\n", Enumerable.Range(1, 100).Select(i => $"Line {i}: test data")),
            Visibility = Visibility.Collapsed,
            Height = 100,
        };
        var window = new Window { Content = box, Width = 300, Height = 200, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
        window.Show();
        try
        {
            Pump(window);

            // Set span while collapsed
            var targetIndex = box.Text.IndexOf("Line 80:");
            TextBoxHighlight.SetSpan(box, new TextSpan(targetIndex, 7));
            Pump(window);

            // Now make the box visible
            box.Visibility = Visibility.Visible;
            Pump(window);

            Assert.Equal(targetIndex, box.SelectionStart);
            Assert.Equal(7, box.SelectionLength);
            Assert.True(box.VerticalOffset > 0, "TextBox should scroll to the highlighted line when made visible.");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Find_in_body_in_MainWindow_with_collapsed_ResponseBody_does_not_crash() => InWindow((window, vm) =>
    {
        // Response is shown in rich view by default, so ResponseBody is collapsed
        var plainBox = (TextBox)Find(window, "ResponseBody");
        var richBox = (RichTextBox)Find(window, "ResponseBodyColoured");

        Assert.Equal(Visibility.Collapsed, plainBox.Visibility);
        Assert.Equal(Visibility.Visible, richBox.Visibility);

        // Search text updates HighlightSpan, which binds to both ResponseBodyColoured and ResponseBody
        vm.Response.SearchText = "user number 50";
        Pump(window);

        Assert.True(vm.Response.MatchCount > 0);
        Assert.NotNull(vm.Response.HighlightSpan);
        Assert.Equal(vm.Response.HighlightSpan!.Value.Start, plainBox.SelectionStart);
        Assert.Equal(vm.Response.HighlightSpan!.Value.Length, plainBox.SelectionLength);
    });
}
