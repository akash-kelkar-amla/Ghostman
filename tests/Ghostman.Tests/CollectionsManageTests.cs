using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsManageTests
{
    static CollectionsViewModel Vm(params Collection[] items) => new(new ObservableCollection<Collection>(items));

    static Collection Col(string name, params RequestDef[] requests)
    {
        var c = new Collection { Name = name };
        foreach (var r in requests) c.Requests.Add(r);
        return c;
    }

    static RequestDef Req(string name) => new() { Name = name, Url = "http://x/" + name };

    // ---- rename ----

    [Fact]
    public void Rename_collection_uses_the_trimmed_answer_and_notifies()
    {
        var c = Col("old");
        var vm = Vm(c);
        vm.OnSelectionChanged(c);
        vm.AskRename = cur => { Assert.Equal("old", cur); return "  new "; };
        var raised = new List<string?>();
        c.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.RenameCommand.Execute(null);

        Assert.Equal("new", c.Name);
        Assert.Contains(nameof(Collection.Name), raised);
    }

    [Fact]
    public void Rename_request_raises_RequestRenamed_with_the_old_name()
    {
        var r = Req("old");
        var vm = Vm(Col("c", r));
        vm.OnSelectionChanged(r);
        vm.AskRename = _ => "new";
        (RequestDef, string)? seen = null;
        vm.RequestRenamed += (req, old) => seen = (req, old);

        vm.RenameCommand.Execute(null);

        Assert.Equal("new", r.Name);
        Assert.Equal((r, "old"), seen);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("same")]
    public void Rename_cancel_blank_or_unchanged_keeps_the_name(string? answer)
    {
        var r = Req("same");
        var vm = Vm(Col("c", r));
        vm.OnSelectionChanged(r);
        vm.AskRename = _ => answer;
        var renamed = false;
        vm.RequestRenamed += (_, _) => renamed = true;

        vm.RenameCommand.Execute(null);

        Assert.Equal("same", r.Name);
        Assert.False(renamed);
    }

    [Fact]
    public void Rename_with_nothing_selected_or_no_view_does_nothing()
    {
        var vm = Vm(Col("c"));

        vm.RenameCommand.Execute(null);                 // nothing selected, no delegate
        vm.AskRename = _ => throw new InvalidOperationException("must not ask");
        vm.RenameCommand.Execute(null);                 // nothing selected
    }

    // ---- duplicate ----

    [Fact]
    public void Duplicate_collection_is_an_independent_deep_copy_placed_after_the_original()
    {
        var r = Req("a");
        r.SavedResponses.Add(new SavedResponse { Name = "ok", Body = "kept" });
        var original = Col("Shop", r);
        var vm = Vm(original, Col("Other"));
        vm.OnSelectionChanged(original);

        vm.DuplicateCommand.Execute(null);

        Assert.Equal(["Shop", "Shop (copy)", "Other"], vm.Items.Select(c => c.Name));
        var copy = vm.Items[1];
        Assert.Equal("kept", copy.Requests[0].SavedResponses[0].Body);
        Assert.NotSame(r, copy.Requests[0]);
        copy.Requests[0].Url = "changed";
        copy.Requests[0].SavedResponses.Clear();
        Assert.Equal("http://x/a", r.Url);
        Assert.Single(r.SavedResponses);
    }

    [Fact]
    public void Duplicating_twice_keeps_names_unique()
    {
        var c = Col("Shop");
        var vm = Vm(c);
        vm.OnSelectionChanged(c);

        vm.DuplicateCommand.Execute(null);
        vm.DuplicateCommand.Execute(null);

        Assert.Equal(["Shop", "Shop (copy) (2)", "Shop (copy)"], vm.Items.Select(x => x.Name));
    }

    [Fact]
    public void Duplicate_request_copies_its_saved_responses_into_the_same_collection_after_it()
    {
        var r = Req("login");
        r.SavedResponses.Add(new SavedResponse { Name = "ok", Body = "kept" });
        var c = Col("c", r, Req("logout"));
        var vm = Vm(c);
        vm.OnSelectionChanged(r);

        vm.DuplicateCommand.Execute(null);

        Assert.Equal(["login", "login (copy)", "logout"], c.Requests.Select(x => x.Name));
        Assert.Equal("kept", c.Requests[1].SavedResponses.Single().Body);
        Assert.NotSame(r.SavedResponses, c.Requests[1].SavedResponses);
    }

    // ---- move ----

    [Fact]
    public void Move_transfers_the_same_request_object_and_makes_the_target_current()
    {
        var r = Req("a");
        var from = Col("from", r);
        var to = Col("to");
        var vm = Vm(from, to);
        vm.OnSelectionChanged(r);

        vm.MoveCommand.Execute(to);

        Assert.Empty(from.Requests);
        Assert.Same(r, to.Requests.Single());
        Assert.Same(to, vm.Current);
        Assert.True(vm.IsStored(r));
    }

    [Fact]
    public void Move_targets_exclude_the_requests_own_collection_and_are_empty_for_collections()
    {
        var r = Req("a");
        var from = Col("from", r);
        var a = Col("a");
        var b = Col("b");
        var vm = Vm(from, a, b);

        vm.OnSelectionChanged(r);
        Assert.Equal([a, b], vm.MoveTargets);
        Assert.True(vm.CanMove);

        vm.OnSelectionChanged(from);
        Assert.Empty(vm.MoveTargets);
        Assert.False(vm.CanMove);
    }

    [Fact]
    public void Cannot_move_when_there_is_only_one_collection()
    {
        var r = Req("a");
        var vm = Vm(Col("only", r));
        vm.OnSelectionChanged(r);

        Assert.False(vm.CanMove);
    }

    [Fact]
    public void Move_to_the_same_collection_or_with_a_collection_selected_does_nothing()
    {
        var r = Req("a");
        var c = Col("c", r);
        var other = Col("other");
        var vm = Vm(c, other);

        vm.OnSelectionChanged(c);
        vm.MoveCommand.Execute(other);                  // a collection is selected
        Assert.Single(c.Requests);

        vm.OnSelectionChanged(r);
        vm.MoveCommand.Execute(c);                      // already there
        Assert.Single(c.Requests);
        Assert.Empty(other.Requests);
    }

    [Fact]
    public void MoveTargets_change_is_announced_when_the_selection_changes()
    {
        var r = Req("a");
        var vm = Vm(Col("c", r), Col("d"));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.OnSelectionChanged(r);

        Assert.Contains(nameof(CollectionsViewModel.MoveTargets), raised);
        Assert.Contains(nameof(CollectionsViewModel.CanMove), raised);
    }
}
