using System.Collections.ObjectModel;
using System.Windows.Data;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsFilterTests
{
    static Collection Col(string name, params string[] requestNames)
    {
        var c = new Collection { Name = name };
        foreach (var n in requestNames) c.Requests.Add(new RequestDef { Name = n, Url = "http://x/" + n });
        return c;
    }

    static CollectionsViewModel Vm(params Collection[] items) => new(new ObservableCollection<Collection>(items));

    // What the tree shows: the collections view it binds to, and each collection's derived children.
    static string[] VisibleCollections(CollectionsViewModel vm) =>
        CollectionViewSource.GetDefaultView(vm.Items).Cast<Collection>().Select(c => c.Name).ToArray();

    static string[] VisibleRequests(Collection c) => Flatten(c.Children).Select(r => r.Name).ToArray();

    static IEnumerable<RequestDef> Flatten(IEnumerable<object> nodes) =>
        nodes.SelectMany(n => n is Folder f ? Flatten(f.Children) : n is RequestDef r ? [r] : []);

    static (CollectionsViewModel vm, Collection users, Collection orders) Sample()
    {
        var users = Col("Users", "login", "logout", "create user");
        var orders = Col("Orders", "list orders", "Login audit");
        return (Vm(users, orders), users, orders);
    }

    [Fact]
    public void No_filter_shows_everything()
    {
        var (vm, users, orders) = Sample();

        Assert.Equal(["Users", "Orders"], VisibleCollections(vm));
        Assert.Equal(3, VisibleRequests(users).Length);
        Assert.False(vm.IsFiltering);
        Assert.Equal(5, vm.MatchCount);
    }

    [Fact]
    public void Filter_matches_request_names_case_insensitively_and_hides_collections_without_matches()
    {
        var (vm, users, orders) = Sample();

        vm.Filter = "LOGIN";

        Assert.Equal(["login"], VisibleRequests(users));
        Assert.Equal(["Login audit"], VisibleRequests(orders));
        Assert.Equal(["Users", "Orders"], VisibleCollections(vm));
        Assert.True(vm.IsFiltering);
        Assert.Equal(2, vm.MatchCount);
    }

    [Fact]
    public void A_filter_with_matches_in_only_one_collection_hides_the_other()
    {
        var (vm, users, orders) = Sample();

        vm.Filter = "orders";

        Assert.Equal(["Orders"], VisibleCollections(vm));
        Assert.Equal(["list orders"], VisibleRequests(orders));
    }

    [Fact]
    public void A_collection_name_alone_does_not_match_requests()
    {
        var (vm, _, _) = Sample();

        vm.Filter = "Users";                 // the collection's name; no request name contains "users"

        Assert.Empty(VisibleCollections(vm));
        Assert.Equal(0, vm.MatchCount);
    }

    [Fact]
    public void Whitespace_around_the_text_is_ignored_and_whitespace_only_is_no_filter()
    {
        var (vm, users, _) = Sample();

        vm.Filter = "  logout ";
        Assert.Equal(["logout"], VisibleRequests(users));

        vm.Filter = "   ";
        Assert.False(vm.IsFiltering);
        Assert.Equal(3, VisibleRequests(users).Length);
    }

    [Fact]
    public void No_match_shows_no_collections_and_zero_count()
    {
        var (vm, _, _) = Sample();

        vm.Filter = "zzz";

        Assert.Empty(VisibleCollections(vm));
        Assert.Equal(0, vm.MatchCount);
    }

    [Fact]
    public void Clearing_restores_everything_and_the_underlying_lists_were_never_changed()
    {
        var (vm, users, orders) = Sample();
        vm.Filter = "login";

        vm.ClearFilterCommand.Execute(null);

        Assert.Equal("", vm.Filter);
        Assert.Equal(3, VisibleRequests(users).Length);
        Assert.Equal(["Users", "Orders"], VisibleCollections(vm));
        Assert.Equal(3, users.Requests.Count);
        Assert.Equal(2, orders.Requests.Count);
    }

    [Fact]
    public void Renaming_a_request_through_the_menu_while_filtering_updates_what_is_shown()
    {
        var (vm, users, orders) = Sample();
        vm.Filter = "login";

        vm.OnSelectionChanged(users.Requests.Single(r => r.Name == "logout"));
        vm.AskRename = _ => "login again";                           // now matches
        vm.RenameCommand.Execute(null);
        Assert.Equal(["login", "login again"], VisibleRequests(users));

        vm.OnSelectionChanged(users.Requests[0]);
        vm.AskRename = _ => "sign in";                               // no longer matches
        vm.RenameCommand.Execute(null);
        Assert.Equal(["login again"], VisibleRequests(users));

        vm.OnSelectionChanged(orders.Requests[1]);
        vm.AskRename = _ => "audit";                                 // last match in Orders: the collection drops out
        vm.RenameCommand.Execute(null);
        Assert.Equal(["Users"], VisibleCollections(vm));
    }

    [Fact]
    public void A_request_added_or_collection_added_while_filtering_is_filtered_too()
    {
        var (vm, users, _) = Sample();
        vm.Filter = "login";

        users.Requests.Add(new RequestDef { Name = "relogin" });
        users.Requests.Add(new RequestDef { Name = "unrelated" });
        var fresh = vm.Create("Fresh");
        fresh.Requests.Add(new RequestDef { Name = "login fresh" });
        fresh.Requests.Add(new RequestDef { Name = "other" });

        Assert.Equal(["login", "relogin"], VisibleRequests(users));
        Assert.Equal(["login fresh"], VisibleRequests(fresh));
        Assert.Equal(4, vm.MatchCount);
    }

    [Fact]
    public void A_collection_with_no_matches_appears_once_a_matching_request_is_added()
    {
        var (vm, _, _) = Sample();
        vm.Filter = "zzz";
        var empty = vm.Create("Empty");
        Assert.DoesNotContain("Empty", VisibleCollections(vm));

        empty.Requests.Add(new RequestDef { Name = "zzz request" });

        Assert.Contains("Empty", VisibleCollections(vm));
    }

    [Fact]
    public void Commands_still_see_hidden_requests()
    {
        var (vm, users, _) = Sample();
        vm.Filter = "zzz";                                           // hides every request
        var hidden = users.Requests[0];
        vm.OnSelectionChanged(users);

        vm.SortCommand.Execute(RequestSort.NameDescending);
        vm.OnSelectionChanged(hidden);
        vm.DuplicateCommand.Execute(null);

        Assert.Equal(4, users.Requests.Count);
        Assert.True(vm.IsStored(hidden));
    }

    [Fact]
    public void Filter_changes_are_announced()
    {
        var (vm, _, _) = Sample();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Filter = "log";

        Assert.Contains(nameof(CollectionsViewModel.IsFiltering), raised);
        Assert.Contains(nameof(CollectionsViewModel.MatchCount), raised);
    }
}
