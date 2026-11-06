using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Ghostman.Tests;

/// <summary>Icon-only buttons: the tooltip is the label, so it must also be the accessible (UI Automation) name.</summary>
public class IconButtonTests
{
    [Fact]
    public void Icon_button_takes_its_accessible_name_from_the_tooltip_and_uses_the_icon_font() => UiHarness.InWindow((window, _) =>
    {
        var button = new Button { Style = (Style)window.FindResource("IconButton"), Content = "", ToolTip = "Save" };

        Assert.Equal("Save", AutomationProperties.GetName(button));
        Assert.Contains("Segoe MDL2 Assets", button.FontFamily.Source);
    });

    [Fact]
    public void Text_buttons_in_the_main_window_now_show_icons_with_a_tooltip() => UiHarness.InWindow((window, _) =>
    {
        foreach (var name in new[] { "SaveButton", "SaveAsButton", "ImportButton", "ExportButton", "CopyButton", "ExportResponseButton" })
        {
            var button = (Button)window.FindName(name);
            Assert.Equal(window.FindResource("IconButton"), button.Style);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)), name);
        }
    });
}
