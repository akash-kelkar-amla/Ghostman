using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class SaveRequestViewModelTests
{
    static readonly Collection A = new() { Name = "a" }, B = new() { Name = "b" };

    [Fact]
    public void Preselects_the_given_collection_else_the_first()
    {
        Assert.Same(B, new SaveRequestViewModel([A, B], B, "n").SelectedCollection);
        Assert.Same(A, new SaveRequestViewModel([A, B], null, "n").SelectedCollection);
        Assert.Same(A, new SaveRequestViewModel([A, B], new Collection(), "n").SelectedCollection);
    }

    [Fact]
    public void Cannot_save_without_a_name()
    {
        var vm = new SaveRequestViewModel([A], null, "   ");

        Assert.False(vm.CanSave);

        vm.Name = "login";
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void Without_collections_a_new_collection_name_is_required()
    {
        var vm = new SaveRequestViewModel([], null, "login");
        Assert.False(vm.CanSave);

        vm.NewCollectionName = "Auth";
        Assert.True(vm.CanSave);

        vm.NewCollectionName = "  ";
        Assert.False(vm.CanSave);
    }

    [Fact]
    public void CanSave_changes_raise_property_changed()
    {
        var vm = new SaveRequestViewModel([A], null, "");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Name = "x";
        vm.SelectedCollection = null;
        vm.NewCollectionName = "y";

        Assert.Equal(3, raised.Count(n => n == nameof(SaveRequestViewModel.CanSave)));
    }
}
