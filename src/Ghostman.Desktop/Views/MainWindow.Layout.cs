using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Window placement and stacked/side-by-side pane layout (ADR 0039, ADR 0059).</summary>
public partial class MainWindow
{
    PixelRect? normalBounds; // the last bounds while not maximised, saved as the placement

    void RememberNormalBounds()
    {
        if (WindowState == WindowState.Normal && IsVisible)
            normalBounds = new PixelRect(Position, PixelSize.FromSize(ClientSize, DesktopScaling));
    }

    void SavePlacement()
    {
        if (normalBounds is not { } b) return;
        var scale = DesktopScaling;
        vm.Window = new()
        {
            Left = b.X / scale, Top = b.Y / scale, Width = b.Width / scale, Height = b.Height / scale,
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    // Ignored when the saved rectangle is too small or no longer overlaps any screen (e.g. a monitor was unplugged).
    void RestorePlacement()
    {
        if (vm.Window is not { } w || w.Width < MinWidth + 100 || w.Height < MinHeight + 100 || Screens.Primary is not { } primary) return;
        var scale = primary.Scaling;
        var bounds = new PixelRect((int)(w.Left * scale), (int)(w.Top * scale), (int)(w.Width * scale), (int)(w.Height * scale));
        if (!Screens.All.Any(s => s.Bounds.Intersects(bounds))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = bounds.Position;
        (Width, Height) = (w.Width, w.Height);
        if (w.Maximized) WindowState = WindowState.Maximized;
    }
}
