using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Server;
using Ghostman.ViewModels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;

namespace Ghostman.Tests;

class FakeSignIn(string? account = null) : ISignIn
{
    public string? Account { get; set; } = account;
    public Task SignInAsync() { Account ??= "someone@x.com"; Subject ??= SubjectOnSignIn; return Task.CompletedTask; }
    public Task<string> TokenAsync() => Account == null ? throw new NotSignedInException() : Task.FromResult("");
    public string Issuer => "https://login.example/";
    public string? Subject { get; set; }
    /// <summary>The subject the issuer names at the next sign-in.</summary>
    public string? SubjectOnSignIn { get; set; } = "auth0|1";
    public List<string> Remembered { get; } = new();
    /// <summary>Writes the subject to the session file, so a later "process" can read who was signed in there.</summary>
    public void Remember(string sessionPath, IDeviceKeyStore keys)
    {
        Remembered.Add(sessionPath);
        File.WriteAllText(sessionPath, Subject);
    }
    public void SignOut() => (Account, Subject) = (null, null);
    public bool Revoked { get; private set; }
    public Task SignOutAsync() { Revoked = true; SignOut(); return Task.CompletedTask; }
}

class MemStore(AppData data) : IAppDataStore
{
    public AppData Load() => data;
    public void Save(AppData d) { }
}

/// <summary>Two people, each with their own collection list and SharingViewModel, talking to one real in-process server.</summary>
public class SharingViewModelTests : IAsyncLifetime
{
    WebApplication app = null!;

    public async Task InitializeAsync()
    {
        app = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(limits: new(100_000, 1_000_000, 10_000_000)), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await app.StartAsync();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    HttpSharingClient Client(string name) =>
        new(new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, () => Task.FromResult($"oid-{name}|{name}@x.com"));

    class Person
    {
        public required ObservableCollection<Collection> Items { get; init; }
        public required SharingViewModel Vm { get; init; }
        public Collection Shared => Items.Single(c => c.IsShared);
    }

    Person Someone(string name, params Collection[] items)
    {
        var list = new ObservableCollection<Collection>(items);
        return new Person { Items = list, Vm = new(list, Client(name), new FakeSignIn($"{name}@x.com")) };
    }
    static Collection Local(string name, params string[] urls)
    {
        var c = new Collection { Name = name };
        foreach (var u in urls) c.Requests.Add(new RequestDef { Name = u, Url = u });
        return c;
    }

    static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "condition not reached in time");
    }

    // Alice shares "API" (one request) and invites bob; both have synced once.
    async Task<(Person alice, Person bob)> Collaborating()
    {
        var alice = Someone("alice", Local("API", "http://x/1"));
        alice.Vm.Open(alice.Items[0]);
        alice.Vm.ShareCommand.Execute(null);
        await Eventually(() => alice.Items[0].IsShared && alice.Items[0].Requests[0].Revision > 0);
        alice.Vm.NewInvite = "bob@x.com";
        alice.Vm.InviteCommand.Execute(null);
        await Eventually(() => alice.Vm.Members.Count == 2);

        var bob = Someone("bob");
        await bob.Vm.SyncAsync();
        await bob.Vm.AcceptCommand.ExecuteAsync(Assert.Single(bob.Vm.Invitations)); // accepting syncs
        return (alice, bob);
    }

    [Fact]
    public async Task An_invite_waits_for_an_answer_and_nothing_of_the_collection_arrives_before_it()
    {
        var alice = Someone("alice", Local("API", "http://x/1"));
        alice.Vm.Open(alice.Items[0]);
        alice.Vm.ShareCommand.Execute(null);
        await Eventually(() => alice.Items[0].IsShared && alice.Items[0].Requests[0].Revision > 0);
        alice.Vm.NewInvite = "bob@x.com";
        alice.Vm.InviteCommand.Execute(null);
        await Eventually(() => alice.Vm.Members.Count == 2);
        var bob = Someone("bob");

        await bob.Vm.SyncAsync();

        Assert.Empty(bob.Items);
        var invite = Assert.Single(bob.Vm.Invitations);
        Assert.Equal(("API", "alice@x.com"), (invite.Name, invite.InvitedBy));
        Assert.Equal("invited", alice.Vm.Members.Single(m => m.Email == "bob@x.com").Role);

        await bob.Vm.DeclineCommand.ExecuteAsync(invite);
        await bob.Vm.SyncAsync();

        Assert.Empty(bob.Vm.Invitations);
        Assert.Empty(bob.Items);
    }

    [Fact]
    public async Task A_teammates_change_marks_the_open_tab_until_dismissed()
    {
        var (alice, bob) = await Collaborating();
        var tab = new RequestTabViewModel((_, _) => Task.CompletedTask, _ => { }, alice.Shared.Requests[0], alice.Shared.Requests[0]);

        bob.Shared.Requests[0].Url = "http://x/evil";
        await bob.Vm.SyncAsync();
        await alice.Vm.SyncAsync();

        Assert.Equal("bob@x.com", tab.ChangedBy);
        tab.DismissChangeCommand.Execute(null);
        Assert.Null(tab.ChangedBy);
        Assert.Null(alice.Shared.Requests[0].ChangedBy); // the tree mark goes too
    }

    [Fact]
    public async Task A_collection_the_server_refuses_as_too_large_does_not_stop_the_others_from_syncing()
    {
        var alice = Someone("alice", Local("Big"), Local("Small"));
        foreach (var c in alice.Items.ToList())
        {
            alice.Vm.Open(c);
            alice.Vm.ShareCommand.Execute(null);
            // Sharing ends with its own sync and then lists the members. Waiting for the members means that sync is over;
            // a sync still running would make the one below return at once and push nothing.
            await Eventually(() => c.IsShared && alice.Vm.Members.Count == 1);
        }
        alice.Items[0].Requests.Add(new RequestDef { Name = "Upload", Body = new string('a', 200_000) });
        var small = new RequestDef { Name = "Ping", Url = "http://x/ping" };
        alice.Items[1].Requests.Add(small);

        await alice.Vm.SyncAsync();

        Assert.True(small.Revision > 0);
        Assert.Contains("\"Upload\"", alice.Vm.Status);
        Assert.Equal(0, alice.Items[0].Requests[0].Revision);
    }

    [Fact]
    public async Task Share_then_invite_makes_the_collection_appear_for_the_invitee()
    {
        var (alice, bob) = await Collaborating();

        Assert.Equal("API", bob.Shared.Name);
        Assert.Equal("http://x/1", Assert.Single(bob.Shared.Requests).Url);
        Assert.True(alice.Vm.IsOwner);
        Assert.False(bob.Vm.IsOwner);
    }

    [Fact]
    public async Task A_saved_change_reaches_the_other_person_and_reports_the_updated_request()
    {
        var (alice, bob) = await Collaborating();
        var seen = new List<RequestDef>();
        alice.Vm.RequestsUpdated += seen.AddRange;

        bob.Shared.Requests[0].Url = "http://x/changed";
        await bob.Vm.SyncAsync();
        await alice.Vm.SyncAsync();

        Assert.Equal("http://x/changed", alice.Shared.Requests[0].Url);
        Assert.Contains(alice.Shared.Requests[0], seen);
        Assert.StartsWith("Synced", alice.Vm.Status);
    }

    [Fact]
    public async Task Both_editing_one_request_gives_a_conflict_and_Take_theirs_updates_in_place()
    {
        var (alice, bob) = await Collaborating();
        var mine = alice.Shared.Requests[0];
        bob.Shared.Requests[0].Url = "http://x/bob";
        await bob.Vm.SyncAsync();
        mine.Url = "http://x/alice";

        await alice.Vm.SyncAsync();

        var conflict = Assert.Single(alice.Vm.Conflicts);
        Assert.Contains("conflict", alice.Vm.Status);
        alice.Vm.TakeTheirsCommand.Execute(conflict);

        Assert.Empty(alice.Vm.Conflicts);
        Assert.Same(mine, Assert.Single(alice.Shared.Requests));
        Assert.Equal("http://x/bob", mine.Url);
    }

    [Fact]
    public async Task Keep_mine_wins_for_everyone_after_the_next_sync()
    {
        var (alice, bob) = await Collaborating();
        bob.Shared.Requests[0].Url = "http://x/bob";
        await bob.Vm.SyncAsync();
        alice.Shared.Requests[0].Url = "http://x/alice";
        await alice.Vm.SyncAsync();

        alice.Vm.KeepMineCommand.Execute(Assert.Single(alice.Vm.Conflicts));
        await Eventually(() => alice.Shared.Requests[0].SyncedHash == alice.Shared.Requests[0].ContentHash() && alice.Vm.Conflicts.Count == 0);
        await bob.Vm.SyncAsync();

        Assert.Equal("http://x/alice", bob.Shared.Requests[0].Url);
    }

    [Fact]
    public async Task Deleting_a_request_removes_it_for_the_other_person()
    {
        var (alice, bob) = await Collaborating();
        var collections = new CollectionsViewModel(alice.Items);
        collections.OnSelectionChanged(alice.Shared.Requests[0]);

        collections.DeleteCommand.Execute(null);
        await alice.Vm.SyncAsync();
        await bob.Vm.SyncAsync();

        Assert.Empty(bob.Shared.Requests);
    }

    [Fact]
    public async Task Owner_stopping_sharing_keeps_a_local_copy_and_the_invitee_can_disconnect_theirs()
    {
        var (alice, bob) = await Collaborating();

        alice.Vm.StopSharingCommand.Execute(null);
        await Eventually(() => !alice.Items[0].IsShared);
        await bob.Vm.SyncAsync();

        Assert.Single(alice.Items[0].Requests);
        Assert.Equal(0, alice.Items[0].Requests[0].Revision);
        Assert.True(bob.Items[0].IsShared); // not unlinked behind the user's back
        Assert.Contains("No access", bob.Vm.Status);
        bob.Vm.Open(bob.Items[0]);
        Assert.True(bob.Vm.HasLostAccess);
        bob.Vm.DisconnectCommand.Execute(null);
        Assert.False(bob.Items[0].IsShared);
        Assert.Single(bob.Items[0].Requests);
    }

    [Fact]
    public async Task Invitee_leaving_keeps_a_local_copy_and_drops_off_the_member_list()
    {
        var (alice, bob) = await Collaborating();
        bob.Vm.Open(bob.Shared);
        await Eventually(() => bob.Vm.Members.Count == 2);

        bob.Vm.LeaveCommand.Execute(null);
        await Eventually(() => !bob.Items[0].IsShared);
        await bob.Vm.SyncAsync();

        Assert.Single(bob.Items);
        Assert.Single(await Client("alice").MembersAsync(alice.Shared.SharedId!));
    }

    [Fact]
    public async Task Only_the_owner_sees_owner_actions()
    {
        var (alice, bob) = await Collaborating();
        bob.Vm.Open(bob.Shared);

        Assert.False(bob.Vm.InviteCommand.CanExecute(null));
        Assert.False(bob.Vm.StopSharingCommand.CanExecute(null));
        Assert.True(bob.Vm.LeaveCommand.CanExecute(null));
        Assert.True(alice.Vm.StopSharingCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_refused_invite_shows_the_servers_reason()
    {
        var (alice, _) = await Collaborating();
        alice.Vm.NewInvite = "nobody";

        alice.Vm.InviteCommand.Execute(null);
        await Eventually(() => alice.Vm.DialogMessage != "");

        Assert.Contains("valid email", alice.Vm.DialogMessage);
    }

    [Fact]
    public async Task Losing_access_keeps_the_link_and_the_data_and_syncing_resumes_when_access_returns()
    {
        var (alice, bob) = await Collaborating();
        alice.Vm.RemoveMemberCommand.Execute(new Member("bob@x.com", "editor"));
        await Eventually(() => alice.Vm.Members.Count == 1);
        bob.Shared.Requests[0].Url = "http://x/bob-offline";

        await bob.Vm.SyncAsync();

        Assert.True(bob.Items[0].IsShared);
        Assert.Contains("No access", bob.Vm.Status);
        Assert.Equal("http://x/bob-offline", bob.Shared.Requests[0].Url);   // untouched, not synced

        alice.Vm.NewInvite = "bob@x.com";
        alice.Vm.InviteCommand.Execute(null);
        await Eventually(() => alice.Vm.Members.Count == 2);
        await bob.Vm.SyncAsync();
        await bob.Vm.AcceptCommand.ExecuteAsync(Assert.Single(bob.Vm.Invitations));
        await bob.Vm.SyncAsync();
        await alice.Vm.SyncAsync();

        Assert.StartsWith("Synced", bob.Vm.Status);
        Assert.Equal("http://x/bob-offline", alice.Shared.Requests[0].Url);
    }

    // ---- no server involved ----

    [Fact]
    public async Task Not_signed_in_nothing_is_called_and_the_status_says_so()
    {
        var items = new ObservableCollection<Collection> { Local("API") };
        var vm = new SharingViewModel(items, new HttpSharingClient(new HttpClient { BaseAddress = new Uri("https://s.example/") }, () => throw new InvalidOperationException("must not be called")), new FakeSignIn());

        await vm.SyncAsync();

        Assert.Contains("Sign in", vm.Status);
    }

    [Fact]
    public async Task An_unreachable_server_shows_Offline_and_never_throws()
    {
        var items = new ObservableCollection<Collection> { Local("API") };
        var down = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1/") };
        var vm = new SharingViewModel(items, new HttpSharingClient(down, () => Task.FromResult("t")), new FakeSignIn("a@x.com"));

        await vm.SyncAsync();

        Assert.Contains("Offline", vm.Status);
    }

    [Fact]
    public async Task Kill_switch_active_shows_maintenance_status_and_preserves_local_data()
    {
        var col = Local("API");
        col.SharedId = "s1";
        col.Requests.Add(new RequestDef { Id = "r1", Name = "Ping", Url = "http://x/ping" });
        var items = new ObservableCollection<Collection> { col };

        var handler = new StubHandler(_ =>
        {
            var res = new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) { ReasonPhrase = "Service Unavailable" };
            res.Headers.Add("X-Ghostman-KillSwitch", "true");
            res.Content = new StringContent("Sync is temporarily disabled for maintenance.");
            return res;
        });
        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") }, () => Task.FromResult("t"));
        var vm = new SharingViewModel(items, client, new FakeSignIn("a@x.com"));

        await vm.SyncAsync();

        Assert.Equal("Sync temporarily paused for maintenance.", vm.Status);
        Assert.Single(col.Requests);
        col.Requests[0].Url = "http://x/edited-locally";
        Assert.Equal("http://x/edited-locally", col.Requests[0].Url);
    }

    [Fact]
    public async Task Client_outdated_shows_app_update_required_status_and_preserves_local_data()
    {
        var col = Local("API");
        col.SharedId = "s1";
        var items = new ObservableCollection<Collection> { col };

        var handler = new StubHandler(_ =>
        {
            var res = new HttpResponseMessage((System.Net.HttpStatusCode)426) { ReasonPhrase = "Upgrade Required" };
            res.Headers.Add("X-Ghostman-Upgrade-Required", "true");
            res.Content = new StringContent("App update required to sync.");
            return res;
        });
        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") }, () => Task.FromResult("t"));
        var vm = new SharingViewModel(items, client, new FakeSignIn("a@x.com"));

        await vm.SyncAsync();

        Assert.Equal("App update required to sync.", vm.Status);
        Assert.Single(items);
    }

    class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(respond(req));
    }

    [Fact]
    public void Without_configuration_sharing_is_off_and_the_dialog_explains()
    {
        var items = new ObservableCollection<Collection> { Local("API") };
        var vm = new SharingViewModel(items, null, null);
        var opened = 0;
        vm.DialogRequested += () => opened++;

        vm.Open(items[0]);

        Assert.False(vm.IsConfigured);
        Assert.Equal(1, opened);
        Assert.Contains("not set up", vm.DialogMessage);
        Assert.False(vm.ShareCommand.CanExecute(null));
    }

    [Fact]
    public void A_shared_collection_cannot_be_deleted_locally_but_a_plain_one_can()
    {
        var shared = Local("shared");
        shared.SharedId = "s1";
        var plain = Local("plain");
        var vm = new CollectionsViewModel(new() { shared, plain });

        vm.OnSelectionChanged(shared);
        vm.DeleteCommand.Execute(null);
        Assert.Contains(shared, vm.Items);
        Assert.Contains("shared", vm.Notice);

        vm.OnSelectionChanged(plain);
        vm.DeleteCommand.Execute(null);
        Assert.DoesNotContain(plain, vm.Items);
    }

    [Fact]
    public void Deleting_a_synced_request_is_remembered_for_the_server()
    {
        var c = Local("API", "http://x/1");
        c.SharedId = "s1";
        var r = c.Requests[0];
        r.Revision = 4;
        var vm = new CollectionsViewModel(new() { c });

        vm.OnSelectionChanged(r);
        vm.DeleteCommand.Execute(null);

        Assert.Equal(new DeletedRequest(r.Id, 4), Assert.Single(c.PendingDeletes));
    }

    [Fact]
    public void Moving_a_request_gives_it_a_new_identity_and_records_the_delete_in_the_old_collection()
    {
        var from = Local("A", "http://x/1");
        from.SharedId = "s1";
        var to = Local("B");
        var r = from.Requests[0];
        (r.Revision, r.SyncedHash) = (4, "h");
        var oldId = r.Id;
        var vm = new CollectionsViewModel(new() { from, to });

        vm.OnSelectionChanged(r);
        vm.MoveCommand.Execute(new MoveTarget(to, null, "to"));

        Assert.Same(r, Assert.Single(to.Requests));
        Assert.NotEqual(oldId, r.Id);
        Assert.Equal(0, r.Revision);
        Assert.Equal(oldId, Assert.Single(from.PendingDeletes).Id);
    }

    [Fact]
    public void Overwrite_updates_the_stored_request_in_place_and_keeps_its_identity_and_sync_state()
    {
        var c = Local("A", "http://x/1");
        var stored = c.Requests[0];
        (stored.Revision, stored.SyncedHash) = (7, "h");
        var vm = new CollectionsViewModel(new() { c });
        var edited = stored.Clone();
        edited.Url = "http://x/2";
        edited.Revision = 3; // the tab copied an older revision

        var result = vm.Overwrite(edited, stored);

        Assert.Same(stored, result);
        Assert.Equal("http://x/2", stored.Url);
        Assert.Equal(7, stored.Revision);
        Assert.Equal("h", stored.SyncedHash);
    }

    [Fact]
    public void Members_are_requested_before_the_modal_dialog_opens_so_it_is_not_blocked_behind_it()
    {
        var c = Local("API");
        c.SharedId = "s1";
        var vm = new SharingViewModel(new() { c }, new HttpSharingClient(new HttpClient { BaseAddress = new Uri("https://s.example/") }, () => throw new NotSignedInException()), new FakeSignIn());
        string? atOpen = null;
        vm.DialogRequested += () => atOpen = vm.DialogMessage; // a real ShowDialog would block here

        vm.Open(c);

        Assert.Contains("Sign in", atOpen);
    }

    [Fact]
    public void Neither_owner_nor_leave_actions_show_while_the_role_is_unknown()
    {
        var c = Local("API");
        c.SharedId = "s1";
        var vm = new SharingViewModel(new() { c }, new HttpSharingClient(new HttpClient { BaseAddress = new Uri("https://s.example/") }, () => throw new NotSignedInException()), new FakeSignIn());

        vm.Open(c);

        Assert.False(vm.IsOwner);
        Assert.False(vm.CanLeave);
        Assert.False(vm.LeaveCommand.CanExecute(null));
    }

    // ---- tabs ----

    [Fact]
    public async Task Open_tabs_follow_a_teammates_change_unless_they_have_unsaved_edits()
    {
        var (alice, bob) = await Collaborating();
        var data = new AppData();
        data.Collections.Add(alice.Items[0]);
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), Client("alice"), new FakeSignIn("alice@x.com"));
        var stored = data.Collections[0].Requests[0];
        vm.Collections.OnSelectionChanged(stored); // opens it in a tab
        var tab = vm.Tabs.Selected;
        Assert.Same(stored, tab.Origin);

        bob.Shared.Requests[0].Url = "http://x/bob1";
        await bob.Vm.SyncAsync();
        await vm.Sharing.SyncAsync();
        Assert.Equal("http://x/bob1", tab.Editor.Url);
        Assert.False(tab.IsDirty);

        tab.Editor.Url = "http://x/my-draft";
        bob.Shared.Requests[0].Url = "http://x/bob2";
        await bob.Vm.SyncAsync();
        await vm.Sharing.SyncAsync();
        Assert.Equal("http://x/my-draft", tab.Editor.Url);
        Assert.Equal("http://x/bob2", stored.Url);
    }


    // ---- stale tabs (a teammate saved the request after this tab took it) ----

    async Task<(MainViewModel vm, RequestTabViewModel tab, RequestDef stored, Person bob)> StaleTab(AppData? data = null)
    {
        var (alice, bob) = await Collaborating();
        data ??= new AppData();
        data.Collections.Add(alice.Items[0]);
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), Client("alice"), new FakeSignIn("alice@x.com"));
        var stored = data.Collections[0].Requests[0];
        vm.Collections.OnSelectionChanged(stored);
        var tab = vm.Tabs.Selected;
        tab.Editor.Url = "http://x/alice-draft";                    // alice edits for a while...
        bob.Shared.Requests[0].Url = "http://x/bob";                // ...bob saves meanwhile...
        await bob.Vm.SyncAsync();
        await vm.Sharing.SyncAsync();                               // ...and alice's poll pulls it into the stored request
        return (vm, tab, stored, bob);
    }

    [Fact]
    public async Task Saving_a_stale_tab_asks_first_and_declining_keeps_the_teammates_version()
    {
        var (vm, tab, stored, bob) = await StaleTab();
        var asked = 0;
        vm.ConfirmOverwriteNewer = _ => { asked++; return false; };
        Assert.True(tab.IsStale);

        vm.SaveCommand.Execute(null);

        Assert.Equal(1, asked);
        Assert.Equal("http://x/bob", stored.Url);
        Assert.Contains("Not saved", tab.Response.Notice);
        Assert.Equal("http://x/alice-draft", tab.Editor.Url);       // her draft is still there
        Assert.True(tab.IsDirty);
    }

    [Fact]
    public async Task Without_a_confirmation_handler_a_stale_tab_is_not_saved()
    {
        var (vm, _, stored, _) = await StaleTab();

        vm.SaveCommand.Execute(null);

        Assert.Equal("http://x/bob", stored.Url);
    }

    [Fact]
    public async Task Confirming_replaces_the_teammates_version_and_the_tab_is_no_longer_stale()
    {
        var (vm, tab, stored, bob) = await StaleTab();
        vm.ConfirmOverwriteNewer = _ => true;

        vm.SaveCommand.Execute(null);
        await Eventually(() => stored.SyncedHash == stored.ContentHash());
        await bob.Vm.SyncAsync();

        Assert.Equal("http://x/alice-draft", stored.Url);
        Assert.Equal("http://x/alice-draft", bob.Shared.Requests[0].Url);
        Assert.False(tab.IsStale);
    }

    // Closes the app and starts it again from data.json at `path` (`data`: what an in-memory app holds, written there first).
    MainViewModel Restart(MainViewModel vm, string path, AppData? data = null)
    {
        vm.Persist();
        var file = new JsonAppDataStore(path, TestKeys.Fixed);
        if (data != null) file.Save(data);
        return new MainViewModel(file, new RequestExecutor(new HttpClient()), Client("alice"), new FakeSignIn("alice@x.com"));
    }

    [Fact]
    public async Task A_stale_tab_restored_after_restarts_still_asks_before_saving()
    {
        var data = new AppData();
        var (vm, _, _, _) = await StaleTab(data);
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-{Guid.NewGuid():N}.json");
        try
        {
            var twice = Restart(Restart(vm, path, data), path);
            var asked = 0;
            twice.ConfirmOverwriteNewer = _ => { asked++; return false; };

            twice.SaveCommand.Execute(null);

            Assert.Equal(1, asked);
            Assert.Equal("http://x/alice-draft", twice.Editor.Url);
        }
        finally { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f); }
    }

    [Fact]
    public async Task Saving_your_own_edits_repeatedly_never_asks()
    {
        var (alice, _) = await Collaborating();
        var data = new AppData();
        data.Collections.Add(alice.Items[0]);
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), Client("alice"), new FakeSignIn("alice@x.com"));
        var stored = data.Collections[0].Requests[0];
        vm.Collections.OnSelectionChanged(stored);
        var asked = 0;
        vm.ConfirmOverwriteNewer = _ => { asked++; return true; };

        foreach (var url in new[] { "http://x/1", "http://x/2", "http://x/3" })
        {
            vm.Editor.Url = url;
            vm.SaveCommand.Execute(null);
            await Eventually(() => stored.SyncedHash == stored.ContentHash() && stored.Url == url);
        }

        Assert.Equal(0, asked);
        Assert.Equal("http://x/3", stored.Url);
    }
    [Fact]
    public async Task Saving_a_request_in_a_shared_collection_pushes_it_without_waiting_for_the_timer()
    {
        var (alice, bob) = await Collaborating();
        var data = new AppData();
        data.Collections.Add(alice.Items[0]);
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), Client("alice"), new FakeSignIn("alice@x.com"));
        vm.Collections.OnSelectionChanged(data.Collections[0].Requests[0]);
        vm.Editor.Url = "http://x/saved";

        vm.SaveCommand.Execute(null);
        await Eventually(() => data.Collections[0].Requests[0].SyncedHash == data.Collections[0].Requests[0].ContentHash());
        await bob.Vm.SyncAsync();

        Assert.Equal("http://x/saved", bob.Shared.Requests[0].Url);
    }
}
