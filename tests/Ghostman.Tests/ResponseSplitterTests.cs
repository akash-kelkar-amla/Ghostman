using System.Windows;
using System.Windows.Controls;

namespace Ghostman.Tests;

/// <summary>A splitter between request and response lets the user resize the response pane.</summary>
public class ResponseSplitterTests
{
    [Fact]
    public void Splitter_resizes_the_request_and_response_rows() => UiHarness.InWindow((w, _) =>
    {
        var splitter = (GridSplitter)w.FindName("ResponseSplitter");
        var grid = (Grid)splitter.Parent;
        int row = Grid.GetRow(splitter);

        Assert.Equal(GridResizeDirection.Rows, splitter.ResizeDirection);
        Assert.Equal(GridResizeBehavior.PreviousAndNext, splitter.ResizeBehavior);
        Assert.True(grid.RowDefinitions[row - 1].Height.IsStar, "request row must be star-sized");
        Assert.True(grid.RowDefinitions[row + 1].Height.IsStar, "response row must be star-sized");
        Assert.True(grid.RowDefinitions[row - 1].MinHeight > 0 && grid.RowDefinitions[row + 1].MinHeight > 0,
            "neither pane may be dragged shut");
    });

    [Fact]
    public void Toggling_pane_layout_updates_grid_and_splitter_properties() => UiHarness.InWindow((w, vm) =>
    {
        var splitter = (GridSplitter)w.FindName("ResponseSplitter");
        var grid = (Grid)splitter.Parent;

        // Initially Stacked
        Assert.Equal(GridResizeDirection.Rows, splitter.ResizeDirection);
        Assert.Equal(0, Grid.GetRow((UIElement)w.FindName("RequestPane")));
        Assert.Equal(1, Grid.GetRow(splitter));
        Assert.Equal(2, Grid.GetRow((UIElement)w.FindName("ResponsePane")));
        Assert.Equal(0, Grid.GetColumn((UIElement)w.FindName("RequestPane")));
        Assert.Equal(0, Grid.GetColumn(splitter));
        Assert.Equal(0, Grid.GetColumn((UIElement)w.FindName("ResponsePane")));
        Assert.Equal(120, grid.RowDefinitions[0].MinHeight);
        Assert.Equal(120, grid.RowDefinitions[2].MinHeight);

        // Toggle to Side-by-Side
        vm.TogglePaneLayoutCommand.Execute(null);
        UiHarness.Pump(w);

        Assert.Equal(GridResizeDirection.Columns, splitter.ResizeDirection);
        Assert.Equal(0, Grid.GetRow((UIElement)w.FindName("RequestPane")));
        Assert.Equal(0, Grid.GetRow(splitter));
        Assert.Equal(0, Grid.GetRow((UIElement)w.FindName("ResponsePane")));
        Assert.Equal(0, Grid.GetColumn((UIElement)w.FindName("RequestPane")));
        Assert.Equal(1, Grid.GetColumn(splitter));
        Assert.Equal(2, Grid.GetColumn((UIElement)w.FindName("ResponsePane")));
        Assert.Equal(360, grid.ColumnDefinitions[0].MinWidth);
        Assert.Equal(360, grid.ColumnDefinitions[2].MinWidth);
        Assert.True(grid.ColumnDefinitions[0].Width.IsStar);
        Assert.True(grid.ColumnDefinitions[2].Width.IsStar);

        // Toggle back to Stacked
        vm.TogglePaneLayoutCommand.Execute(null);
        UiHarness.Pump(w);

        Assert.Equal(GridResizeDirection.Rows, splitter.ResizeDirection);
        Assert.Equal(1, Grid.GetRow(splitter));
        Assert.Equal(2, Grid.GetRow((UIElement)w.FindName("ResponsePane")));
        Assert.Equal(120, grid.RowDefinitions[0].MinHeight);
        Assert.Equal(120, grid.RowDefinitions[2].MinHeight);
        Assert.True(grid.RowDefinitions[0].Height.IsStar);
        Assert.True(grid.RowDefinitions[2].Height.IsStar);
    });

    [Fact]
    public void Quick_toggle_button_toggles_layout_and_updates_content_and_tooltip() => UiHarness.InWindow((w, vm) =>
    {
        var button = (Button)w.FindName("ToggleLayoutButton");
        Assert.NotNull(button);
        Assert.Equal(vm.TogglePaneLayoutCommand, button.Command);

        Assert.Equal(Ghostman.Core.Models.PaneLayout.Stacked, vm.PaneLayout);
        Assert.Equal("\uE740", button.Content);
        Assert.Contains("side-by-side", (string)button.ToolTip, StringComparison.OrdinalIgnoreCase);

        button.Command.Execute(null);
        UiHarness.Pump(w);

        Assert.Equal(Ghostman.Core.Models.PaneLayout.SideBySide, vm.PaneLayout);
        Assert.Equal("\uE799", button.Content);
        Assert.Contains("stacked", (string)button.ToolTip, StringComparison.OrdinalIgnoreCase);
    });
}
