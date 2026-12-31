using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class TeamsViewModelTests
{
    sealed class FakeSharingClient : ISharingClient
    {
        public bool TeamsEnabled { get; set; } = true;
        public List<TeamInfo> Teams { get; } = new();
        public List<TeamInvitation> TeamInvites { get; } = new();
        public Dictionary<string, List<TeamMember>> MembersByTeam { get; } = new();
        public Dictionary<string, List<TeamRoleInfo>> RolesByTeam { get; } = new();
        public Dictionary<string, List<CollectionTeamShare>> ColTeams { get; } = new();
        public int SyncCount { get; set; }

        public List<(string Id, string Name)> CreatedCols { get; } = new();
        public Task<string> CreateAsync(string name)
        {
            var id = "c" + (CreatedCols.Count + 1);
            CreatedCols.Add((id, name));
            return Task.FromResult(id);
        }
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() =>
            Task.FromResult<IReadOnlyList<SharedCollectionInfo>>(
                CreatedCols.Select(c =>
                {
                    var shares = ColTeams.GetValueOrDefault(c.Id) ?? [];
                    return new SharedCollectionInfo(
                        c.Id,
                        c.Name,
                        "owner",
                        shares.Select(s => s.TeamName).ToList(),
                        null,
                        shares.Select(s => s.TeamId).ToList());
                }).ToList());
        public Task InviteAsync(string collectionId, string email) => Task.CompletedTask;
        public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => Task.FromResult<IReadOnlyList<Member>>([]);
        public Task RemoveMemberAsync(string collectionId, string email) => Task.CompletedTask;
        public Task DeleteAsync(string collectionId) => Task.CompletedTask;
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => Task.FromResult<IReadOnlyList<Invitation>>([]);
        public Task AcceptAsync(string collectionId) => Task.CompletedTask;
        public Task DeclineAsync(string collectionId) => Task.CompletedTask;
        public Task<ChangeSet> PullAsync(string collectionId, long since) => Task.FromResult(new ChangeSet(0, []));
        public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) => Task.FromResult(new PushResult(0, [], []));
        public Task<PushResult?> ReceiptAsync(string collectionId, string key) => Task.FromResult<PushResult?>(null);

        public Task<ServerStatusInfo> GetStatusAsync() => Task.FromResult(new ServerStatusInfo("ok", TeamsEnabled: TeamsEnabled));
        public Task<IReadOnlyList<TeamInfo>> ListTeamsAsync() => Task.FromResult<IReadOnlyList<TeamInfo>>(Teams.ToList());
        public Task<TeamInfo> CreateTeamAsync(string name)
        {
            var t = new TeamInfo("t-" + (Teams.Count + 1), name, "owner", DateTime.UtcNow, "iss|alice",
                ["team:read", "team:share", "team:delete", "member:invite", "member:remove_member", "member:manage_roles", "role:manage_roles", "collection:share"]);
            Teams.Add(t);
            MembersByTeam[t.Id] = [new("alice@x.com", "owner", DateTime.UtcNow)];
            RolesByTeam[t.Id] = [new("owner", t.Permissions!, true), new("admin", ["team:read"], true), new("member", ["team:read"], true)];
            return Task.FromResult(t);
        }
        public Task RenameTeamAsync(string teamId, string name)
        {
            var idx = Teams.FindIndex(t => t.Id == teamId);
            if (idx >= 0) Teams[idx] = Teams[idx] with { Name = name };
            return Task.CompletedTask;
        }
        public Task DeleteTeamAsync(string teamId)
        {
            Teams.RemoveAll(t => t.Id == teamId);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<TeamMember>> TeamMembersAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamMember>>(MembersByTeam.GetValueOrDefault(teamId)?.ToList() ?? []);
        public int ResentCount { get; set; }
        public int InviteCount { get; set; }
        public Task InviteTeamMemberAsync(string teamId, string email, string? role = null)
        {
            InviteCount++;
            MembersByTeam.TryAdd(teamId, []);
            MembersByTeam[teamId].Add(new(email, "invited"));
            return Task.CompletedTask;
        }
        public Task ResendTeamInviteAsync(string teamId, string email)
        {
            ResentCount++;
            return Task.CompletedTask;
        }
        public int TransferCount { get; private set; }
        public string? LastTransferredTo { get; private set; }
        public Task UpdateTeamMemberRoleAsync(string teamId, string email, string role)
        {
            if (string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase))
                return TransferTeamOwnershipAsync(teamId, email);
            return Task.CompletedTask;
        }
        public Task TransferTeamOwnershipAsync(string teamId, string newOwnerEmail)
        {
            TransferCount++;
            LastTransferredTo = newOwnerEmail;
            var idx = Teams.FindIndex(t => t.Id == teamId);
            if (idx >= 0)
            {
                Teams[idx] = Teams[idx] with
                {
                    Role = "admin",
                    Permissions = ["team:read", "team:share", "member:invite"]
                };
            }
            if (MembersByTeam.TryGetValue(teamId, out var members))
            {
                for (var i = 0; i < members.Count; i++)
                {
                    if (string.Equals(members[i].Role, "owner", StringComparison.OrdinalIgnoreCase))
                        members[i] = members[i] with { Role = "admin" };
                    else if (string.Equals(members[i].Email, newOwnerEmail, StringComparison.OrdinalIgnoreCase))
                        members[i] = members[i] with { Role = "owner" };
                }
            }
            return Task.CompletedTask;
        }
        public Task RemoveTeamMemberAsync(string teamId, string email)
        {
            MembersByTeam.GetValueOrDefault(teamId)?.RemoveAll(m => m.Email == email);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<TeamInvitation>> TeamInvitationsAsync() =>
            Task.FromResult<IReadOnlyList<TeamInvitation>>(TeamInvites.ToList());
        public Task AcceptTeamInvitationAsync(string teamId)
        {
            TeamInvites.RemoveAll(i => i.TeamId == teamId);
            Teams.Add(new TeamInfo(teamId, "Joined", "member", DateTime.UtcNow, "iss|bob", ["team:read"]));
            return Task.CompletedTask;
        }
        public Task DeclineTeamInvitationAsync(string teamId)
        {
            TeamInvites.RemoveAll(i => i.TeamId == teamId);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<CollectionTeamShare>> CollectionTeamsAsync(string collectionId) =>
            Task.FromResult<IReadOnlyList<CollectionTeamShare>>(ColTeams.GetValueOrDefault(collectionId)?.ToList() ?? []);
        public bool RefuseTeamShare { get; set; }
        public Task ShareCollectionWithTeamAsync(string collectionId, string teamId, string role = "editor")
        {
            if (RefuseTeamShare) throw new InvalidOperationException("refused");
            ColTeams.TryAdd(collectionId, []);
            var teamName = Teams.FirstOrDefault(t => t.Id == teamId)?.Name ?? teamId;
            ColTeams[collectionId].Add(new(collectionId, teamId, teamName, role, "alice@x.com", DateTime.UtcNow));
            return Task.CompletedTask;
        }
        public Task UnshareCollectionWithTeamAsync(string collectionId, string teamId)
        {
            ColTeams.GetValueOrDefault(collectionId)?.RemoveAll(x => x.TeamId == teamId);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<TeamRoleInfo>> TeamRolesAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamRoleInfo>>(RolesByTeam.GetValueOrDefault(teamId)?.ToList() ?? []);
        public Task UpsertTeamRoleAsync(string teamId, string roleName, IReadOnlyList<string> permissions)
        {
            RolesByTeam.TryAdd(teamId, []);
            RolesByTeam[teamId].RemoveAll(r => r.Name == roleName);
            RolesByTeam[teamId].Add(new TeamRoleInfo(roleName, permissions, IsBuiltIn: false));
            return Task.CompletedTask;
        }
        public Task DeleteTeamRoleAsync(string teamId, string roleName)
        {
            RolesByTeam.GetValueOrDefault(teamId)?.RemoveAll(r => r.Name == roleName);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Create_invite_rename_and_custom_role_flow_updates_capabilities()
    {
        var client = new FakeSharingClient();
        var signIn = new FakeSignIn("alice@x.com");
        var vm = new TeamsViewModel(client, signIn, () => { client.SyncCount++; return Task.CompletedTask; }, e => e.Message, () => Task.FromResult(true));

        await vm.RefreshStatusAndTeamsAsync();
        Assert.True(vm.TeamsEnabled);

        vm.NewTeamName = "Squad Alpha";
        await vm.CreateTeamCommand.ExecuteAsync(null);
        Assert.Single(vm.Teams);
        Assert.True(vm.CanDeleteTeam);
        Assert.True(vm.CanManageRoles);

        vm.NewMemberEmail = "bob@x.com";
        await vm.InviteMemberCommand.ExecuteAsync(null);
        var pending = Assert.Single(vm.Members, m => m.Email == "bob@x.com" && m.IsInvited);
        await vm.ResendInviteCommand.ExecuteAsync(pending);
        Assert.Equal(1, client.ResentCount);

        vm.NewRoleName = "reviewer";
        vm.RolePermissionChoices[0].IsSelected = true;
        await vm.UpsertRoleCommand.ExecuteAsync(null);
        Assert.Contains(vm.Roles, r => r.Name == "reviewer" && !r.IsBuiltIn);
    }

    [Fact]
    public async Task Accept_team_invitation_triggers_sync()
    {
        var client = new FakeSharingClient();
        client.TeamInvites.Add(new TeamInvitation("t-99", "Platform", "owner@x.com", DateTime.UtcNow));
        var vm = new TeamsViewModel(client, new FakeSignIn("alice@x.com"), () => { client.SyncCount++; return Task.CompletedTask; }, e => e.Message, () => Task.FromResult(true));

        await vm.RefreshStatusAndTeamsAsync();
        Assert.Single(vm.Invitations);

        await vm.AcceptInvitationCommand.ExecuteAsync(vm.Invitations[0]);
        Assert.Empty(vm.Invitations);
        Assert.Single(vm.Teams);
        Assert.Equal(1, client.SyncCount);
        Assert.False(vm.CanDeleteTeam); // "member" role only has team:read
    }

    [Fact]
    public async Task SharingMembership_tracks_shared_via_teams_and_shares_with_team()
    {
        var client = new FakeSharingClient();
        await client.CreateTeamAsync("Platform");
        var col = new Collection { Name = "Orders", SharedId = "col-1" };
        var items = new ObservableCollection<Collection> { col };

        var membership = new SharingMembershipViewModel(client, new FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, _ => { });
        membership.TeamsEnabled = true;
        membership.UpdateVisibleState(
            [new SharedCollectionInfo("col-1", "Orders", "owner", ["Platform"], ["collection:read", "collection:push", "collection:share"])],
            [],
            items);

        membership.PrepareOpen(col);
        await Task.Delay(50);

        Assert.Equal("Shared via teams: Platform", membership.SharedViaSummary);
        Assert.True(membership.CanShareWithTeam);
        Assert.Single(membership.AvailableTeams);

        membership.SelectedTeamToShare = membership.AvailableTeams[0];
        await membership.ShareWithTeamCommand.ExecuteAsync(null);
        Assert.Single(membership.CollectionTeams);
    }

    [Fact]
    public async Task Refresh_with_unchanged_data_does_not_clear_or_reselect_team()
    {
        var client = new FakeSharingClient();
        await client.CreateTeamAsync("Platform");
        var vm = new TeamsViewModel(client, new FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();

        var teamChanges = 0;
        var memberChanges = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TeamsViewModel.SelectedTeam)) teamChanges++; };
        vm.Members.CollectionChanged += (_, _) => memberChanges++;

        await vm.RefreshStatusAndTeamsAsync();

        Assert.Equal(0, teamChanges);
        Assert.Equal(0, memberChanges);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("bob@")]
    [InlineData("@x.com")]
    [InlineData("bob@x")]
    [InlineData("bob@.com")]
    [InlineData("bob@x.")]
    [InlineData("bob@x..com")]
    [InlineData("Bob <bob@x.com>")]
    public async Task Invite_member_rejects_invalid_email_without_calling_api(string invalidEmail)
    {
        var client = new FakeSharingClient();
        await client.CreateTeamAsync("Platform");
        var vm = new TeamsViewModel(client, new FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();

        vm.NewMemberEmail = invalidEmail;
        await vm.InviteMemberCommand.ExecuteAsync(null);

        Assert.Equal("Enter a valid email address.", vm.DialogMessage);
        Assert.Equal(invalidEmail, vm.NewMemberEmail);
        Assert.Equal(0, client.InviteCount);
    }

    [Fact]
    public async Task SwitchTeam_updates_ActiveTeamLabel_and_resets_if_team_removed_or_disabled()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var t2 = await client.CreateTeamAsync("Mobile");
        var vm = new TeamsViewModel(client, new FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();

        Assert.True(vm.ShowTeamSwitcher);
        Assert.Equal("All workspaces", vm.ActiveTeamLabel);

        vm.SwitchTeamCommand.Execute(t1.Id);
        Assert.Equal(t1.Id, vm.ActiveTeamId);
        Assert.Equal("Platform", vm.ActiveTeamLabel);

        vm.SwitchTeamCommand.Execute(TeamsViewModel.PersonalScopeId);
        Assert.Equal("Personal", vm.ActiveTeamLabel);

        // Switching to t2, then removing t2 on server -> falls back to All workspaces
        vm.SwitchTeamCommand.Execute(t2.Id);
        Assert.Equal("Mobile", vm.ActiveTeamLabel);
        client.Teams.RemoveAll(t => t.Id == t2.Id);
        await vm.RefreshStatusAndTeamsAsync();
        Assert.Null(vm.ActiveTeamId);
        Assert.Equal("All workspaces", vm.ActiveTeamLabel);

        // Disabling Teams resets active team and hides switcher
        vm.SwitchTeamCommand.Execute(t1.Id);
        client.TeamsEnabled = false;
        await vm.RefreshStatusAndTeamsAsync();
        Assert.False(vm.ShowTeamSwitcher);
        Assert.Null(vm.ActiveTeamId);
    }

    sealed class InMemoryAppDataStore(AppData initial) : Ghostman.Core.Storage.IAppDataStore
    {
        public AppData Data { get; private set; } = initial;
        public bool ReadOnly => false;
        public AppData Load() => Data;
        public void Save(AppData data) => Data = data;
        public void Backup(string reason) { }
    }

    [Fact]
    public async Task MainViewModel_scopes_collections_by_active_team_and_persists_ActiveTeamId()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var t2 = await client.CreateTeamAsync("Mobile");

        var localCol = new Collection { Name = "Personal Col" };
        var team1Col = new Collection { Name = "Platform API", SharedId = "s1" };
        var team2Col = new Collection { Name = "Mobile App", SharedId = "s2" };
        var data = new AppData();
        data.Collections.Add(localCol);
        data.Collections.Add(team1Col);
        data.Collections.Add(team2Col);

        var store = new InMemoryAppDataStore(data);
        var vm = new MainViewModel(store, new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        vm.Sharing.Membership.UpdateVisibleState(
            [
                new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, [t1.Id]),
                new SharedCollectionInfo("s2", "Mobile App", "editor", ["Mobile"], null, [t2.Id]),
            ],
            [],
            data.Collections);
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        // Default: All workspaces shows all 3
        Assert.Equal(3, vm.Collections.VisibleItems.Count);

        // Personal: shows only local/non-team collection
        vm.Sharing.Teams.SwitchTeamCommand.Execute(TeamsViewModel.PersonalScopeId);
        Assert.Equal([localCol], vm.Collections.VisibleItems);

        // Team 1: shows only Platform API
        vm.Sharing.Teams.SwitchTeamCommand.Execute(t1.Id);
        Assert.Equal([team1Col], vm.Collections.VisibleItems);

        // Round-trip via CaptureUiState / RestoreUiState
        vm.CaptureUiState();
        Assert.Equal(t1.Id, data.Ui.ActiveTeamId);

        var vm2 = new MainViewModel(store, new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        vm2.Sharing.Membership.UpdateVisibleState(
            [
                new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, [t1.Id]),
                new SharedCollectionInfo("s2", "Mobile App", "editor", ["Mobile"], null, [t2.Id]),
            ],
            [],
            data.Collections);
        await vm2.Sharing.Teams.RefreshStatusAndTeamsAsync();
        Assert.Equal(t1.Id, vm2.Sharing.Teams.ActiveTeamId);
        Assert.Equal([team1Col], vm2.Collections.VisibleItems);
    }

    [Fact]
    public async Task Creating_collection_while_scoped_to_team_auto_shares_with_that_team()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var data = new AppData();
        var store = new InMemoryAppDataStore(data);
        var vm = new MainViewModel(store, new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        vm.Sharing.Teams.SwitchTeamCommand.Execute(t1.Id);
        vm.Collections.AskCollectionName = () => Task.FromResult<string?>("New Team Service");
        await vm.Collections.NewCollectionCommand.ExecuteAsync(null);
        await Task.Delay(50);

        var created = Assert.Single(vm.Collections.Items);
        Assert.Equal("New Team Service", created.Name);
        Assert.True(created.IsShared);
        Assert.Contains(created, vm.Collections.VisibleItems);
        Assert.Contains(client.ColTeams.Values.SelectMany(x => x), s => s.TeamId == t1.Id);
    }

    static async Task<(MainViewModel Vm, FakeSharingClient Client, string TeamId)> ScopedToTeamAsync()
    {
        var client = new FakeSharingClient();
        var team = await client.CreateTeamAsync("Platform");
        client.Teams[0] = team with { Role = "member", Permissions = ["team:read"] };
        var vm = new MainViewModel(new InMemoryAppDataStore(new AppData()), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();
        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(team.Id);
        return (vm, client, team.Id);
    }

    static async Task ImportAsync(MainViewModel vm)
    {
        var path = Path.GetTempFileName();
        try
        {
            // The unknown body mode makes the import report a warning.
            File.WriteAllText(path, """
                { "info": { "name": "Shop", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
                  "item": [ { "name": "a", "request": { "method": "POST", "url": "http://x/a", "body": { "mode": "unknown" } } } ] }
                """);
            vm.Collections.AskImportPath = () => Task.FromResult<string?>(path);
            await vm.Collections.ImportCommand.ExecuteAsync(null);
        }
        finally { File.Delete(path); }
    }

    static void AssertInTeam(MainViewModel vm, FakeSharingClient client, string teamId, Collection collection)
    {
        Assert.Contains(collection, vm.Collections.VisibleItems);
        Assert.Equal(teamId, vm.Sharing.Teams.ActiveTeamId);
        Assert.Contains(client.ColTeams[collection.SharedId!], s => s.TeamId == teamId);
    }

    [Fact]
    public async Task Import_while_scoped_to_team_as_a_member_shares_the_collection_with_that_team()
    {
        var (vm, client, teamId) = await ScopedToTeamAsync();

        await ImportAsync(vm);

        AssertInTeam(vm, client, teamId, Assert.Single(vm.Collections.Items));
        Assert.StartsWith("Imported \"Shop\"", vm.Collections.Notice);
    }

    [Fact]
    public async Task Import_by_a_plain_member_reaches_the_team_owner_through_the_real_server()
    {
        await using var app = await TestServer.Start(new Ghostman.Server.SharedStore());
        var owner = app.Sharing("oid-bob|bob@x.com");
        var member = app.Sharing("oid-ann|ann@x.com");
        var team = await owner.CreateTeamAsync("Platform");
        await owner.InviteTeamMemberAsync(team.Id, "ann@x.com", "member");
        await member.AcceptTeamInvitationAsync(team.Id);
        MainViewModel App(ISharingClient client, string email) =>
            new(new InMemoryAppDataStore(new AppData()), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn(email));
        var (ann, bob) = (App(member, "ann@x.com"), App(owner, "bob@x.com"));
        await ann.Sharing.SyncAsync();
        await ann.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(team.Id);

        await ImportAsync(ann);
        for (var i = 0; i < 1000 && !ann.Collections.Items.Any(c => c.SyncRevision > 0); i++) await Task.Delay(10);
        await bob.Sharing.SyncAsync();
        await bob.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(team.Id);

        Assert.Equal("Shop", Assert.Single(ann.Collections.VisibleItems).Name);
        Assert.Equal(team.Id, ann.Sharing.Teams.ActiveTeamId);
        Assert.Equal("a", Assert.Single(Assert.Single(bob.Collections.VisibleItems).Requests).Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TeamsViewModel.PersonalScopeId)]
    public async Task Import_outside_a_team_stays_local(string? scope)
    {
        var (vm, client, _) = await ScopedToTeamAsync();
        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(scope);

        await ImportAsync(vm);

        Assert.False(Assert.Single(vm.Collections.VisibleItems).IsShared);
        Assert.Empty(client.CreatedCols);
    }

    [Fact]
    public async Task Import_that_cannot_be_shared_stays_visible_and_keeps_its_warnings()
    {
        var (vm, client, _) = await ScopedToTeamAsync();
        client.RefuseTeamShare = true;

        await ImportAsync(vm);

        Assert.Null(vm.Sharing.Teams.ActiveTeamId);
        Assert.Single(vm.Collections.VisibleItems);
        Assert.Contains("Skipped:", vm.Collections.Notice);
        Assert.Contains("could not be shared", vm.Collections.Notice);
    }

    [Fact]
    public async Task Duplicating_a_collection_while_scoped_to_team_shares_the_copy_with_that_team()
    {
        var (vm, client, teamId) = await ScopedToTeamAsync();
        await ImportAsync(vm);
        var original = Assert.Single(vm.Collections.Items);

        vm.Collections.Selected = original;
        vm.Collections.DuplicateCommand.Execute(null);

        Assert.Equal(2, vm.Collections.Items.Count);
        AssertInTeam(vm, client, teamId, vm.Collections.Items[1]);
        Assert.NotEqual(original.SharedId, vm.Collections.Items[1].SharedId);
    }

    [Fact]
    public async Task Save_as_into_a_new_collection_while_scoped_to_team_shares_it_with_that_team()
    {
        var (vm, client, teamId) = await ScopedToTeamAsync();
        vm.Tabs.Selected.Editor.Url = "http://x/a";
        vm.AskSaveTarget = dialog => { dialog.Name = "a"; dialog.NewCollectionName = "Shop"; return Task.FromResult(true); };

        await vm.SaveAsCommand.ExecuteAsync(null);

        var created = Assert.Single(vm.Collections.Items);
        AssertInTeam(vm, client, teamId, created);
        Assert.Single(created.Requests);
    }

    [Fact]
    public async Task TransferOwnershipToTarget_excludes_owner_and_invited_and_updates_capabilities()
    {
        var client = new FakeSharingClient();
        var team = await client.CreateTeamAsync("Platform");
        client.MembersByTeam[team.Id].Add(new("bob@x.com", "member", DateTime.UtcNow));
        client.MembersByTeam[team.Id].Add(new("pending@x.com", "invited"));

        var vm = new TeamsViewModel(client, new FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();
        await Task.Delay(50);

        // Only accepted non-owner member is transferable
        var target = Assert.Single(vm.TransferableMembers);
        Assert.Equal("bob@x.com", target.Email);
        Assert.True(vm.HasTransferableMembers);
        Assert.True(vm.CanTransferOwnership);
        Assert.True(vm.CanTransferToTarget);
        Assert.False(vm.CanLeaveTeam);

        // Cancelling confirmation aborts transfer
        vm.ConfirmAsync = _ => Task.FromResult(false);
        await vm.TransferOwnershipToTargetCommand.ExecuteAsync(null);
        Assert.Equal(0, client.TransferCount);
        Assert.True(vm.CanTransferOwnership);

        // Confirming transfers ownership and demotes caller to admin
        vm.ConfirmAsync = _ => Task.FromResult(true);
        await vm.TransferOwnershipToTargetCommand.ExecuteAsync(null);
        Assert.Equal(1, client.TransferCount);
        Assert.Equal("bob@x.com", client.LastTransferredTo);
        Assert.Equal("admin", vm.SelectedTeam!.Role);
        Assert.False(vm.CanTransferOwnership);
        Assert.False(vm.CanDeleteTeam);
        Assert.True(vm.CanLeaveTeam);
    }

    [Fact]
    public async Task SwitchTeam_closes_unshared_open_requests_and_warns_about_unsaved_changes()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var t2 = await client.CreateTeamAsync("Mobile");

        var t1Req = new RequestDef { Name = "Platform Get", Url = "https://platform.test" };
        var sharedReq = new RequestDef { Name = "Shared Get", Url = "https://shared.test" };
        var t1Col = new Collection { Name = "Platform API", SharedId = "s1", Requests = { t1Req } };
        var bothCol = new Collection { Name = "Shared Core", SharedId = "s2", Requests = { sharedReq } };
        var data = new AppData();
        data.Collections.Add(t1Col);
        data.Collections.Add(bothCol);

        var vm = new MainViewModel(new InMemoryAppDataStore(data), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        vm.Sharing.Membership.UpdateVisibleState(
            [
                new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, [t1.Id]),
                new SharedCollectionInfo("s2", "Shared Core", "editor", ["Platform", "Mobile"], null, [t1.Id, t2.Id]),
            ],
            [],
            data.Collections);
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        var t1Tab = vm.Tabs.Open(t1Req, t1Req);
        t1Tab.Editor.Url = "https://platform.test/modified"; // dirty
        var sharedTab = vm.Tabs.Open(sharedReq, sharedReq);
        var teamsTab = vm.Tabs.OpenTeams();

        string? shownMessage = null;
        vm.Sharing.Teams.ConfirmAsync = msg => { shownMessage = msg; return Task.FromResult(true); };

        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(t2.Id);

        Assert.NotNull(shownMessage);
        Assert.Contains("Mobile", shownMessage);
        Assert.Contains("1 open request", shownMessage);
        Assert.Contains("1 with unsaved changes", shownMessage);
        Assert.Contains("unsaved changes will be lost", shownMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(t2.Id, vm.Sharing.Teams.ActiveTeamId);
        Assert.DoesNotContain(t1Tab, vm.Tabs.Items);
        Assert.Contains(sharedTab, vm.Tabs.Items);
        Assert.Contains(teamsTab, vm.Tabs.Items);
    }

    [Fact]
    public async Task SwitchTeam_cancel_keeps_active_team_and_open_tabs()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var t2 = await client.CreateTeamAsync("Mobile");

        var t1Req = new RequestDef { Name = "Platform Get", Url = "https://platform.test" };
        var t1Col = new Collection { Name = "Platform API", SharedId = "s1", Requests = { t1Req } };
        var data = new AppData();
        data.Collections.Add(t1Col);

        var vm = new MainViewModel(new InMemoryAppDataStore(data), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        vm.Sharing.Membership.UpdateVisibleState(
            [new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, [t1.Id])],
            [],
            data.Collections);
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();
        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(t1.Id);

        var t1Tab = vm.Tabs.Open(t1Req, t1Req);
        t1Tab.Editor.Url = "https://platform.test/unsaved";
        vm.Sharing.Teams.ConfirmAsync = _ => Task.FromResult(false);

        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(t2.Id);

        Assert.Equal(t1.Id, vm.Sharing.Teams.ActiveTeamId);
        Assert.Contains(t1Tab, vm.Tabs.Items);
        Assert.True(t1Tab.IsDirty);
    }

    [Fact]
    public async Task SwitchTeam_to_all_workspaces_or_with_only_blank_tab_does_not_prompt()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var data = new AppData();
        var vm = new MainViewModel(new InMemoryAppDataStore(data), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        var prompts = 0;
        vm.Sharing.Teams.ConfirmAsync = _ => { prompts++; return Task.FromResult(true); };

        // Default single untouched blank tab -> no prompt
        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(t1.Id);
        Assert.Equal(t1.Id, vm.Sharing.Teams.ActiveTeamId);
        Assert.Equal(0, prompts);

        // Switching to All workspaces -> no prompt
        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(null);
        Assert.Null(vm.Sharing.Teams.ActiveTeamId);
        Assert.Equal(0, prompts);
    }

    [Fact]
    public async Task SwitchTeam_closes_dirty_unsaved_new_tab_when_confirmed()
    {
        var client = new FakeSharingClient();
        var t1 = await client.CreateTeamAsync("Platform");
        var data = new AppData();
        var vm = new MainViewModel(new InMemoryAppDataStore(data), new Ghostman.Core.Http.RequestExecutor(), client, new FakeSignIn("alice@x.com"));
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        var dirtyNewTab = vm.Tabs.Selected;
        dirtyNewTab.Editor.Url = "https://draft.test";
        Assert.True(dirtyNewTab.IsDirty);

        string? shownMessage = null;
        vm.Sharing.Teams.ConfirmAsync = msg => { shownMessage = msg; return Task.FromResult(true); };

        await vm.Sharing.Teams.SwitchTeamCommand.ExecuteAsync(t1.Id);

        Assert.NotNull(shownMessage);
        Assert.Contains("unsaved changes will be lost", shownMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(t1.Id, vm.Sharing.Teams.ActiveTeamId);
        Assert.DoesNotContain(dirtyNewTab, vm.Tabs.Items);
        Assert.Single(vm.Tabs.Items); // fresh blank tab stays
    }
}
