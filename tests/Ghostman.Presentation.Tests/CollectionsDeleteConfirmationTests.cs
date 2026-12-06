using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsDeleteConfirmationTests
{
    static CollectionsViewModel Vm(params Collection[] items) => new(new ObservableCollection<Collection>(items));

    static Collection Col(string name, params RequestDef[] requests)
    {
        var c = new Collection { Name = name };
        foreach (var r in requests) c.Requests.Add(r);
        return c;
    }

    [Fact]
    public void Delete_collection_prompts_confirmation_with_target_collection()
    {
        var col = Col("My API");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        Collection? prompted = null;
        vm.ConfirmDeleteCollection = c => { prompted = c; return Task.FromResult<string?>(null); };

        vm.DeleteCommand.Execute(null);

        Assert.Same(col, prompted);
        Assert.Contains(col, vm.Items);
    }

    [Fact]
    public void Delete_collection_with_matching_name_confirms_and_deletes_collection()
    {
        var col = Col("Production Services");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        vm.ConfirmDeleteCollection = c => Task.FromResult<string?>(c.Name);

        vm.DeleteCommand.Execute(null);

        Assert.DoesNotContain(col, vm.Items);
    }

    [Fact]
    public void Delete_collection_with_mismatched_name_prevents_deletion()
    {
        var col = Col("Production Services");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        vm.ConfirmDeleteCollection = _ => Task.FromResult<string?>("Different Name");

        vm.DeleteCommand.Execute(null);

        Assert.Contains(col, vm.Items);
    }

    [Fact]
    public void Delete_collection_with_different_casing_prevents_deletion()
    {
        var col = Col("Production Services");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        vm.ConfirmDeleteCollection = _ => Task.FromResult<string?>("production services");

        vm.DeleteCommand.Execute(null);

        Assert.Contains(col, vm.Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Production Services ")]
    [InlineData(" Production Services")]
    public void Delete_collection_cancelled_or_invalid_input_prevents_deletion(string? input)
    {
        var col = Col("Production Services");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        vm.ConfirmDeleteCollection = _ => Task.FromResult(input);

        vm.DeleteCommand.Execute(null);

        Assert.Contains(col, vm.Items);
    }

    [Fact]
    public void Delete_shared_collection_does_not_prompt_for_confirmation_and_shows_notice()
    {
        var shared = Col("Shared API");
        shared.SharedId = "s-123";
        var vm = Vm(shared);
        vm.OnSelectionChanged(shared);
        var prompted = false;
        vm.ConfirmDeleteCollection = _ => { prompted = true; return Task.FromResult<string?>("Shared API"); };

        vm.DeleteCommand.Execute(null);

        Assert.False(prompted);
        Assert.Contains(shared, vm.Items);
        Assert.Contains("shared", vm.Notice);
    }

    [Fact]
    public void Delete_collection_via_AskConfirmDeleteCollection_alias_functions_identically()
    {
        var col = Col("Staging API");
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        vm.AskConfirmDeleteCollection = c => Task.FromResult<string?>(c.Name);

        vm.DeleteCommand.Execute(null);

        Assert.DoesNotContain(col, vm.Items);
    }
}
