using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Ghostman.ViewModels;
using Microsoft.AspNetCore.Builder;

namespace Ghostman.Tests;

/// <summary>One account on several devices with personal sync on: what is deleted in the app on one goes away on the others too.</summary>
public class PersonalSyncDeleteTests : IAsyncLifetime
{
    WebApplication app = null!;

    public async Task InitializeAsync() =>
        app = await TestServer.Start(new SharedStore(), syncState: new SyncState { PersonalSyncEnabled = true });

    public async Task DisposeAsync() => await app.DisposeAsync();

    sealed record Device(AppData Data, MainViewModel Vm)
    {
        public async Task Sync()
        {
            await Idle();
            await Vm.Sharing.SyncAsync();
        }
        public async Task Resolve(bool keepMine)
        {
            var resolution = Vm.Sharing.ConflictResolution;
            foreach (var c in resolution.Conflicts.ToList())
            {
                (keepMine ? resolution.KeepMineCommand : resolution.TakeTheirsCommand).Execute(c);
                await Idle(); // keeping mine starts a sync of its own
            }
        }
        async Task Idle()
        {
            for (var i = 0; i < 3000 && Vm.Sharing.IsSyncing; i++) await Task.Delay(10);
            Assert.False(Vm.Sharing.IsSyncing);
        }
        public Collection Collection(string name) => Data.Collections.Single(c => c.Name == name);
        public async Task Delete(object item)
        {
            Vm.Collections.OnSelectionChanged(item);
            await Vm.Collections.DeleteCommand.ExecuteAsync(null);
        }
    }

    Device NewDevice(AppData? data = null)
    {
        data ??= new AppData();
        return new(data, new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), app.Sharing("oid-ann|ann@x.com"), new FakeSignIn("ann@x.com")));
    }

    /// <summary>"API" (folder "F" with "inside", inner folder "G" with "deep", and "loose"), "Other", two environments and a global, on both devices.</summary>
    async Task<(Device A, Device B)> TwoDevices()
    {
        var data = new AppData();
        var api = new Collection { Name = "API" };
        var f = api.AddFolder("F");
        var g = api.AddFolder("G", f);
        api.Requests.Add(new RequestDef { Name = "inside", Url = "http://x/inside", FolderId = f.Id });
        api.Requests.Add(new RequestDef { Name = "deep", Url = "http://x/deep", FolderId = g.Id });
        api.Requests.Add(new RequestDef { Name = "loose", Url = "http://x/loose" });
        data.Collections.Add(api);
        data.Collections.Add(new Collection { Name = "Other" });
        data.Envs.Add(new EnvironmentSet { Name = "Dev" });
        data.Envs.Add(new EnvironmentSet { Name = "Prod" });
        data.Globals.Add(new Variable { Key = "g", Value = "1", Initial = "1" });
        var a = NewDevice(data);
        await a.Sync();
        var b = NewDevice();
        await b.Sync();
        Assert.Equal(["API", "Other"], Names(b));
        Assert.Equal(["deep", "inside", "loose"], Requests(b, "API"));
        return (a, b);
    }

    static IEnumerable<string> Names(Device d) => d.Data.Collections.Select(c => c.Name).Order();
    static IEnumerable<string> Requests(Device d, string collection) => d.Collection(collection).Requests.Select(r => r.Name).Order();

    static async Task SyncBoth(Device a, Device b)
    {
        await a.Sync();
        await b.Sync();
        Assert.Empty(a.Vm.Sharing.ConflictResolution.Conflicts);
        Assert.Empty(b.Vm.Sharing.ConflictResolution.Conflicts);
    }

    [Fact]
    public async Task A_deleted_request_goes_away_on_the_other_device()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API").Requests.Single(r => r.Name == "loose"));
        await SyncBoth(a, b);

        Assert.Equal(["deep", "inside"], Requests(b, "API"));
    }

    [Fact]
    public async Task A_deleted_folder_goes_away_with_everything_in_it()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API").Folders.Single(f => f.Name == "F"));
        await SyncBoth(a, b);

        Assert.Empty(b.Collection("API").Folders);
        Assert.Equal(["loose"], Requests(b, "API"));
    }

    [Fact]
    public async Task A_deleted_collection_goes_away_and_leaves_nothing_behind_for_a_new_device()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API"));
        await SyncBoth(a, b);
        var c = NewDevice();
        await c.Sync();

        Assert.Equal(["Other"], Names(b));
        Assert.Equal(["Other"], Names(c));
        Assert.Empty(c.Collection("Other").Requests); // an orphan would be put in the first collection
        Assert.Empty(c.Collection("Other").Folders);
    }

    [Fact]
    public async Task A_request_deleted_before_its_collection_is_deleted_too()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API").Requests.Single(r => r.Name == "loose"));
        await a.Delete(a.Collection("API"));
        await SyncBoth(a, b);
        var c = NewDevice();
        await c.Sync();

        Assert.Empty(c.Collection("Other").Requests);
    }

    [Fact]
    public async Task A_deleted_environment_goes_away_on_the_other_device()
    {
        var (a, b) = await TwoDevices();

        await a.Vm.Environments.DeleteCommand.ExecuteAsync(a.Data.Envs.Single(e => e.Name == "Dev"));
        await SyncBoth(a, b);

        Assert.Equal("Prod", Assert.Single(b.Data.Envs).Name);
    }

    [Fact]
    public async Task Clearing_the_globals_clears_them_on_the_other_device_and_new_ones_still_sync()
    {
        var (a, b) = await TwoDevices();
        Assert.Single(b.Data.Globals);

        a.Data.Globals.Clear();
        await SyncBoth(a, b);
        Assert.Empty(b.Data.Globals);

        b.Data.Globals.Add(new Variable { Key = "h", Value = "2", Initial = "2" });
        await SyncBoth(b, a);
        Assert.Equal("h", Assert.Single(a.Data.Globals).Key);
    }

    [Fact]
    public async Task A_request_moved_to_another_collection_is_in_that_one_only()
    {
        var (a, b) = await TwoDevices();

        Assert.True(a.Vm.Collections.TryDrop(a.Collection("API").Requests.Single(r => r.Name == "loose"), a.Collection("Other")));
        await SyncBoth(a, b);

        Assert.Equal(["deep", "inside"], Requests(b, "API"));
        Assert.Equal(["loose"], Requests(b, "Other"));
    }

    [Fact]
    public async Task An_item_the_server_has_unacknowledged_is_deleted_there_after_the_conflict_is_kept()
    {
        var (a, b) = await TwoDevices();
        var env = a.Data.Envs.Single(e => e.Name == "Dev");
        env.Revision = ISyncItem.Unacknowledged;

        await a.Vm.Environments.DeleteCommand.ExecuteAsync(env);
        await a.Sync();
        Assert.Single(a.Vm.Sharing.ConflictResolution.Conflicts);
        await a.Resolve(keepMine: true);
        await a.Sync();
        await b.Sync();

        Assert.Equal("Prod", Assert.Single(b.Data.Envs).Name);
    }

    [Fact]
    public async Task A_delete_that_came_from_the_other_device_is_not_queued_again()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API"));
        await SyncBoth(a, b);

        Assert.Empty(a.Data.PendingDeletes);
        Assert.Empty(b.Data.PendingDeletes);
    }

    [Fact]
    public async Task Something_never_uploaded_is_deleted_without_telling_the_server()
    {
        var (a, _) = await TwoDevices();
        var fresh = new Collection { Name = "Fresh", Requests = { new RequestDef { Name = "r" } } };
        a.Data.Collections.Add(fresh);

        await a.Delete(fresh);

        Assert.Empty(a.Data.PendingDeletes);
    }

    [Fact]
    public async Task A_collection_deleted_elsewhere_stays_while_it_holds_unsynced_edits()
    {
        var (a, b) = await TwoDevices();
        b.Collection("API").Requests.Single(r => r.Name == "loose").Url = "http://x/edited";

        await a.Delete(a.Collection("API"));
        await a.Sync();
        await b.Sync();

        Assert.Equal("http://x/edited", Assert.Single(b.Collection("API").Requests).Url);
        Assert.Equal(2, b.Vm.Sharing.ConflictResolution.Conflicts.Count); // the collection and the request: edited here, deleted there

        await b.Resolve(keepMine: true);
        await SyncBoth(b, a);
        Assert.Equal("http://x/edited", Assert.Single(a.Collection("API").Requests).Url);
    }

    [Fact]
    public async Task Taking_theirs_for_a_collection_deleted_elsewhere_removes_it()
    {
        var (a, b) = await TwoDevices();
        b.Collection("API").Requests.Single(r => r.Name == "loose").Url = "http://x/edited";
        await a.Delete(a.Collection("API"));
        await a.Sync();
        await b.Sync();

        await b.Resolve(keepMine: false);
        await SyncBoth(a, b);

        Assert.Equal(["Other"], Names(b));
    }

    [Fact]
    public async Task Replacing_with_the_cloud_copy_deletes_nothing_there()
    {
        var (_, b) = await TwoDevices();
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Local only", Requests = { new RequestDef { Name = "r" } } });
        var c = NewDevice(data);
        c.Vm.Sharing.AskFirstSyncAction = () => Task.FromResult(FirstSyncAction.ReplaceWithCloud);

        await SyncBoth(c, b);

        Assert.Equal(["API", "Other"], Names(c));
        Assert.Equal(["API", "Other"], Names(b));
        Assert.Empty(c.Data.PendingDeletes);
    }

    [Fact]
    public async Task Deleting_every_collection_reaches_the_other_device_and_so_do_deletes_made_without_one()
    {
        var (a, b) = await TwoDevices();

        await a.Delete(a.Collection("API"));
        await a.Delete(a.Collection("Other"));
        await SyncBoth(a, b);
        Assert.Empty(b.Data.Collections);

        await a.Vm.Environments.DeleteCommand.ExecuteAsync(a.Data.Envs.Single(e => e.Name == "Dev"));
        await SyncBoth(a, b);
        Assert.Equal("Prod", Assert.Single(b.Data.Envs).Name);
    }

    [Fact]
    public async Task A_device_that_lost_its_data_deletes_nothing_and_gets_it_all_back()
    {
        var (_, b) = await TwoDevices();
        var lost = NewDevice(); // what a missing or quarantined data.json starts as

        await SyncBoth(lost, b);

        Assert.Equal(["API", "Other"], Names(lost));
        Assert.Equal(["API", "Other"], Names(b));
        Assert.Equal(2, b.Data.Envs.Count);
    }

    [Fact]
    public async Task Deleting_in_a_shared_collection_stays_out_of_personal_sync()
    {
        var (a, _) = await TwoDevices();
        var api = a.Collection("API");
        api.Share("shared-id");
        var r = api.Requests[0];
        r.Revision = 7;

        await a.Delete(r);

        Assert.Equal(new DeletedRequest(r.Id, 7), Assert.Single(api.PendingDeletes));
        Assert.Empty(a.Data.PendingDeletes);
    }
}
