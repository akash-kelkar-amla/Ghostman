using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>Folders are synced items next to requests (ADR 0021).</summary>
public class FolderSyncTests
{
    static Collection Shared()
    {
        return new Collection { Name = "shared", SharedId = "col1" };
    }

    static string[] Names(IEnumerable<object> items) => items.Select(i => i is Folder f ? f.Name + "/" : ((RequestDef)i).Name).ToArray();

    // Alice has folder "Auth" holding "login", plus a root request; bob has pulled it.
    static async Task<(FakeServer server, Collection alice, Collection bob)> Synced()
    {
        var server = new FakeServer();
        var alice = Shared();
        var auth = alice.AddFolder("Auth");
        alice.Requests.Add(new RequestDef { Name = "login", Url = "http://x/login", FolderId = auth.Id });
        alice.Requests.Add(new RequestDef { Name = "ping", Url = "http://x/ping" });
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        return (server, alice, bob);
    }

    [Fact]
    public async Task A_folder_and_the_requests_in_it_reach_a_teammate_with_the_structure_intact()
    {
        var (_, _, bob) = await Synced();
        FolderTree.Rebuild(bob);

        Assert.Equal(["Auth/", "ping"], Names(bob.Children));
        Assert.Equal(["login"], Names(bob.Folders[0].Children));
    }

    [Fact]
    public async Task Renaming_a_folder_is_one_change_and_leaves_the_requests_in_it_alone()
    {
        var (server, alice, bob) = await Synced();
        var login = alice.Requests.Single(r => r.Name == "login");
        var loginRevision = login.Revision;

        alice.Folders[0].Name = "Authentication";
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        Assert.Equal("Authentication", bob.Folders[0].Name);
        Assert.Equal(loginRevision, login.Revision);                       // not pushed again
        Assert.Equal(bob.Folders[0].Id, bob.Requests.Single(r => r.Name == "login").FolderId);
    }

    [Fact]
    public async Task Moving_a_request_into_a_folder_and_a_folder_into_a_folder_syncs()
    {
        var (server, alice, bob) = await Synced();
        var sub = alice.AddFolder("Sub", alice.Folders[0]);
        alice.MoveRequest(alice.Requests.Single(r => r.Name == "ping"), sub);

        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        FolderTree.Rebuild(bob);

        Assert.Equal(["Auth/"], Names(bob.Children));
        var auth = bob.Folders.Single(f => f.Name == "Auth");
        Assert.Equal(["Sub/", "login"], Names(auth.Children));
        Assert.Equal(["ping"], Names(bob.Folders.Single(f => f.Name == "Sub").Children));
    }

    [Fact]
    public async Task Deleting_a_folder_with_its_contents_removes_all_of_it_for_the_teammate()
    {
        var (server, alice, bob) = await Synced();

        alice.RemoveFolderTree(alice.Folders[0]);
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        Assert.Empty(bob.Folders);
        Assert.Equal(["ping"], bob.Requests.Select(r => r.Name));
        Assert.Empty(alice.PendingDeletes);
    }

    [Fact]
    public async Task A_request_a_teammate_adds_to_a_folder_I_deleted_is_kept_and_shows_at_the_root()
    {
        var (server, alice, bob) = await Synced();
        var late = new RequestDef { Name = "late", Url = "http://x/late", FolderId = bob.Folders[0].Id };
        bob.Requests.Add(late);
        await CollectionSync.SyncAsync(bob, server);

        alice.RemoveFolderTree(alice.Folders[0]);
        await CollectionSync.SyncAsync(alice, server);   // pulls bob's "late" first, then deletes the folder
        await CollectionSync.SyncAsync(bob, server);
        FolderTree.Rebuild(bob);

        Assert.Empty(bob.Folders);
        Assert.Contains("late", Names(bob.Children));    // not lost: shown at the root
    }

    [Fact]
    public async Task Both_renaming_a_folder_is_a_conflict_that_can_be_resolved_either_way()
    {
        var (server, alice, bob) = await Synced();
        bob.Folders[0].Name = "Bob's name";
        await CollectionSync.SyncAsync(bob, server);
        alice.Folders[0].Name = "Alice's name";

        var conflict = Assert.Single(await CollectionSync.SyncAsync(alice, server));
        Assert.IsType<Folder>(conflict.Local);
        Assert.Equal("Bob's name", conflict.Remote.Folder!.Name);

        CollectionSync.KeepMine(alice, conflict);
        Assert.Empty(await CollectionSync.SyncAsync(alice, server));
        await CollectionSync.SyncAsync(bob, server);
        Assert.Equal("Alice's name", bob.Folders[0].Name);
    }

    [Fact]
    public async Task Taking_theirs_for_a_folder_conflict_renames_it_back_in_place()
    {
        var (server, alice, bob) = await Synced();
        var mine = alice.Folders[0];
        bob.Folders[0].Name = "Bob's name";
        await CollectionSync.SyncAsync(bob, server);
        mine.Name = "Alice's name";
        var conflict = Assert.Single(await CollectionSync.SyncAsync(alice, server));

        CollectionSync.TakeTheirs(alice, conflict);

        Assert.Same(mine, Assert.Single(alice.Folders));
        Assert.Equal("Bob's name", mine.Name);
        Assert.Empty(await CollectionSync.SyncAsync(alice, server));
    }

    [Fact]
    public async Task Expanding_a_folder_is_never_sent_to_teammates()
    {
        var (server, alice, bob) = await Synced();

        alice.Folders[0].IsExpanded = true;
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        Assert.False(bob.Folders[0].IsExpanded);
        Assert.Equal(alice.Folders[0].SyncedHash, alice.Folders[0].ContentHash());   // and it never made the folder "dirty"
    }

    [Fact]
    public async Task Two_people_moving_folders_into_each_other_does_not_break_the_tree()
    {
        var server = new FakeServer();
        var alice = Shared();
        var a = alice.AddFolder("A");
        var b = alice.AddFolder("B");
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        alice.MoveFolder(a, b);                                              // A into B
        bob.MoveFolder(bob.Folders.Single(f => f.Name == "B"), bob.Folders.Single(f => f.Name == "A")); // B into A
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);                         // conflicts on the folders; nothing is lost
        await CollectionSync.SyncAsync(alice, server);

        foreach (var c in new[] { alice, bob })
        {
            FolderTree.Rebuild(c);   // must terminate
            Assert.Equal(2, c.Folders.Count);
        }
    }

    // ---- server ----

    static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");

    [Fact]
    public async Task The_server_stores_and_returns_folders_and_refuses_an_item_that_is_both_request_and_folder()
    {
        var s = new SharedStore();
        var id = await s.Create(Alice, "API");
        var folder = new Folder { Name = "Auth" };

        var ok = await s.Push(Alice, id, [new ItemChange(folder.Id, 0, null, folder)]);
        var pulled = Assert.Single((await s.Pull(Alice, id, 0)).Items);

        Assert.Single(ok.Accepted);
        Assert.Equal("Auth", pulled.Folder!.Name);
        Assert.Null(pulled.Request);

        var request = new RequestDef();
        await Assert.ThrowsAsync<InvalidInputException>(() => s.Push(Alice, id, [new ItemChange(request.Id, 0, request, new Folder { Id = request.Id })]));
        await Assert.ThrowsAsync<InvalidInputException>(() => s.Push(Alice, id, [new ItemChange("other-id", 0, null, folder)]));
    }

    [Fact]
    public async Task A_deleted_folder_leaves_a_tombstone_like_a_request_does()
    {
        var s = new SharedStore();
        var id = await s.Create(Alice, "API");
        var folder = new Folder { Name = "Auth" };
        var first = await s.Push(Alice, id, [new ItemChange(folder.Id, 0, null, folder)]);

        await s.Push(Alice, id, [new ItemChange(folder.Id, first.Accepted[0].Revision, null)]);

        var item = Assert.Single((await s.Pull(Alice, id, first.Revision)).Items);
        Assert.Null(item.Folder);
        Assert.Null(item.Request);
    }
}
