using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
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
    public List<string> Backups { get; } = new();
    public string? Backup(string? reason = null)
    {
        var path = $"mem://backup-{reason ?? "manual"}-{Backups.Count}";
        Backups.Add(path);
        return path;
    }
}

/// <summary>Two people, each with their own collection list and SharingViewModel, talking to one real in-process server.</summary>
public class SharingViewModelTests : IAsyncLifetime
{
    WebApplication app = null!;

    public async Task InitializeAsync()
    {
        app = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(limits: new(100_000, 1_000_000, 10_000_000)), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: new SyncState { PersonalSyncEnabled = true });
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
        // Returns as soon as it holds; the 30 s budget is only for a machine busy with the full test run (5 s was not enough).
        for (var i = 0; i < 600 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "condition not reached in time");
    }

    // Alice shares "API" (one request) and invites bob; both have synced once. Both commands are awaited: started and left,
    // they refresh the same member list from two threads (the app has one UI thread) and it can end up with each member twice.
    async Task<(Person alice, Person bob)> Collaborating()
    {
        var alice = Someone("alice", Local("API", "http://x/1"));
        alice.Vm.Open(alice.Items[0]);
        await alice.Vm.Membership.ShareCommand.ExecuteAsync(null);
        await Eventually(() => alice.Items[0].IsShared && alice.Items[0].Requests[0].Revision > 0);
        alice.Vm.Membership.NewInvite = "bob@x.com";
        await alice.Vm.Membership.InviteCommand.ExecuteAsync(null);
        await Eventually(() => alice.Vm.Membership.Members.Count == 2);

        var bob = Someone("bob");
        await bob.Vm.SyncAsync();
        await bob.Vm.Membership.AcceptCommand.ExecuteAsync(Assert.Single(bob.Vm.Membership.Invitations)); // accepting syncs
        return (alice, bob);
    }

    [Fact]
    public async Task An_invite_waits_for_an_answer_and_nothing_of_the_collection_arrives_before_it()
    {
        var alice = Someone("alice", Local("API", "http://x/1"));
        alice.Vm.Open(alice.Items[0]);
        await alice.Vm.Membership.ShareCommand.ExecuteAsync(null);
        await Eventually(() => alice.Items[0].IsShared && alice.Items[0].Requests[0].Revision > 0);
        alice.Vm.Membership.NewInvite = "bob@x.com";
        await alice.Vm.Membership.InviteCommand.ExecuteAsync(null);
        await Eventually(() => alice.Vm.Membership.Members.Count == 2);
        var bob = Someone("bob");

        await bob.Vm.SyncAsync();

        Assert.Empty(bob.Items);
        var invite = Assert.Single(bob.Vm.Membership.Invitations);
        Assert.Equal(("API", "alice@x.com"), (invite.Name, invite.InvitedBy));
        Assert.Equal("invited", alice.Vm.Membership.Members.Single(m => m.Email == "bob@x.com").Role);

        await bob.Vm.Membership.DeclineCommand.ExecuteAsync(invite);
        await bob.Vm.SyncAsync();

        Assert.Empty(bob.Vm.Membership.Invitations);
        Assert.Empty(bob.Items);
    }

    [Fact]
    public async Task A_teammates_change_marks_the_open_tab_until_dismissed()
    {
        var (alice, bob) = await Collaborating();
        var tab = new RequestTabViewModel((_, _) => Task.CompletedTask, _ => Task.CompletedTask, alice.Shared.Requests[0], alice.Shared.Requests[0]);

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
            await alice.Vm.Membership.ShareCommand.ExecuteAsync(null);
            // Sharing ends with its own sync and then lists the members. Waiting for the members means that sync is over;
            // a sync still running would make the one below return at once and push nothing.
            await Eventually(() => c.IsShared && alice.Vm.Membership.Members.Count == 1);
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
        Assert.True(alice.Vm.Membership.IsOwner);
        Assert.False(bob.Vm.Membership.IsOwner);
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

        var conflict = Assert.Single(alice.Vm.ConflictResolution.Conflicts);
        Assert.Contains("conflict", alice.Vm.Status);
        alice.Vm.ConflictResolution.TakeTheirsCommand.Execute(conflict);

        Assert.Empty(alice.Vm.ConflictResolution.Conflicts);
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

        alice.Vm.ConflictResolution.KeepMineCommand.Execute(Assert.Single(alice.Vm.ConflictResolution.Conflicts));
        await Eventually(() => alice.Shared.Requests[0].SyncedHash == alice.Shared.Requests[0].ContentHash() && alice.Vm.ConflictResolution.Conflicts.Count == 0 && !alice.Vm.IsSyncing);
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

        alice.Vm.Membership.StopSharingCommand.Execute(null);
        await Eventually(() => !alice.Items[0].IsShared);
        await bob.Vm.SyncAsync();

        Assert.Single(alice.Items[0].Requests);
        Assert.Equal(0, alice.Items[0].Requests[0].Revision);
        Assert.True(bob.Items[0].IsShared); // not unlinked behind the user's back
        Assert.Contains("No access", bob.Vm.Status);
        bob.Vm.Open(bob.Items[0]);
        Assert.True(bob.Vm.Membership.HasLostAccess);
        bob.Vm.Membership.DisconnectCommand.Execute(null);
        Assert.False(bob.Items[0].IsShared);
        Assert.Single(bob.Items[0].Requests);
    }

    [Fact]
    public async Task Invitee_leaving_keeps_a_local_copy_and_drops_off_the_member_list()
    {
        var (alice, bob) = await Collaborating();
        bob.Vm.Open(bob.Shared);
        await Eventually(() => bob.Vm.Membership.Members.Count == 2);

        bob.Vm.Membership.LeaveCommand.Execute(null);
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

        Assert.False(bob.Vm.Membership.InviteCommand.CanExecute(null));
        Assert.False(bob.Vm.Membership.StopSharingCommand.CanExecute(null));
        Assert.True(bob.Vm.Membership.LeaveCommand.CanExecute(null));
        Assert.True(alice.Vm.Membership.StopSharingCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_refused_invite_shows_the_servers_reason()
    {
        var (alice, _) = await Collaborating();
        alice.Vm.Membership.NewInvite = "nobody";

        await alice.Vm.Membership.InviteCommand.ExecuteAsync(null);
        await Eventually(() => alice.Vm.Membership.DialogMessage != "");

        Assert.Contains("valid email", alice.Vm.Membership.DialogMessage);
    }

    [Fact]
    public async Task Losing_access_keeps_the_link_and_the_data_and_syncing_resumes_when_access_returns()
    {
        var (alice, bob) = await Collaborating();
        alice.Vm.Membership.RemoveMemberCommand.Execute(new Member("bob@x.com", "editor"));
        await Eventually(() => alice.Vm.Membership.Members.Count == 1);
        bob.Shared.Requests[0].Url = "http://x/bob-offline";

        await bob.Vm.SyncAsync();

        Assert.True(bob.Items[0].IsShared);
        Assert.Contains("No access", bob.Vm.Status);
        Assert.Equal("http://x/bob-offline", bob.Shared.Requests[0].Url);   // untouched, not synced

        alice.Vm.Membership.NewInvite = "bob@x.com";
        await alice.Vm.Membership.InviteCommand.ExecuteAsync(null);
        await Eventually(() => alice.Vm.Membership.Members.Count == 2);
        await bob.Vm.SyncAsync();
        await bob.Vm.Membership.AcceptCommand.ExecuteAsync(Assert.Single(bob.Vm.Membership.Invitations));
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
        Assert.Contains("not set up", vm.Membership.DialogMessage);
        Assert.False(vm.Membership.ShareCommand.CanExecute(null));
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
        vm.DialogRequested += () => atOpen = vm.Membership.DialogMessage; // a real ShowDialog would block here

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

        Assert.False(vm.Membership.IsOwner);
        Assert.False(vm.Membership.CanLeave);
        Assert.False(vm.Membership.LeaveCommand.CanExecute(null));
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
        vm.ConfirmOverwriteNewer = _ => { asked++; return Task.FromResult(false); };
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
        vm.ConfirmOverwriteNewer = _ => Task.FromResult(true);

        vm.SaveCommand.Execute(null);
        await Eventually(() => stored.SyncedHash == stored.ContentHash() && !vm.Sharing.IsSyncing);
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
            twice.ConfirmOverwriteNewer = _ => { asked++; return Task.FromResult(false); };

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
        vm.ConfirmOverwriteNewer = _ => { asked++; return Task.FromResult(true); };

        foreach (var url in new[] { "http://x/1", "http://x/2", "http://x/3" })
        {
            vm.Editor.Url = url;
            vm.SaveCommand.Execute(null);
            await Eventually(() => stored.SyncedHash == stored.ContentHash() && stored.Url == url && !vm.Sharing.IsSyncing); // a save during a sync waits for the next poll, and there is none here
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
        await Eventually(() => data.Collections[0].Requests[0].SyncedHash == data.Collections[0].Requests[0].ContentHash() && !vm.Sharing.IsSyncing);
        await bob.Vm.SyncAsync();

        Assert.Equal("http://x/saved", bob.Shared.Requests[0].Url);
    }

    [Fact]
    public async Task FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_MergeAndUpload()
    {
        var client = Client("first-sign-in-merge");
        var ws = await client.GetPersonalWorkspaceAsync();

        // Server already has a collection in personal workspace
        var colDef = new CollectionDef(Guid.NewGuid().ToString("N"), "Cloud API", "a0");
        await client.PushScopeAsync(ws.Id, new[] { new ItemChange(colDef.Id, 0, null, null, colDef) }, Guid.NewGuid().ToString("N"));

        // Local device has a local collection
        var data = new AppData();
        var localCol = new Collection { Name = "Local API" };
        data.Collections.Add(localCol);
        var store = new MemStore(data);

        var vm = new SharingViewModel(data, client, new FakeSignIn("user@x.com"), store);
        var asked = false;
        vm.AskFirstSyncAction = () =>
        {
            asked = true;
            return Task.FromResult(FirstSyncAction.MergeAndUpload);
        };

        await vm.SyncAsync();

        Assert.True(asked);
        Assert.Single(store.Backups);
        Assert.Equal("mem://backup-first-sync-0", store.Backups[0]);
        Assert.Equal(ws.Id, data.WorkspaceId);
        Assert.Equal(2, data.Collections.Count);
        Assert.Contains(data.Collections, c => c.Name == "Local API");
        Assert.Contains(data.Collections, c => c.Name == "Cloud API");
    }

    [Fact]
    public async Task FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_ReplaceWithCloud()
    {
        var client = Client("first-sign-in-replace");
        var ws = await client.GetPersonalWorkspaceAsync();

        // Server already has a collection in personal workspace
        var colDef = new CollectionDef(Guid.NewGuid().ToString("N"), "Cloud Only API", "a0");
        await client.PushScopeAsync(ws.Id, new[] { new ItemChange(colDef.Id, 0, null, null, colDef) }, Guid.NewGuid().ToString("N"));

        // Local device has a local collection
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Obsolete Local API" });
        var store = new MemStore(data);

        var vm = new SharingViewModel(data, client, new FakeSignIn("user@x.com"), store);
        var asked = false;
        vm.AskFirstSyncAction = () =>
        {
            asked = true;
            return Task.FromResult(FirstSyncAction.ReplaceWithCloud);
        };

        await vm.SyncAsync();

        Assert.True(asked);
        Assert.Single(store.Backups);
        Assert.Equal("mem://backup-first-sync-replace-0", store.Backups[0]);
        Assert.Equal(ws.Id, data.WorkspaceId);
        Assert.Single(data.Collections);
        Assert.Equal("Cloud Only API", data.Collections[0].Name);
    }

    [Fact]
    public async Task FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_KeepLocalOnly()
    {
        var client = Client("first-sign-in-keep-local");
        var ws = await client.GetPersonalWorkspaceAsync();

        var colDef = new CollectionDef(Guid.NewGuid().ToString("N"), "Cloud API", "a0");
        await client.PushScopeAsync(ws.Id, new[] { new ItemChange(colDef.Id, 0, null, null, colDef) }, Guid.NewGuid().ToString("N"));

        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Private Local API" });
        var store = new MemStore(data);

        var vm = new SharingViewModel(data, client, new FakeSignIn("user@x.com"), store);
        var asked = false;
        vm.AskFirstSyncAction = () =>
        {
            asked = true;
            return Task.FromResult(FirstSyncAction.KeepLocalOnly);
        };

        await vm.SyncAsync();

        Assert.True(asked);
        Assert.Null(data.WorkspaceId);
        Assert.Empty(store.Backups);
        Assert.Single(data.Collections);
        Assert.Equal("Private Local API", data.Collections[0].Name);
    }

    [Fact]
    public async Task FirstSignIn_WhenOnlyLocalExists_AutomaticallyBacksUpAndUploads()
    {
        var client = Client("first-sign-in-only-local");
        var ws = await client.GetPersonalWorkspaceAsync();

        var data = new AppData();
        data.Collections.Add(new Collection { Name = "First Local API" });
        var store = new MemStore(data);

        var vm = new SharingViewModel(data, client, new FakeSignIn("user@x.com"), store);
        var asked = false;
        vm.AskFirstSyncAction = () =>
        {
            asked = true;
            return Task.FromResult(FirstSyncAction.MergeAndUpload);
        };

        await vm.SyncAsync();

        Assert.False(asked); // No choice needed since remote has no collections
        Assert.Single(store.Backups);
        Assert.Equal("mem://backup-first-sync-0", store.Backups[0]);
        Assert.Equal(ws.Id, data.WorkspaceId);
        Assert.Single(data.Collections);
    }

    [Fact]
    public async Task SyncStatus_NetworkDrops_AppliesExponentialBackoff_5_10_20_40_60()
    {
        var shouldFail = true;
        var handler = new StubHandler(_ =>
        {
            if (shouldFail) throw new HttpRequestException("Connection dropped");
            var res = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            };
            return res;
        });

        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") }, () => Task.FromResult("token"));
        var items = new ObservableCollection<Collection>();
        var vm = new SharingViewModel(items, client, new FakeSignIn("user@x.com"));

        // 1st failure: 5s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 5s)", vm.Status);
        Assert.Equal(5, vm.CurrentBackoffSeconds);

        // 2nd failure: 10s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 10s)", vm.Status);
        Assert.Equal(10, vm.CurrentBackoffSeconds);

        // 3rd failure: 20s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 20s)", vm.Status);
        Assert.Equal(20, vm.CurrentBackoffSeconds);

        // 4th failure: 40s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 40s)", vm.Status);
        Assert.Equal(40, vm.CurrentBackoffSeconds);

        // 5th failure: 60s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 60s)", vm.Status);
        Assert.Equal(60, vm.CurrentBackoffSeconds);

        // 6th failure: capped at 60s
        await vm.SyncAsync();
        Assert.Equal("Offline (retrying in 60s)", vm.Status);
        Assert.Equal(60, vm.CurrentBackoffSeconds);

        // Recovery: backoff resets
        shouldFail = false;
        await vm.SyncAsync();
        Assert.StartsWith("Synced", vm.Status);
        Assert.Equal(0, vm.CurrentBackoffSeconds);
    }

    [Fact]
    public async Task SyncStatus_RateLimited429_UsesRetryAfterHeader()
    {
        var handler = new StubHandler(_ =>
        {
            var res = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            res.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(35));
            res.Content = new StringContent("Rate limited");
            return res;
        });

        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") }, () => Task.FromResult("token"));
        var vm = new SharingViewModel(new ObservableCollection<Collection>(), client, new FakeSignIn("user@x.com"));

        await vm.SyncAsync();

        Assert.Equal("Offline (retrying in 35s)", vm.Status);
        Assert.Equal(35, vm.CurrentBackoffSeconds);
    }

    [Fact]
    public void MultiEntityConflict_RepresentsCollectionsEnvironmentsAndGlobals()
    {
        // Collection conflict
        var colLocal = new Collection { Name = "LocalCol" };
        var colRemote = new RemoteItem("c1", 2, null, Collection: new CollectionDef("c1", "RemoteCol"), UpdatedBy: "bob@x.com");
        var colConflict = new ConflictItem(colLocal, new SyncConflict(colLocal, colRemote));
        Assert.Equal("RemoteCol", colConflict.Title);
        Assert.Equal("Collection", colConflict.Kind);
        Assert.Equal("Changed by bob@x.com and by you.", colConflict.Detail);

        // Environment conflict
        var envLocal = new EnvironmentSet { Name = "LocalEnv" };
        var envRemote = new RemoteItem("e1", 3, null, Environment: new EnvironmentDef("e1", "RemoteEnv"), UpdatedBy: "alice@x.com");
        var envConflict = new ConflictItem(null, new SyncConflict(envLocal, envRemote));
        Assert.Equal("RemoteEnv", envConflict.Title);
        Assert.Equal("Environment", envConflict.Kind);

        // Globals conflict
        var globRemote = new RemoteItem("globals", 4, null, Globals: new GlobalsDef(), UpdatedBy: "charlie@x.com");
        var globConflict = new ConflictItem(null, new SyncConflict(null, globRemote));
        Assert.Equal("Global Variables", globConflict.Title);
        Assert.Equal("Globals", globConflict.Kind);
    }

    [Fact]
    public void MultiEntityConflict_KeepMine_And_TakeTheirs_PreservesRecoverableVersions()
    {
        var data = new AppData();
        var store = new MemStore(data);
        var vm = new SharingViewModel(data, null, null, store);

        // Environment conflict: resolve with KeepMine
        var localEnv = new EnvironmentSet { Name = "My Environment", Revision = 1 };
        localEnv.Vars.Add(new Variable { Key = "host", Value = "mine.test", Initial = "mine.test" });
        data.Envs.Add(localEnv);

        var remoteEnvDef = new EnvironmentDef(localEnv.Id, "Their Environment", new[] { new Variable { Key = "host", Value = "theirs.test" } });
        var remoteEnvItem = new RemoteItem(localEnv.Id, 2, null, Environment: remoteEnvDef, UpdatedBy: "bob@x.com");
        var envConflict = new ConflictItem(null, new SyncConflict(localEnv, remoteEnvItem));

        vm.ConflictResolution.Conflicts.Add(envConflict);
        vm.ConflictResolution.KeepMineCommand.Execute(envConflict);

        Assert.Empty(vm.ConflictResolution.Conflicts);
        Assert.Equal(2, localEnv.Revision); // Rebased onto remote revision
        Assert.Single(vm.ConflictResolution.RecoverableVersions);
        var rec1 = vm.ConflictResolution.RecoverableVersions[0];
        Assert.Equal("Their Environment", rec1.Title);
        Assert.NotNull(rec1.Remote?.Environment);
        Assert.Single(store.Backups);

        // Collection conflict: resolve with TakeTheirs
        var localCol = new Collection { Name = "My Col", Revision = 1 };
        data.Collections.Add(localCol);
        var remoteColDef = new CollectionDef(localCol.Id, "Their Col", "b1");
        var remoteColItem = new RemoteItem(localCol.Id, 3, null, Collection: remoteColDef, UpdatedBy: "alice@x.com");
        var colConflict = new ConflictItem(localCol, new SyncConflict(localCol, remoteColItem));

        vm.ConflictResolution.Conflicts.Add(colConflict);
        vm.ConflictResolution.TakeTheirsCommand.Execute(colConflict);

        Assert.Empty(vm.ConflictResolution.Conflicts);
        Assert.Equal("Their Col", localCol.Name);
        Assert.Equal(3, localCol.Revision);
        Assert.Equal(2, vm.ConflictResolution.RecoverableVersions.Count);
        var rec2 = vm.ConflictResolution.RecoverableVersions[1];
        Assert.Equal("Their Col", rec2.Title);
        Assert.NotNull(rec2.Local);
        Assert.Equal(2, store.Backups.Count);

        // Restore version
        vm.ConflictResolution.RestoreVersion(rec1);
        Assert.Equal(2, data.Envs.Count);
        Assert.Contains(data.Envs, e => e.Name == "Their Environment (Restored)");
    }

    [Fact]
    public async Task PreUploadTokenScan_Prompts_And_Aborts_When_User_Rejects()
    {
        var data = new AppData();
        var store = new MemStore(data);
        var col = new Collection { Name = "Payment API" };
        col.Requests.Add(new RequestDef
        {
            Name = "Create Charge",
            Url = "https://api.stripe.com/charges",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer sk_live_1234567890abcdef" } }
        });
        data.Collections.Add(col);

        var vm = new SharingViewModel(data, Client("alice"), new FakeSignIn("alice@x.com"), store);

        IReadOnlyList<TokenScanMatch>? receivedLeaks = null;
        var prompted = false;
        vm.AskTokenLeakWarning = leaks =>
        {
            prompted = true;
            receivedLeaks = leaks;
            return Task.FromResult(false); // User rejects / cancels push
        };

        await vm.SyncAsync();

        Assert.True(prompted);
        Assert.NotNull(receivedLeaks);
        Assert.Single(receivedLeaks);
        Assert.Equal("Stripe live secret key", receivedLeaks[0].Description);
        Assert.Equal("Header 'Authorization'", receivedLeaks[0].Location);
        Assert.Equal("Sync cancelled: potential credential leak detected.", vm.Status);

        // Changes must remain queued locally and NOT synced
        Assert.Equal(0, col.Revision);
        Assert.Equal(0, col.Requests[0].Revision);
        Assert.True(WorkspaceSync.IsDirty(col.Requests[0]));
    }

    [Fact]
    public async Task PreUploadTokenScan_Proceeds_When_User_Accepts()
    {
        var data = new AppData();
        var store = new MemStore(data);
        var col = new Collection { Name = "Payment API" };
        col.Requests.Add(new RequestDef
        {
            Name = "Create Charge",
            Url = "https://api.stripe.com/charges",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer sk_live_1234567890abcdef" } }
        });
        data.Collections.Add(col);

        var vm = new SharingViewModel(data, Client("alice"), new FakeSignIn("alice@x.com"), store);

        var prompted = false;
        vm.AskTokenLeakWarning = leaks =>
        {
            prompted = true;
            return Task.FromResult(true); // User accepts and proceeds
        };

        await vm.SyncAsync();

        Assert.True(prompted);
        Assert.StartsWith("Synced", vm.Status);
        Assert.True(col.Revision > 0);
        Assert.True(col.Requests[0].Revision > 0);
    }

    [Fact]
    public async Task PreUploadTokenScan_DoesNotPrompt_When_Using_Variable_References()
    {
        var data = new AppData();
        var store = new MemStore(data);
        var col = new Collection { Name = "Safe API" };
        col.Requests.Add(new RequestDef
        {
            Name = "Create Charge",
            Url = "https://api.stripe.com/charges",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer {{stripe_key}}" } }
        });
        data.Collections.Add(col);

        var vm = new SharingViewModel(data, Client("alice"), new FakeSignIn("alice@x.com"), store);

        var prompted = false;
        vm.AskTokenLeakWarning = leaks =>
        {
            prompted = true;
            return Task.FromResult(false);
        };

        await vm.SyncAsync();

        Assert.False(prompted);
        Assert.StartsWith("Synced", vm.Status);
        Assert.True(col.Revision > 0);
    }

    [Fact]
    public async Task FirstSignIn_KeepLocalOnly_IsNotAskedAgainByTheNextSyncs()
    {
        var client = Client("first-sign-in-keep-local-once");
        var ws = await client.GetPersonalWorkspaceAsync();
        var colDef = new CollectionDef(Guid.NewGuid().ToString("N"), "Cloud API", "a0");
        await client.PushScopeAsync(ws.Id, new[] { new ItemChange(colDef.Id, 0, null, null, colDef) }, Guid.NewGuid().ToString("N"));
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Private Local API" });
        var vm = new SharingViewModel(data, client, new FakeSignIn("user@x.com"), new MemStore(data));
        var asked = 0;
        vm.AskFirstSyncAction = () => { asked++; return Task.FromResult(FirstSyncAction.KeepLocalOnly); };

        await vm.SyncAsync();
        await vm.SyncAsync(); // the 5 s timer
        await vm.SyncAsync();

        Assert.Equal(1, asked);
        Assert.True(string.IsNullOrEmpty(data.WorkspaceId));
        Assert.Equal(["Private Local API"], data.Collections.Select(c => c.Name));
    }

    [Fact]
    public async Task PreUploadTokenScan_Declined_IsNotAskedAgainUntilTheFlaggedValuesChange()
    {
        var data = new AppData();
        var col = new Collection { Name = "Payment API" };
        var request = new RequestDef
        {
            Name = "Create Charge",
            Url = "https://api.stripe.com/charges",
            Headers = new() { new KeyValue { Key = "Authorization", Value = "Bearer sk_live_1234567890abcdef" } }
        };
        col.Requests.Add(request);
        data.Collections.Add(col);
        var vm = new SharingViewModel(data, Client("alice"), new FakeSignIn("alice@x.com"), new MemStore(data));
        var asked = 0;
        var answer = false;
        vm.AskTokenLeakWarning = _ => { asked++; return Task.FromResult(answer); };

        await vm.SyncAsync();
        await vm.SyncAsync(); // the 5 s timer: same values, no second warning, still not uploaded
        Assert.Equal(1, asked);
        Assert.Equal("Sync cancelled: potential credential leak detected.", vm.Status);
        Assert.Equal(0, request.Revision);

        request.Headers[0].Value = "Bearer sk_live_abcdef1234567890"; // another token: asked again
        answer = true;
        await vm.SyncAsync();
        Assert.Equal(2, asked);
        Assert.True(request.Revision > 0);
    }

    [Fact]
    public void RestoreVersion_TakesTheVersionOffTheList()
    {
        var data = new AppData();
        var env = new EnvironmentSet { Name = "Mine" };
        data.Envs.Add(env);
        var vm = new SharingViewModel(data, Client("alice"), new FakeSignIn("alice@x.com"), new MemStore(data));
        var version = new RecoverableVersion("Mine", "Accepted remote; local version preserved as backup", DateTime.UtcNow, env, null, LocalWon: false);
        vm.ConflictResolution.RecoverableVersions.Add(version);

        vm.ConflictResolution.RestoreVersion(version);

        Assert.Empty(vm.ConflictResolution.RecoverableVersions);
        Assert.Contains(data.Envs, e => e.Name == "Mine (Restored)");
    }

    [Fact]
    public async Task PersonalSync_WhenDisabledByServer_SkipsPersonalSyncAndStillSyncsSharedCollections()
    {
        await using var defaultApp = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await defaultApp.StartAsync();

        var client = new HttpSharingClient(new HttpClient { BaseAddress = new Uri(defaultApp.Urls.First()) }, () => Task.FromResult("a|alice@x.com"));
        var sharedId = await client.CreateAsync("Team API");

        var data = new AppData();
        var localCol = new Collection { Name = "Personal Draft" };
        localCol.Requests.Add(new RequestDef
        {
            Name = "Local Secret",
            Url = "https://api.example.com",
            Headers = { new() { Key = "Authorization", Value = "Bearer ghp_1234567890abcdef1234567890abcdef1234", Enabled = true } }
        });
        data.Collections.Add(localCol);

        var sharedCol = new Collection { Name = "Team API", SharedId = sharedId };
        sharedCol.Requests.Add(new RequestDef { Name = "Ping", Url = "https://team.example.com/ping" });
        data.Collections.Add(sharedCol);

        var vm = new SharingViewModel(data, client, new FakeSignIn("alice@x.com"), new MemStore(data));
        var askedFirstSync = false;
        var askedLeak = false;
        vm.AskFirstSyncAction = () => { askedFirstSync = true; return Task.FromResult(FirstSyncAction.MergeAndUpload); };
        vm.AskTokenLeakWarning = _ => { askedLeak = true; return Task.FromResult(true); };

        await vm.SyncAsync();

        Assert.True(string.IsNullOrEmpty(data.WorkspaceId));
        Assert.False(askedFirstSync);
        Assert.False(askedLeak);
        Assert.True(sharedCol.Requests[0].Revision > 0);
        Assert.Equal(0, localCol.Revision);
    }

    [Fact]
    public void Legal_commands_open_terms_and_privacy_urls_when_configured()
    {
        var unconfigured = new SharingViewModel(new ObservableCollection<Collection>(), null, null);
        Assert.False(unconfigured.Membership.OpenTermsCommand.CanExecute(null));
        Assert.False(unconfigured.Membership.OpenPrivacyCommand.CanExecute(null));

        var opened = new List<string>();
        var client = new HttpSharingClient(new HttpClient { BaseAddress = new Uri("https://s.example/") }, () => Task.FromResult("t"));
        var vm = new SharingViewModel(new ObservableCollection<Collection>(), client, new FakeSignIn());
        vm.Membership.TermsUrl = "https://s.example/legal/terms";
        vm.Membership.PrivacyUrl = "https://s.example/legal/privacy";
        vm.Membership.OpenUrl = url => opened.Add(url);

        Assert.True(vm.Membership.OpenTermsCommand.CanExecute(null));
        Assert.True(vm.Membership.OpenPrivacyCommand.CanExecute(null));
        vm.Membership.OpenTermsCommand.Execute(null);
        vm.Membership.OpenPrivacyCommand.Execute(null);
        Assert.Equal(["https://s.example/legal/terms", "https://s.example/legal/privacy"], opened);
    }
}
