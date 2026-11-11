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
}
