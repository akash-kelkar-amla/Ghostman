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

        var exampleTab = vm.Tabs.Selected;
        Assert.Same(stored, exampleTab.Origin);
        Assert.Same(stored.SavedResponses[1], exampleTab.Example);
        Assert.Same(stored.SavedResponses[1], vm.Response.SelectedSaved);
        Assert.StartsWith("e.g. 200 OK Without Sub", exampleTab.Title);   // trimmed like every tab title

        vm.Collections.OnSelectionChanged(stored.SavedResponses[0]);   // another example: a tab of its own
        Assert.NotSame(exampleTab, vm.Tabs.Selected);
        vm.Collections.OnSelectionChanged(stored.SavedResponses[1]);   // the same example again: its tab, not a new one
        Assert.Same(exampleTab, vm.Tabs.Selected);

        vm.Collections.OnSelectionChanged(stored);   // the request itself opens in its own tab, not an example tab
        Assert.Null(vm.Tabs.Selected.Example);
        Assert.Equal(3, vm.Tabs.Items.Count(t => t.Origin == stored));
    }

    [Fact]
    public void Example_tab_names_the_example_and_shows_its_request_in_the_breadcrumb()
    {
        var (vm, stored) = Opened(1);
        var tab = vm.Tabs.Selected;

        Assert.Equal(["Knox", "Bulk Update"], vm.Breadcrumb);
        Assert.Equal("200 OK Without Submaster", tab.Name);

        tab.Name = "No Submaster";   // the name box renames the example, not the request
        Assert.Equal("No Submaster", stored.SavedResponses[1].Name);
        Assert.Equal("Bulk Update", stored.Name);
        Assert.StartsWith("e.g. No Submaster", tab.Title);
    }

    [Fact]
    public void Deleting_an_example_closes_its_tab()
    {
        var (vm, stored) = Opened(1);
        var tab = vm.Tabs.Selected;

        vm.Collections.DeleteCommand.Execute(null);

        Assert.DoesNotContain(tab, vm.Tabs.Items);
    }

    [Fact]
    public void An_example_tab_comes_back_after_a_restart()
    {
        var stored = Request();
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Knox", Requests = [stored] });
        var store = new MemoryStore(data);
        var vm = new MainViewModel(store, new RequestExecutor(new HttpClient()));
        vm.Collections.OnSelectionChanged(stored.SavedResponses[1]);
        vm.AutoSave();

        var again = new MainViewModel(store, new RequestExecutor(new HttpClient()));

        Assert.Contains(again.Tabs.Items, t => t.Example == stored.SavedResponses[1] && t.Origin == stored);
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
    public void Delete_from_the_tree_removes_the_example_and_the_request_tab_showing_it_moves_on()
    {
        var (vm, stored) = Opened(1);
        var kept = stored.SavedResponses[0];
        var requestTab = vm.Tabs.Open(stored, stored);   // the request's own tab shows its latest example
        Assert.Same(stored.SavedResponses[1], requestTab.Response.SelectedSaved);
        vm.Collections.OnSelectionChanged(stored.SavedResponses[1]);

        vm.Collections.DeleteCommand.Execute(null);

        Assert.Equal([kept], stored.SavedResponses);
        Assert.Same(kept, requestTab.Response.SelectedSaved);

        vm.Collections.OnSelectionChanged(kept);
        vm.Collections.DeleteCommand.Execute(null);   // the last one: the request tab has nothing saved to show
        Assert.Empty(stored.SavedResponses);
        Assert.Null(requestTab.Response.SelectedSaved);
        Assert.Single(vm.Collections.Items[0].Requests);   // the request itself stays
    }
}
