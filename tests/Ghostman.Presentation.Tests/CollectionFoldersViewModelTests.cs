using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>Folders in the collections tree: commands, move targets, filter and the Save dialog (ADR 0021).</summary>
public class CollectionFoldersViewModelTests
{
    static CollectionsViewModel Vm(params Collection[] items) => new(new ObservableCollection<Collection>(items));

    static Collection Col(string name) => new() { Name = name };

    static RequestDef Req(string name, Folder? in_ = null) => new() { Name = name, Url = "http://x/" + name, FolderId = in_?.Id };

    static string[] Names(IEnumerable<object> items) => items.Select(i => i is Folder f ? f.Name + "/" : ((RequestDef)i).Name).ToArray();

    // ---- new folder ----

    [Fact]
    public void New_folder_goes_into_the_selected_collection_or_folder_and_opens_its_parent()
    {
        var c = Col("API");
        var vm = Vm(c);
        vm.AskFolderName = () => Task.FromResult<string?>("  Auth ");
        vm.OnSelectionChanged(c);

        vm.NewFolderCommand.Execute(null);
        var auth = Assert.Single(c.Folders);
        vm.AskFolderName = () => Task.FromResult<string?>("Tokens");
        vm.OnSelectionChanged(auth);
        vm.NewFolderCommand.Execute(null);

        Assert.Equal("Auth", auth.Name);
        Assert.Equal(auth.Id, c.Folders.Single(f => f.Name == "Tokens").ParentId);
        Assert.True(auth.IsExpanded);
        Assert.True(c.IsExpanded);
        Assert.Equal(["Auth/"], Names(c.Children));
        Assert.Equal(["Tokens/"], Names(auth.Children));
    }

    [Fact]
    public void New_folder_with_a_cancelled_or_blank_name_or_a_request_selected_does_nothing()
    {
        var r = Req("r");
        var c = Col("API");
        c.Requests.Add(r);
        var vm = Vm(c);

        vm.OnSelectionChanged(c);
        vm.AskFolderName = () => Task.FromResult<string?>(null);
        vm.NewFolderCommand.Execute(null);
        vm.AskFolderName = () => Task.FromResult<string?>("   ");
        vm.NewFolderCommand.Execute(null);
        vm.AskFolderName = () => Task.FromResult<string?>("X");
        vm.OnSelectionChanged(r);
        vm.NewFolderCommand.Execute(null);

        Assert.Empty(c.Folders);
        Assert.False(vm.CanCreateFolder);
    }

    [Fact]
    public void A_new_folder_gets_a_unique_name_among_its_siblings()
    {
        var c = Col("API");
        var vm = Vm(c);
        vm.AskFolderName = () => Task.FromResult<string?>("Auth");
        vm.OnSelectionChanged(c);

        vm.NewFolderCommand.Execute(null);
        vm.NewFolderCommand.Execute(null);

        Assert.Equal(["Auth", "Auth (2)"], c.Folders.Select(f => f.Name));
    }

    // ---- rename, duplicate, delete ----

    [Fact]
    public void Rename_changes_a_folder_and_ignores_blank_or_unchanged_names()
    {
        var c = Col("API");
        var f = c.AddFolder("Old");
        var vm = Vm(c);
        vm.OnSelectionChanged(f);

        vm.AskRename = _ => Task.FromResult<string?>("  New ");
        vm.RenameCommand.Execute(null);
        Assert.Equal("New", f.Name);

        vm.AskRename = _ => Task.FromResult<string?>("New");
        vm.RenameCommand.Execute(null);
        vm.AskRename = _ => Task.FromResult<string?>("");
        vm.RenameCommand.Execute(null);
        Assert.Equal("New", f.Name);
    }

    [Fact]
    public void Duplicate_copies_a_folder_with_its_contents_next_to_it_under_a_unique_name()
    {
        var c = Col("API");
        var f = c.AddFolder("Auth");
        c.Requests.Add(Req("login", f));
        var vm = Vm(c);
        vm.OnSelectionChanged(f);

        vm.DuplicateCommand.Execute(null);
        vm.DuplicateCommand.Execute(null);

        Assert.Equal(["Auth", "Auth (copy)", "Auth (copy) (2)"], c.Folders.Select(x => x.Name).Take(3));
        Assert.Equal(3, c.Requests.Count);
        Assert.Equal(3, c.Requests.Select(r => r.FolderId).Distinct().Count());
    }

    [Fact]
    public void Deleting_a_folder_with_contents_asks_first_and_declining_keeps_everything()
    {
        var c = Col("API");
        var f = c.AddFolder("Auth");
        c.AddFolder("Sub", f);
        c.Requests.Add(Req("login", f));
        var vm = Vm(c);
        vm.OnSelectionChanged(f);
        (Folder, int)? asked = null;
        vm.ConfirmDeleteFolder = (folder, count) => { asked = (folder, count); return Task.FromResult(false); };

        vm.DeleteCommand.Execute(null);

        Assert.Equal((f, 2), asked);                    // the subfolder and the request
        Assert.Equal(2, c.Folders.Count);
        Assert.Single(c.Requests);

        vm.ConfirmDeleteFolder = (_, _) => Task.FromResult(true);
        vm.DeleteCommand.Execute(null);

        Assert.Empty(c.Folders);
        Assert.Empty(c.Requests);
        Assert.Empty(c.Children);
    }

    [Fact]
    public void Deleting_an_empty_folder_does_not_ask()
    {
        var c = Col("API");
        var f = c.AddFolder("Empty");
        var vm = Vm(c);
        vm.OnSelectionChanged(f);
        vm.ConfirmDeleteFolder = (_, _) => throw new InvalidOperationException("must not ask");

        vm.DeleteCommand.Execute(null);

        Assert.Empty(c.Folders);
    }

    [Fact]
    public void Deleting_a_request_asks_first_and_declining_keeps_it()
    {
        var r = Req("login");
        var c = Col("API");
        c.Requests.Add(r);
        var vm = Vm(c);
        vm.OnSelectionChanged(r);
        RequestDef? asked = null;
        vm.ConfirmDeleteRequest = req => { asked = req; return Task.FromResult(false); };

        vm.DeleteCommand.Execute(null);

        Assert.Same(r, asked);
        Assert.Single(c.Requests);

        vm.ConfirmDeleteRequest = _ => Task.FromResult(true);
        vm.DeleteCommand.Execute(null);

        Assert.Empty(c.Requests);
    }

    // ---- move ----

    [Fact]
    public void Move_targets_for_a_request_are_every_root_and_folder_except_where_it_is()
    {
        var a = Col("A");
        var auth = a.AddFolder("Auth");
        var tokens = a.AddFolder("Tokens", auth);
        var b = Col("B");
        var other = b.AddFolder("Other");
        var r = Req("r", auth);
        a.Requests.Add(r);
        var vm = Vm(a, b);

        vm.OnSelectionChanged(r);

        Assert.Equal(["A", "A / Auth / Tokens", "B", "B / Other"], vm.MoveTargets.Select(t => t.Label));
        Assert.True(vm.CanMove);
    }

    [Fact]
    public void A_request_moves_into_a_folder_of_its_own_collection_and_the_folder_opens()
    {
        var c = Col("API");
        var f = c.AddFolder("Auth");
        var r = Req("r");
        c.Requests.Add(r);
        var vm = Vm(c);
        vm.OnSelectionChanged(r);

        vm.MoveCommand.Execute(vm.MoveTargets.Single(t => t.Folder == f));

        Assert.Equal(f.Id, r.FolderId);
        Assert.True(f.IsExpanded);
        Assert.Equal(["Auth/"], Names(c.Children));
        Assert.Equal(["r"], Names(f.Children));
        Assert.Same(f, vm.CurrentFolder);
    }

    [Fact]
    public void A_request_moving_to_another_collection_takes_a_new_identity_and_the_chosen_folder()
    {
        var a = Col("A");
        var oldFolder = a.AddFolder("Old");
        var r = Req("r", oldFolder);
        a.Requests.Add(r);
        var b = Col("B");
        var target = b.AddFolder("Target");
        var vm = Vm(a, b);
        var oldId = r.Id;
        vm.OnSelectionChanged(r);

        vm.MoveCommand.Execute(vm.MoveTargets.Single(t => t.Folder == target));

        Assert.Empty(a.Requests);
        Assert.Same(r, b.Requests.Single());
        Assert.Equal(target.Id, r.FolderId);
        Assert.NotEqual(oldId, r.Id);
    }

    [Fact]
    public void A_request_moving_to_another_collection_root_leaves_its_old_folder_behind()
    {
        var a = Col("A");
        var f = a.AddFolder("F");
        var r = Req("r", f);
        a.Requests.Add(r);
        var b = Col("B");
        var vm = Vm(a, b);
        vm.OnSelectionChanged(r);

        vm.MoveCommand.Execute(vm.MoveTargets.Single(t => t.Collection == b && t.Folder == null));

        Assert.Null(r.FolderId);
        FolderTree.Rebuild(b);
        Assert.Equal(["r"], Names(b.Children));
    }

    [Fact]
    public void Folder_move_targets_stay_in_its_collection_and_exclude_itself_what_is_inside_and_where_it_is()
    {
        var c = Col("API");
        var a = c.AddFolder("A");
        var inside = c.AddFolder("Inside", a);
        var other = c.AddFolder("Other");
        var elsewhere = Col("Elsewhere");
        var vm = Vm(c, elsewhere);
        vm.OnSelectionChanged(a);

        // A is at the root, so: not the root, not itself, not Inside; Other is fine.
        Assert.Equal(["API / Other"], vm.MoveTargets.Select(t => t.Label));

        vm.MoveCommand.Execute(vm.MoveTargets.Single());
        Assert.Equal(other.Id, a.ParentId);
        // Now A sits in Other: it can go back to the root, but not into Other again, itself, or Inside.
        Assert.Equal(new[] { "API" }, vm.MoveTargets.Select(t => t.Label));
    }

    [Fact]
    public void A_folder_can_go_back_to_the_root()
    {
        var c = Col("API");
        var a = c.AddFolder("A");
        var b = c.AddFolder("B", a);
        var vm = Vm(c);
        vm.OnSelectionChanged(b);

        vm.MoveCommand.Execute(vm.MoveTargets.Single(t => t.Folder == null));

        Assert.Null(b.ParentId);
        FolderTree.Rebuild(c);
        Assert.Equal(["A/", "B/"], Names(c.Children));
    }

    [Fact]
    public void Moving_a_folder_into_itself_or_a_descendant_is_refused_even_when_asked_directly()
    {
        var c = Col("API");
        var a = c.AddFolder("A");
        var b = c.AddFolder("B", a);
        var vm = Vm(c);
        vm.OnSelectionChanged(a);

        vm.MoveCommand.Execute(new MoveTarget(c, b, "x"));
        vm.MoveCommand.Execute(new MoveTarget(c, a, "y"));

        Assert.Null(a.ParentId);
    }

    [Fact]
    public void A_folder_cannot_be_moved_to_another_collection_yet()
    {
        var a = Col("A");
        var f = a.AddFolder("F");
        var b = Col("B");
        var vm = Vm(a, b);
        vm.OnSelectionChanged(f);

        vm.MoveCommand.Execute(new MoveTarget(b, null, "B"));

        Assert.Same(f, Assert.Single(a.Folders));
        Assert.Empty(b.Folders);
    }

    // ---- the tree follows the data ----


    [Fact]
    public void Importing_a_postman_file_with_folders_shows_them_in_the_tree()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ghostman-folders-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """
            {"info":{"name":"Shop"},"item":[
              {"name":"Auth","item":[{"name":"Login","request":{"method":"POST","url":"http://x/login"}},{"name":"Tokens","item":[]}]},
              {"name":"Ping","request":{"method":"GET","url":"http://x/ping"}}]}
            """);
        try
        {
            var vm = Vm();
            vm.AskImportPath = () => Task.FromResult<string?>(file);

            vm.ImportCommand.Execute(null);

            var shop = Assert.Single(vm.Items);
            Assert.Equal(["Auth/", "Ping"], Names(shop.Children));
            var auth = shop.Folders.Single(f => f.Name == "Auth");
            Assert.Equal(["Tokens/", "Login"], Names(auth.Children));
            Assert.Contains("2 requests", vm.Notice);
        }
        finally { File.Delete(file); }
    }
    [Fact]
    public void Changing_a_requests_folder_from_anywhere_updates_the_tree()
    {
        var c = Col("API");
        var f = c.AddFolder("F");
        var r = Req("r");
        c.Requests.Add(r);
        var vm = Vm(c);
        Assert.Equal(["F/", "r"], Names(c.Children));

        r.FolderId = f.Id;                     // what a sync pull does
        Assert.Equal(["F/"], Names(c.Children));
        Assert.Equal(["r"], Names(f.Children));

        f.ParentId = "gone";                   // parent deleted by a teammate: shown at the root
        Assert.Equal(["F/"], Names(c.Children));
    }

    [Fact]
    public void Collections_added_later_or_loaded_from_a_file_get_their_tree()
    {
        var loaded = Col("Loaded");
        var f = loaded.AddFolder("F");
        loaded.Requests.Add(Req("r", f));
        var vm = Vm(loaded);
        var imported = Col("Imported");
        imported.AddFolder("Auth");

        vm.Items.Add(imported);

        Assert.Equal(["F/"], Names(loaded.Children));
        Assert.Equal(["Auth/"], Names(imported.Children));
    }

    [Fact]
    public void Filtering_shows_only_matching_requests_and_their_folders_and_clearing_restores_all()
    {
        var c = Col("API");
        var auth = c.AddFolder("Auth");
        var empty = c.AddFolder("Empty");
        c.Requests.Add(Req("login", auth));
        c.Requests.Add(Req("ping"));
        var vm = Vm(c);

        vm.Filter = "login";
        Assert.Equal(["Auth/"], Names(c.Children));
        Assert.Equal(["login"], Names(auth.Children));
        Assert.Equal(1, vm.MatchCount);

        vm.Filter = "";
        Assert.Equal(["Auth/", "Empty/", "ping"], Names(c.Children));
        Assert.Equal(["login"], Names(auth.Children));
        Assert.Empty(empty.Children);
    }

    [Fact]
    public void Commands_still_reach_requests_in_folders_that_the_filter_hides()
    {
        var c = Col("API");
        var f = c.AddFolder("F");
        var hidden = Req("hidden", f);
        c.Requests.Add(hidden);
        var vm = Vm(c);
        vm.Filter = "zzz";

        vm.OnSelectionChanged(hidden);
        vm.DuplicateCommand.Execute(null);

        Assert.Equal(2, c.Requests.Count);
        Assert.True(vm.IsStored(hidden));
    }

    [Fact]
    public void Sorting_by_name_orders_folders_too_and_by_method_leaves_them_alone()
    {
        var c = Col("API");
        c.AddFolder("b");
        c.AddFolder("A");
        c.AddFolder("c");
        var vm = Vm(c);
        vm.OnSelectionChanged(c);

        vm.SortCommand.Execute(RequestSort.NameAscending);
        Assert.Equal(["A", "b", "c"], c.Folders.Select(f => f.Name));
        vm.SortCommand.Execute(RequestSort.NameDescending);
        Assert.Equal(["c", "b", "A"], c.Folders.Select(f => f.Name));
        vm.SortCommand.Execute(RequestSort.Method);
        Assert.Equal(["c", "b", "A"], c.Folders.Select(f => f.Name));
        Assert.Equal(["c/", "b/", "A/"], Names(c.Children));
    }

    [Fact]
    public void Selecting_a_folder_makes_it_and_its_collection_current_and_selecting_a_request_makes_its_folder_current()
    {
        var c = Col("API");
        var f = c.AddFolder("F");
        var r = Req("r", f);
        c.Requests.Add(r);
        var vm = Vm(c);

        vm.OnSelectionChanged(f);
        Assert.Equal((c, f), (vm.Current, vm.CurrentFolder));
        Assert.True(vm.IsFolderSelected);

        vm.OnSelectionChanged(c);
        Assert.Null(vm.CurrentFolder);

        vm.OnSelectionChanged(r);
        Assert.Same(f, vm.CurrentFolder);
        Assert.True(vm.IsRequestSelected);
    }

    // ---- saving ----

    [Fact]
    public void The_save_dialog_offers_the_root_and_every_folder_of_the_chosen_collection_and_preselects_the_current_one()
    {
        var a = Col("A");
        var auth = a.AddFolder("Auth");
        var tokens = a.AddFolder("Tokens", auth);
        var b = Col("B");
        b.AddFolder("Other");

        var dialog = new SaveRequestViewModel([a, b], a, "name", tokens);

        Assert.Equal(["(collection root)", "Auth", "Auth / Tokens"], dialog.FolderChoices.Select(c => c.Label));
        Assert.Same(tokens, dialog.SelectedFolder!.Folder);
        Assert.Same(tokens, dialog.TargetFolder);

        dialog.SelectedCollection = b;
        Assert.Equal(["(collection root)", "Other"], dialog.FolderChoices.Select(c => c.Label));
        Assert.Null(dialog.TargetFolder);                        // back to the root of the other collection
    }

    [Fact]
    public void A_new_collection_has_no_folder_to_pick()
    {
        var a = Col("A");
        var f = a.AddFolder("F");
        var dialog = new SaveRequestViewModel([a], a, "name", f);

        dialog.NewCollectionName = "Fresh";

        Assert.False(dialog.CanPickFolder);
        Assert.Null(dialog.TargetFolder);
    }

    [Fact]
    public void Folder_choices_and_move_targets_are_named_by_their_label_for_screen_readers()
    {
        var c = Col("API");
        var f = c.AddFolder("Auth");

        Assert.Equal("Auth", new FolderChoice(f, "Auth").ToString());
        Assert.Equal("API / Auth", new MoveTarget(c, f, "API / Auth").ToString());
    }

    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    static MainViewModel CreateMain(AppData data) => new(new MemoryStore(data), new RequestExecutor(new HttpClient()));

    [Fact]
    public void Save_as_puts_the_request_in_the_selected_folder_and_a_later_save_keeps_it_there_even_if_it_was_moved_meanwhile()
    {
        var data = new AppData();
        var c = Col("API");
        var f = c.AddFolder("Auth");
        var other = c.AddFolder("Other");
        data.Collections.Add(c);
        var vm = CreateMain(data);
        vm.AskSaveTarget = d => { d.Name = "login"; return Task.FromResult(true); };
        vm.Collections.OnSelectionChanged(f);          // the folder is selected: Save defaults to it
        vm.Editor.Url = "http://x/login";

        vm.SaveAsCommand.Execute(null);

        var stored = Assert.Single(c.Requests);
        Assert.Equal(f.Id, stored.FolderId);

        c.MoveRequest(stored, other);                  // a teammate (or the user) moves it while the tab is open
        vm.Editor.Url = "http://x/login2";
        vm.SaveCommand.Execute(null);

        Assert.Equal("http://x/login2", stored.Url);
        Assert.Equal(other.Id, stored.FolderId);       // Save does not drag it back
    }
}
