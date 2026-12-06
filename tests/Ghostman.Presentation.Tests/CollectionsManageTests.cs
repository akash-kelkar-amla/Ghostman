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
        vm.AskRename = cur => { Assert.Equal("old", cur); return Task.FromResult<string?>("  new "); };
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
        vm.AskRename = _ => Task.FromResult<string?>("new");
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
        vm.AskRename = _ => Task.FromResult(answer);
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

        vm.MoveCommand.Execute(new MoveTarget(to, null, "to"));

        Assert.Empty(from.Requests);
        Assert.Same(r, to.Requests.Single());
        Assert.Same(to, vm.Current);
        Assert.True(vm.IsStored(r));
    }

    [Fact]
    public void Move_targets_exclude_where_the_request_is_now_and_are_empty_for_collections()
    {
        var r = Req("a");
        var from = Col("from", r);
        var a = Col("a");
        var b = Col("b");
        var vm = Vm(from, a, b);

        vm.OnSelectionChanged(r);
        Assert.Equal([a, b], vm.MoveTargets.Select(t => t.Collection));                 // the root of every other collection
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
        vm.MoveCommand.Execute(new MoveTarget(other, null, "other"));   // a collection is selected
        Assert.Single(c.Requests);

        vm.OnSelectionChanged(r);
        vm.MoveCommand.Execute(new MoveTarget(c, null, "c"));           // already there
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

    // ---- sort ----

    static RequestDef Req(string name, string method) => new() { Name = name, Method = method };

    static (CollectionsViewModel vm, Collection col) Sortable(params RequestDef[] requests)
    {
        var col = Col("c", requests);
        var vm = Vm(col);
        vm.OnSelectionChanged(col);
        return (vm, col);
    }

    [Fact]
    public void Sort_by_name_ascending_ignores_case()
    {
        var (vm, col) = Sortable(Req("beta", "GET"), Req("Alpha", "GET"), Req("charlie", "GET"));

        vm.SortCommand.Execute(RequestSort.NameAscending);

        Assert.Equal(["Alpha", "beta", "charlie"], col.Requests.Select(r => r.Name));
    }

    [Fact]
    public void Sort_by_name_descending()
    {
        var (vm, col) = Sortable(Req("a", "GET"), Req("c", "GET"), Req("b", "GET"));

        vm.SortCommand.Execute(RequestSort.NameDescending);

        Assert.Equal(["c", "b", "a"], col.Requests.Select(r => r.Name));
    }

    [Fact]
    public void Sort_by_method_uses_the_standard_order_then_name_with_unknown_methods_last()
    {
        var (vm, col) = Sortable(
            Req("z-delete", "DELETE"), Req("b-post", "POST"), Req("x-custom", "PURGE"),
            Req("a-post", "POST"), Req("m-get", "get"), Req("p-put", "PUT"));

        vm.SortCommand.Execute(RequestSort.Method);

        Assert.Equal(["m-get", "a-post", "b-post", "p-put", "z-delete", "x-custom"], col.Requests.Select(r => r.Name));
    }

    [Fact]
    public void Sort_is_stable_for_equal_keys()
    {
        var first = Req("same", "GET");
        var second = Req("same", "POST");
        var (vm, col) = Sortable(first, second);

        vm.SortCommand.Execute(RequestSort.NameAscending);

        Assert.Same(first, col.Requests[0]);
        Assert.Same(second, col.Requests[1]);
    }

    [Fact]
    public void Sort_reorders_in_place_keeping_the_same_request_objects_and_does_nothing_when_already_sorted()
    {
        var a = Req("a", "GET");
        var b = Req("b", "GET");
        var (vm, col) = Sortable(b, a);
        var moves = 0;
        col.Requests.CollectionChanged += (_, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move) moves++; };

        vm.SortCommand.Execute(RequestSort.NameAscending);
        Assert.Equal([a, b], col.Requests);
        var after = moves;

        vm.SortCommand.Execute(RequestSort.NameAscending);   // already sorted
        Assert.Equal(after, moves);
        Assert.True(vm.IsStored(a));
    }

    [Fact]
    public void Sort_only_touches_the_selected_collection_and_ignores_a_selected_request()
    {
        var r1 = Req("b", "GET");
        var r2 = Req("a", "GET");
        var other = Col("other", Req("z", "GET"), Req("y", "GET"));
        var col = Col("c", r1, r2);
        var vm = Vm(col, other);

        vm.OnSelectionChanged(r1);                            // a request is selected
        vm.SortCommand.Execute(RequestSort.NameAscending);
        Assert.Equal([r1, r2], col.Requests);

        vm.OnSelectionChanged(col);
        vm.SortCommand.Execute(RequestSort.NameAscending);
        Assert.Equal([r2, r1], col.Requests);
        Assert.Equal(["z", "y"], other.Requests.Select(r => r.Name));
    }

    [Fact]
    public void Sorting_an_empty_or_single_request_collection_is_fine()
    {
        var (vm, col) = Sortable();
        vm.SortCommand.Execute(RequestSort.Method);
        Assert.Empty(col.Requests);

        var (vm2, col2) = Sortable(Req("only", "GET"));
        vm2.SortCommand.Execute(RequestSort.NameDescending);
        Assert.Single(col2.Requests);
    }

    [Fact]
    public void IsCollectionSelected_follows_the_selection_and_is_announced()
    {
        var r = Req("a", "GET");
        var col = Col("c", r);
        var vm = Vm(col);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.OnSelectionChanged(col);
        Assert.True(vm.IsCollectionSelected);

        vm.OnSelectionChanged(r);
        Assert.False(vm.IsCollectionSelected);
        Assert.Contains(nameof(CollectionsViewModel.IsCollectionSelected), raised);
    }
}
