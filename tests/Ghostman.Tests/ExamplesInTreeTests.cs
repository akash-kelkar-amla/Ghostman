using System.Windows.Controls;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>Saved responses (examples) sit under their request in the collection tree, like Postman.</summary>
public class ExamplesInTreeTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    static RequestDef Request() => new()
    {
        Name = "Bulk Update", Method = "PUT", Url = "http://x.test",
        SavedResponses = [new SavedResponse { Name = "200 OK With Submaster", Status = 200, Body = "{\"with\":1}" },
                          new SavedResponse { Name = "200 OK Without Submaster", Status = 200, Body = "{\"with\":0}" }],
    };

    [Fact]
    public void Picking_an_example_opens_its_request_showing_that_response()
    {
        var stored = Request();
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Knox", Requests = [stored] });
        var vm = new MainViewModel(new MemoryStore(data), new RequestExecutor(new HttpClient()));

        vm.Collections.OnSelectionChanged(stored.SavedResponses[1]);

        Assert.Same(stored, vm.Tabs.Selected.Origin);
        Assert.Same(stored.SavedResponses[1], vm.Response.SelectedSaved);

        vm.Collections.OnSelectionChanged(stored.SavedResponses[0]);   // same request: same tab, other example
        Assert.Single(vm.Tabs.Items, t => t.Origin == stored);
        Assert.Same(stored.SavedResponses[0], vm.Response.SelectedSaved);
    }

    [Fact]
    public void Tree_lists_a_requests_examples_as_its_children() => UiHarness.InWindow((w, vm) =>
    {
        var c = vm.Collections.Create("Knox");
        c.IsExpanded = true;
        var stored = vm.Collections.AddTo(c, Request());
        UiHarness.Pump(w);

        var tree = (TreeView)w.FindName("Tree");
        var collectionItem = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(c);
        var requestItem = (TreeViewItem)collectionItem.ItemContainerGenerator.ContainerFromItem(stored);
        requestItem.IsExpanded = true;
        UiHarness.Pump(w);

        Assert.Equal(stored.SavedResponses, requestItem.Items.Cast<SavedResponse>());
        var example = (TreeViewItem)requestItem.ItemContainerGenerator.ContainerFromIndex(0);
        var menu = example.ContextMenu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Rename...", "Delete"], menu.Select(m => (string)m.Header));
        Assert.Same(vm.Collections, example.Tag);   // the menu reaches the commands through the item's Tag
    });

    static (MainViewModel Vm, RequestDef Stored) Opened(int example)
    {
        var stored = Request();
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Knox", Requests = [stored] });
        var vm = new MainViewModel(new MemoryStore(data), new RequestExecutor(new HttpClient()));
        vm.Collections.OnSelectionChanged(stored.SavedResponses[example]);
        return (vm, stored);
    }

    [Fact]
    public void Rename_from_the_tree_renames_the_example_and_the_open_tab_follows()
    {
        var (vm, stored) = Opened(1);
        vm.Collections.AskRename = _ => "No Submaster";

        vm.Collections.RenameCommand.Execute(null);

        Assert.Equal("No Submaster", stored.SavedResponses[1].Name);
        Assert.Same(stored.SavedResponses[1], vm.Response.SelectedSaved);   // still showing it
    }

    [Fact]
    public void Delete_from_the_tree_removes_the_example_and_the_open_tab_shows_the_latest_left()
    {
        var (vm, stored) = Opened(1);
        var kept = stored.SavedResponses[0];

        vm.Collections.DeleteCommand.Execute(null);

        Assert.Equal([kept], stored.SavedResponses);
        Assert.Same(kept, vm.Response.SelectedSaved);

        vm.Collections.OnSelectionChanged(kept);
        vm.Collections.DeleteCommand.Execute(null);   // the last one: the tab has nothing saved to show
        Assert.Empty(stored.SavedResponses);
        Assert.Null(vm.Response.SelectedSaved);
        Assert.Single(vm.Collections.Items[0].Requests);   // the request itself stays
    }
}
