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
    ResponseViewModel? watchedResponse;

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

    internal void RecordSplitRatio()
    {
        if (vm.IsSideBySide)
        {
            double w0 = RequestPane.Bounds.Width, w2 = ResponsePane.Bounds.Width;
            if (w0 > 0 && w2 > 0) vm.SideBySideSplitRatio = Math.Clamp(w0 / (w0 + w2), 0.1, 0.9);
        }
        else
        {
            double h0 = RequestPane.Bounds.Height, h2 = ResponsePane.Bounds.Height;
            if (h0 > 0 && h2 > 0) vm.StackedSplitRatio = Math.Clamp(h0 / (h0 + h2), 0.1, 0.9);
        }
    }

    // Until the user drags the split, the request gets two thirds while there is no response, half once there is one.
    void WatchResponse()
    {
        if (watchedResponse != null) watchedResponse.PropertyChanged -= OnResponseChanged;
        watchedResponse = vm.Response;
        watchedResponse.PropertyChanged += OnResponseChanged;
        ApplyPaneLayout();
    }

    void OnResponseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResponseViewModel.HasResponse)) Dispatcher.UIThread.Post(ApplyPaneLayout);
        if (e.PropertyName is nameof(ResponseViewModel.Status) or null or "")
        {
            Dispatcher.UIThread.Post(() => AutomationProperties.SetName(StatusText, vm.Response.Status));
        }
    }

    internal void ApplyPaneLayout()
    {
        var rows = WorkspaceGrid.RowDefinitions;
        var cols = WorkspaceGrid.ColumnDefinitions;
        if (vm.IsSideBySide)
        {
            var ratio = vm.SideBySideSplitRatio ?? 0.5;
            Set(rows[0], new GridLength(1, GridUnitType.Star), 0);
            Set(rows[1], new GridLength(0), 0);
            Set(rows[2], new GridLength(0), 0);
            Set(cols[0], new GridLength(ratio, GridUnitType.Star), 360);
            Set(cols[1], GridLength.Auto, 0);
            Set(cols[2], new GridLength(1 - ratio, GridUnitType.Star), 360);
            Place(ResponseSplitter, 0, 1);
            Place(ResponsePane, 0, 2);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (8, double.NaN, GridResizeDirection.Columns);
        }
        else
        {
            var request = vm.StackedSplitRatio ?? (vm.Response.HasResponse ? 0.5 : 2.0 / 3);
            Set(cols[0], new GridLength(1, GridUnitType.Star), 0);
            Set(cols[1], new GridLength(0), 0);
            Set(cols[2], new GridLength(0), 0);
            Set(rows[0], new GridLength(request, GridUnitType.Star), 120);
            Set(rows[1], GridLength.Auto, 0);
            Set(rows[2], new GridLength(1 - request, GridUnitType.Star), 120);
            Place(ResponseSplitter, 1, 0);
            Place(ResponsePane, 2, 0);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (double.NaN, 8, GridResizeDirection.Rows);
        }
    }

    static void Set(RowDefinition row, GridLength height, double min) => (row.Height, row.MinHeight) = (height, min);
    static void Set(ColumnDefinition col, GridLength width, double min) => (col.Width, col.MinWidth) = (width, min);
    static void Place(Control control, int row, int column) { Grid.SetRow(control, row); Grid.SetColumn(control, column); }
}
