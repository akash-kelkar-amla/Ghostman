using System.Windows.Controls;
using System.Windows.Media;

namespace Ghostman.Tests;

/// <summary>Issue #22: "No response yet" rendered black on the dark background.</summary>
public class StatusTextThemeTests
{
    [Fact]
    public void Status_text_without_a_status_code_uses_the_themed_text_colour() => UiHarness.InWindow((window, vm) =>
    {
        vm.Response.Clear();
        UiHarness.Pump(window);

        var text = (TextBlock)window.FindName("StatusText");
        Assert.Equal(((SolidColorBrush)window.FindResource("TextBrush")).Color, ((SolidColorBrush)text.Foreground).Color);
    });
}
