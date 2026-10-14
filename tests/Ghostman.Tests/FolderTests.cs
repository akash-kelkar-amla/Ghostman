using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

public class FolderTests
{
    static RequestDef Req(string name, Folder? in_ = null) => new() { Name = name, Url = "http://x/" + name, FolderId = in_?.Id };

    static Collection Col(params object[] parts)
    {
        var c = new Collection { Name = "API" };
        foreach (var p in parts)
        {
            if (p is Folder f) c.Folders.Add(f);
            else if (p is RequestDef r) c.Requests.Add(r);
        }
        return c;
    }

    static Folder Fold(string name, Folder? parent = null) => new() { Name = name, ParentId = parent?.Id };

    static string[] Names(IEnumerable<object> items) => items.Select(i => i is Folder f ? f.Name + "/" : ((RequestDef)i).Name).ToArray();

    // ---- layout and derived tree ----

    [Fact]
    public void Tree_lists_folders_first_then_requests_at_every_level()
    {
        var auth = Fold("Auth");
        var tokens = Fold("Tokens", auth);
        var c = Col(Req("ping"), auth, tokens, Req("login", auth), Req("refresh", tokens));

        FolderTree.Rebuild(c);

        Assert.Equal(["Auth/", "ping"], Names(c.Children));
        Assert.Equal(["Tokens/", "login"], Names(auth.Children));
        Assert.Equal(["refresh"], Names(tokens.Children));
    }

    [Fact]
    public void A_request_or_folder_whose_parent_is_gone_shows_at_the_root()
    {
        var lost = new Folder { Name = "Lost", ParentId = "deleted-folder" };
        var orphan = new RequestDef { Name = "orphan", FolderId = "deleted-folder" };
        var c = Col(lost, orphan, Req("plain"));

        FolderTree.Rebuild(c);

        Assert.Equal(["Lost/", "orphan", "plain"], Names(c.Children));
    }

    [Fact]
    public void A_parent_cycle_is_cut_by_showing_its_folders_at_the_root_and_nothing_loops()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        a.ParentId = b.Id;                 // a teammate moved A into B while B was moved into A
        var below = Fold("Below", a);      // hangs off the cycle
        var c = Col(a, b, below, Req("r", a));

        FolderTree.Rebuild(c);

        Assert.Equal(["A/", "B/"], Names(c.Children));
        Assert.Equal(["Below/", "r"], Names(a.Children));
        Assert.Empty(b.Children);
        Assert.Equal(["A", "Below"], FolderTree.SelfAndDescendants(c, a).Select(x => x.Name)); // B is a root of its own now
    }

    [Fact]
    public void A_folder_that_is_its_own_parent_shows_at_the_root()
    {
        var f = Fold("Self");
        f.ParentId = f.Id;
        var c = Col(f);

        FolderTree.Rebuild(c);

        Assert.Equal(["Self/"], Names(c.Children));
    }

    [Fact]
    public void Rebuilding_an_unchanged_tree_raises_no_changes_and_a_move_changes_only_what_moved()
    {
        var f = Fold("F");
        var r1 = Req("one");
        var r2 = Req("two");
        var c = Col(f, r1, r2);
        FolderTree.Rebuild(c);
        var events = 0;
        c.Children.CollectionChanged += (_, _) => events++;

        FolderTree.Rebuild(c);
        Assert.Equal(0, events);

        r1.FolderId = f.Id;
        FolderTree.Rebuild(c);
        Assert.Equal(["F/", "two"], Names(c.Children));
        Assert.Equal(["one"], Names(f.Children));
        Assert.Same(f, c.Children[0]);   // same instances: a tree view keeps their containers
    }

    [Fact]
    public void Filtering_shows_matching_requests_and_only_the_folders_that_contain_one()
    {
        var auth = Fold("Auth");
        var empty = Fold("Empty");
        var c = Col(auth, empty, Req("login", auth), Req("logout", auth), Req("ping"));

        FolderTree.Rebuild(c, r => r.Name == "logout");

        Assert.Equal(["Auth/"], Names(c.Children));
        Assert.Equal(["logout"], Names(auth.Children));

        FolderTree.Rebuild(c);
        Assert.Equal(["Auth/", "Empty/", "ping"], Names(c.Children));
    }

    [Fact]
    public void PathOf_joins_the_names_from_the_top()
    {
        var a = Fold("Auth");
        var t = Fold("Tokens", a);
        var c = Col(a, t);

        Assert.Equal("Auth", FolderTree.PathOf(c, a));
        Assert.Equal("Auth / Tokens", FolderTree.PathOf(c, t));
    }

    // ---- operations ----

    [Fact]
    public void AddFolder_puts_it_in_the_given_parent_or_the_root()
    {
        var c = Col();
        var a = c.AddFolder("A");
        var b = c.AddFolder("B", a);

        Assert.Null(a.ParentId);
        Assert.Equal(a.Id, b.ParentId);
        Assert.Equal(2, c.Folders.Count);
    }

    [Fact]
    public void A_folder_cannot_move_into_itself_or_into_something_inside_it_but_can_move_elsewhere_and_to_the_root()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        var other = Fold("Other");
        var c = Col(a, b, other);

        Assert.False(c.MoveFolder(a, a));
        Assert.False(c.MoveFolder(a, b));
        Assert.Null(a.ParentId);

        Assert.True(c.MoveFolder(a, other));
        Assert.Equal(other.Id, a.ParentId);
        Assert.True(c.MoveFolder(a, null));
        Assert.Null(a.ParentId);
    }

    [Fact]
    public void A_request_moves_between_folders_and_to_the_root()
    {
        var f = Fold("F");
        var r = Req("r");
        var c = Col(f, r);

        Assert.True(c.MoveRequest(r, f));
        Assert.Equal(f.Id, r.FolderId);
        Assert.True(c.MoveRequest(r, null));
        Assert.Null(r.FolderId);
        Assert.False(c.MoveRequest(r, Fold("not in this collection")));
    }

    [Fact]
    public void Deleting_a_folder_deletes_everything_inside_it_and_nothing_else()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        var keep = Fold("Keep");
        var c = Col(a, b, keep, Req("in-a", a), Req("in-b", b), Req("in-keep", keep), Req("root"));

        c.RemoveFolderTree(a);

        Assert.Equal(["Keep"], c.Folders.Select(f => f.Name));
        Assert.Equal(["in-keep", "root"], c.Requests.Select(r => r.Name));
    }

    [Fact]
    public void Deleting_a_synced_folder_tree_remembers_each_deletion_for_the_server()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        var synced = Req("synced", b);
        var unsynced = Req("unsynced", b);
        (a.Revision, b.Revision, synced.Revision) = (3, 4, 5);
        var c = Col(a, b, synced, unsynced);
        c.SharedId = "s";

        c.RemoveFolderTree(a);

        Assert.Equal(new[] { a.Id, b.Id, synced.Id }.Order(), c.PendingDeletes.Select(d => d.Id).Order());
    }

    [Fact]
    public void Duplicating_a_folder_copies_its_whole_subtree_with_new_ids_and_leaves_the_original_alone()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        var c = Col(a, b, Req("in-a", a), Req("in-b", b), Req("outside"));
        var ids = c.Folders.Select(f => f.Id).Concat(c.Requests.Select(r => r.Id)).ToHashSet();

        var copy = c.DuplicateFolder(a, "A (copy)");
        FolderTree.Rebuild(c);

        Assert.Equal("A (copy)", copy.Name);
        Assert.Equal(a.ParentId, copy.ParentId);
        Assert.Equal(4, c.Folders.Count);
        Assert.Equal(5, c.Requests.Count);                                   // 3 + the 2 copies
        Assert.DoesNotContain(copy.Id, ids);
        var copiedB = Assert.Single(c.Folders, f => f.Name == "B" && f.ParentId == copy.Id);
        Assert.Equal(["B/", "in-a"], Names(copy.Children));
        Assert.Equal(["in-b"], Names(copiedB.Children));
        Assert.Equal(["B/", "in-a"], Names(a.Children));                      // original untouched
        Assert.All(c.Requests.Where(r => r.FolderId == copy.Id || r.FolderId == copiedB.Id), r => Assert.DoesNotContain(r.Id, ids));
    }

    [Fact]
    public void Duplicating_a_collection_keeps_the_folder_structure_under_new_ids_and_is_not_shared()
    {
        var a = Fold("A");
        var b = Fold("B", a);
        var c = Col(a, b, Req("in-b", b), Req("root"));
        c.SharedId = "s";
        a.Revision = 2;

        var copy = c.Duplicate();
        FolderTree.Rebuild(copy);

        Assert.Null(copy.SharedId);
        Assert.Equal(["A/", "root"], Names(copy.Children));
        var ca = copy.Folders.Single(f => f.Name == "A");
        var cb = copy.Folders.Single(f => f.Name == "B");
        Assert.Equal(ca.Id, cb.ParentId);
        Assert.NotEqual(a.Id, ca.Id);
        Assert.Equal(0, ca.Revision);
        Assert.Equal(cb.Id, copy.Requests.Single(r => r.Name == "in-b").FolderId);
        Assert.Equal(b.Id, c.Requests.Single(r => r.Name == "in-b").FolderId);   // the original is untouched
    }

    [Fact]
    public void Unsharing_resets_folder_sync_state_too()
    {
        var f = Fold("F");
        (f.Revision, f.SyncedHash) = (4, "h");
        var c = Col(f);
        c.SharedId = "s";

        c.Unshare();

        Assert.Equal((0L, ""), (f.Revision, f.SyncedHash));
    }

    // ---- saving ----

    [Fact]
    public void Folders_and_request_folder_ids_survive_a_json_round_trip_and_the_derived_children_are_not_saved()
    {
        var f = Fold("F");
        f.IsExpanded = true;
        var c = Col(f, Req("r", f));
        FolderTree.Rebuild(c);

        var json = JsonSerializer.Serialize(c);
        var back = JsonSerializer.Deserialize<Collection>(json)!;

        Assert.DoesNotContain("Children", json);
        Assert.Equal("F", Assert.Single(back.Folders).Name);
        Assert.True(back.Folders[0].IsExpanded);
        Assert.Equal(f.Id, back.Requests[0].FolderId);
    }

    [Fact]
    public void Data_saved_before_folders_existed_loads_with_everything_at_the_root()
    {
        var back = JsonSerializer.Deserialize<Collection>("""{"Name":"Old","Requests":[{"Name":"r","Method":"GET","Url":"http://x"}]}""")!;
        FolderTree.Rebuild(back);

        Assert.Empty(back.Folders);
        Assert.Null(back.Requests[0].FolderId);
        Assert.Equal(["r"], Names(back.Children));
    }

    [Fact]
    public void Expanding_a_folder_is_local_and_does_not_change_what_is_shared()
    {
        var f = Fold("F");
        var before = f.ContentHash();

        f.IsExpanded = true;

        Assert.Equal(before, f.ContentHash());
    }

    // ---- Postman ----

    [Fact]
    public void Export_writes_folders_as_nested_items_and_import_restores_them_including_empty_ones()
    {
        var auth = Fold("Auth");
        var tokens = Fold("Tokens", auth);
        var empty = Fold("Empty");
        var c = Col(auth, tokens, empty, Req("ping"), Req("login", auth), Req("refresh", tokens));

        var json = PostmanExporter.Export(c);
        var back = PostmanImporter.Import(json).Collection;
        FolderTree.Rebuild(back);

        using var doc = JsonDocument.Parse(json);
        var top = doc.RootElement.GetProperty("item").EnumerateArray().ToList();
        Assert.Equal(["Auth", "Empty", "ping"], top.Select(i => i.GetProperty("name").GetString()));
        Assert.True(top[0].TryGetProperty("item", out _));
        Assert.False(top[2].TryGetProperty("item", out _));

        Assert.Equal(["Auth/", "Empty/", "ping"], Names(back.Children));
        var backAuth = back.Folders.Single(f => f.Name == "Auth");
        Assert.Equal(["Tokens/", "login"], Names(backAuth.Children));
        Assert.Equal(["refresh"], Names(back.Folders.Single(f => f.Name == "Tokens").Children));
        Assert.Empty(back.Folders.Single(f => f.Name == "Empty").Children);
    }

    [Fact]
    public void Export_puts_a_request_with_a_missing_folder_at_the_root()
    {
        var c = Col(new RequestDef { Name = "orphan", Url = "http://x", FolderId = "gone" });

        var back = PostmanImporter.Import(PostmanExporter.Export(c)).Collection;

        Assert.Empty(back.Folders);
        Assert.Equal("orphan", Assert.Single(back.Requests).Name);
    }
}
