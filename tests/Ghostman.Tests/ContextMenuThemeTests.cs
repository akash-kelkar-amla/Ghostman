using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ghostman.Tests;

/// <summary>Issue #21: the stock menu template ignored the theme, giving white-on-white text in dark mode.</summary>
public class ContextMenuThemeTests
{
    [Fact]
    public void Context_menu_uses_the_theme_surface_and_text_colours() => UiHarness.InWindow((window, _) =>
    {
        var menu = new ContextMenu { Style = (Style)window.FindResource(typeof(ContextMenu)) };
        menu.Items.Add(new MenuItem { Header = "Rename..." });
        menu.Resources = window.Resources;
        menu.Measure(new Size(300, 200));
        menu.Arrange(new Rect(0, 0, menu.DesiredSize.Width, menu.DesiredSize.Height));
        menu.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)menu.ActualWidth, (int)menu.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(menu);
        var px = new byte[4];
        bitmap.CopyPixels(new Int32Rect(menu.ActualWidth > 6 ? 3 : 0, (int)menu.ActualHeight - 3, 1, 1), px, 4, 0);

        var surface = ((SolidColorBrush)window.FindResource("SurfaceBrush")).Color;
        Assert.Equal((surface.B, surface.G, surface.R), (px[0], px[1], px[2]));
        var item = (MenuItem)menu.Items[0]!;
        Assert.Equal(((SolidColorBrush)window.FindResource("TextBrush")).Color, ((SolidColorBrush)item.Foreground).Color);
    });
}
