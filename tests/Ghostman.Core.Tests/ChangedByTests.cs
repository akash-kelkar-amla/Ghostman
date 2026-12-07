using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>The "changed by a teammate" marker (#65): set by a pull, local only, never pushed or hashed.</summary>
public class ChangedByTests : IAsyncLifetime
{
    static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");
    static readonly User Bob = new(TestAuth.Issuer, "oid-bob", "bob@x.com");

    readonly ISharedStore store = new SharedStore();
    string id = "";
    Collection alices = null!, bobs = null!;

    public async Task InitializeAsync()
    {
        id = await store.Create(Alice, "API");
        await store.Invite(Alice, id, Bob.Email);
        await store.Accept(Bob, id);
        alices = new() { SharedId = id };
        bobs = new() { SharedId = id };
    }

    public Task DisposeAsync() => Task.CompletedTask;

    Task Sync(Collection c, User as_) => CollectionSync.SyncAsync(c, new StoreClient(() => store, as_));

    [Fact]
    public async Task A_teammates_change_is_marked_with_who_made_it_but_the_first_pull_and_own_changes_are_not()
    {
        alices.Requests.Add(new RequestDef { Name = "login", Url = "http://x/1" });
        await Sync(alices, Alice);
        await Sync(bobs, Bob); // bob's first pull: the collection's content, not a change

        Assert.Null(Assert.Single(bobs.Requests).ChangedBy);

        bobs.Requests[0].Url = "http://x/2";
        await Sync(bobs, Bob);
        await Sync(alices, Alice);
        bobs.Requests.Add(new RequestDef { Name = "new" });
        await Sync(bobs, Bob);
        await Sync(alices, Alice);

        Assert.Equal("bob@x.com", alices.Requests.Single(r => r.Name == "login").ChangedBy);
        Assert.Equal("bob@x.com", alices.Requests.Single(r => r.Name == "new").ChangedBy); // added by a teammate
        Assert.All(bobs.Requests, r => Assert.Null(r.ChangedBy));
    }

    [Fact]
    public async Task A_folder_change_is_marked_too()
    {
        alices.Folders.Add(new Folder { Name = "auth" });
        await Sync(alices, Alice);
        await Sync(bobs, Bob);

        bobs.Folders[0].PreRequestScript = "gm.environment.set('x', 1)";
        await Sync(bobs, Bob);
        await Sync(alices, Alice);

        Assert.Equal("bob@x.com", Assert.Single(alices.Folders).ChangedBy);
    }

    [Fact]
    public async Task The_marker_is_local_it_is_neither_pushed_nor_part_of_the_content()
    {
        alices.Requests.Add(new RequestDef { Name = "login", Url = "http://x/1" });
        await Sync(alices, Alice);
        var revision = (await store.Pull(Alice, id, 0)).Revision;
        var request = alices.Requests[0];

        request.ChangedBy = "bob@x.com";
        await Sync(alices, Alice);

        Assert.Equal(request.SyncedHash, request.ContentHash());
        Assert.Equal(revision, (await store.Pull(Alice, id, 0)).Revision); // nothing was pushed
        Assert.Null(request.Clone().ChangedBy);                     // nor copied into tabs or duplicates
    }
}
