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
    public void Overwrite_replaces_a_stored_request()
    {
        var vm = Vm(out var col);
        var origin = new RequestDef { Name = "a", Url = "1" };
        col.Requests.Add(origin);

        var saved = vm.Overwrite(new RequestDef { Name = "a", Url = "2" }, origin);

        Assert.Same(saved, col.Requests.Single());
        Assert.Equal("2", saved!.Url);
    }

    [Fact]
    public void Overwrite_returns_null_when_origin_is_missing_or_not_stored()
    {
        var vm = Vm(out var col);

        Assert.Null(vm.Overwrite(new RequestDef(), null));
        Assert.Null(vm.Overwrite(new RequestDef(), new RequestDef { Name = "gone" }));
        Assert.Empty(col.Requests);
    }

    [Fact]
    public void AddTo_stores_in_the_given_collection_and_makes_it_current()
    {
        var vm = Vm(out _);
        var other = vm.Create("other");

        var saved = vm.AddTo(other, new RequestDef { Name = "x" });

        Assert.Same(saved, other.Requests.Single());
        Assert.Same(other, vm.Current);
    }

    [Fact]
    public void Create_trims_the_name_and_appends()
    {
        var vm = Vm(out _);

        var created = vm.Create("  Demo ");

        Assert.Equal("Demo", created.Name);
        Assert.Same(created, vm.Items.Last());
    }

    [Fact]
    public void Current_follows_selection_and_is_null_after_that_collection_is_deleted()
    {
        var vm = Vm(out var col);
        vm.OnSelectionChanged(col);
        Assert.Same(col, vm.Current);

        vm.DeleteCommand.Execute(null);

        Assert.Null(vm.Current);
    }

    [Fact]
    public void Selecting_a_request_makes_its_collection_current_and_raises_RequestOpened()
    {
        var vm = Vm(out var col);
        var saved = new RequestDef { Name = "a" };
        col.Requests.Add(saved);
        RequestDef? opened = null;
        vm.RequestOpened += r => opened = r;

        vm.OnSelectionChanged(saved);

        Assert.Same(saved, opened);
        Assert.Same(col, vm.Current);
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
