using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class TreeBindingTests
{
    [Fact]
    public void A_collection_added_while_the_tree_is_bound_shows_once() => UiHarness.InWindow((w, vm) =>
    {
        vm.Collections.Items.Add(new Collection { Name = "A" });
        UiHarness.Pump(w);

        Assert.Single(vm.Collections.Items);
        Assert.Single(((TreeView)w.FindName("Tree")).Items);
    });
}
