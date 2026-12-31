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

        Assert.False(vm.Validate());

        vm.Name = "login";
        Assert.True(vm.Validate());
    }

    [Fact]
    public void Without_collections_a_new_collection_name_is_required()
    {
        var vm = new SaveRequestViewModel([], null, "login");
        Assert.False(vm.Validate());

        vm.NewCollectionName = "Auth";
        Assert.True(vm.Validate());

        vm.NewCollectionName = "  ";
        Assert.False(vm.Validate());
    }
}
