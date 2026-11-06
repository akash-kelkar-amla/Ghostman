using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>A check box column ("On", "Secret", ...) sits in the vertical middle of its row, level with the row's text.</summary>
public class GridCheckBoxAlignmentTests
{
    static IEnumerable<T> Descendants<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is T t) yield return t;
            foreach (var x in Descendants<T>(child)) yield return x;
        }
    }

    [Fact]
    public void On_check_box_is_vertically_centred_in_its_row() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Params.Add(new KeyValue { Key = "page", Value = "2" });
        UiHarness.Pump(w);
        var grid = (DataGrid)w.FindName("ParamsGrid");
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var box = Descendants<CheckBox>(row).First();

        var top = box.TranslatePoint(new Point(0, 0), row).Y;
        var boxMiddle = top + box.ActualHeight / 2;

        Assert.InRange(boxMiddle, row.ActualHeight / 2 - 2, row.ActualHeight / 2 + 2);
    });
}
