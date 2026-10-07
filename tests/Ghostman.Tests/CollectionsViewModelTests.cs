using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsViewModelTests
{
    static CollectionsViewModel Vm(out Collection col)
    {
        col = new Collection { Name = "c" };
        return new CollectionsViewModel(new ObservableCollection<Collection> { col });
    }

    [Fact]
    public void Save_without_any_collection_returns_null()
    {
        var vm = new CollectionsViewModel([]);

        Assert.Null(vm.Save(new RequestDef { Url = "u" }, null));
    }

    [Fact]
    public void Save_adds_to_first_collection_and_names_after_url_when_unnamed()
    {
        var vm = Vm(out var col);

        var saved = vm.Save(new RequestDef { Url = "http://x" }, null);

        Assert.Same(saved, col.Requests.Single());
        Assert.Equal("http://x", saved!.Name);
    }

    [Fact]
    public void Save_adds_to_the_selected_collection()
    {
        var vm = Vm(out _);
        var second = new Collection { Name = "second" };
        vm.Items.Add(second);
        vm.OnSelectionChanged(second);

        vm.Save(new RequestDef { Name = "a" }, null);

        Assert.Single(second.Requests);
    }

    [Fact]
    public void Saving_with_a_saved_origin_replaces_it_instead_of_adding()
    {
        var vm = Vm(out var col);
        var origin = new RequestDef { Name = "a", Url = "1" };
        col.Requests.Add(origin);

        vm.Save(new RequestDef { Name = "a", Url = "2" }, origin);

        Assert.Equal("2", col.Requests.Single().Url);
    }

    [Fact]
    public void Saving_with_a_deleted_origin_adds_a_new_entry()
    {
        var vm = Vm(out var col);

        vm.Save(new RequestDef { Name = "b" }, new RequestDef { Name = "gone" });

        Assert.Single(col.Requests);
    }

    [Fact]
    public void Selecting_a_request_raises_RequestOpened()
    {
        var vm = Vm(out var col);
        var saved = new RequestDef { Name = "a" };
        col.Requests.Add(saved);
        RequestDef? opened = null;
        vm.RequestOpened += r => opened = r;

        vm.OnSelectionChanged(saved);

        Assert.Same(saved, opened);
    }

    [Fact]
    public void Add_creates_collection_from_trimmed_name_and_clears_input()
    {
        var vm = Vm(out _);
        vm.NewName = "  Demo ";

        vm.AddCommand.Execute(null);

        Assert.Equal("Demo", vm.Items.Last().Name);
        Assert.Equal("", vm.NewName);
    }

    [Fact]
    public void Delete_removes_selected_request()
    {
        var vm = Vm(out var col);
        var saved = new RequestDef { Name = "a" };
        col.Requests.Add(saved);
        vm.OnSelectionChanged(saved);

        vm.DeleteCommand.Execute(null);

        Assert.Empty(col.Requests);
    }
}
