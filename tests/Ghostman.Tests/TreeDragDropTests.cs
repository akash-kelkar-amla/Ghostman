using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

public class TreeDragDropTests
{
    [Fact]
    public void Tree_InMainWindow_HasTreeDragDropEnabledAndAllowDropTrue() => UiHarness.InWindow((w, vm) =>
    {
        var tree = (TreeView)w.FindName("Tree");
        Assert.NotNull(tree);
        Assert.True(TreeDragDrop.GetIsEnabled(tree));
        Assert.True(tree.AllowDrop);
    });

    [Fact]
    public void TreeDragDrop_AttachingAndDetaching_TogglesAllowDrop() => UiHarness.OnSta(() =>
    {
        var tree = new TreeView();
        Assert.False(TreeDragDrop.GetIsEnabled(tree));
        Assert.False(tree.AllowDrop);

        TreeDragDrop.SetIsEnabled(tree, true);
        Assert.True(TreeDragDrop.GetIsEnabled(tree));
        Assert.True(tree.AllowDrop);

        TreeDragDrop.SetIsEnabled(tree, false);
        Assert.False(TreeDragDrop.GetIsEnabled(tree));
    });

    [Fact]
    public void TreeDragDrop_SelectionSafety_NullSelectedItemChanged_DoesNotThrow() => UiHarness.InWindow((w, vm) =>
    {
        var col = new Collection { Name = "Col" };
        var req = new RequestDef { Name = "Req" };
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);
        UiHarness.Pump(w);

        // Explicitly trigger OnSelectionChanged with null: must not throw
        var exception = Record.Exception(() => vm.Collections.OnSelectionChanged(null));
        Assert.Null(exception);
        Assert.Null(vm.Collections.Selected);
    });
}
