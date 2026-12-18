using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class TeamsViewModelTests
{
    sealed class FakeSignIn(string? account = "alice@x.com") : ISignIn
    {
        public string? Account { get; set; } = account;
        public string Issuer => "https://issuer.test";
        public string? Subject => "oid-alice";
        public Task<string> TokenAsync() => Task.FromResult("tok");
        public Task SignInAsync() => Task.CompletedTask;
        public void SignOut() { Account = null; }
        public Task SignOutAsync() { Account = null; return Task.CompletedTask; }
        public void Remember(string folder, Ghostman.Core.Storage.IDeviceKeyStore keys) { }
    }

    sealed class FakeSharingClient : ISharingClient
    {
        public bool TeamsEnabled { get; set; } = true;
        public List<TeamInfo> Teams { get; } = new();
        public List<TeamInvitation> TeamInvites { get; } = new();
        public Dictionary<string, List<TeamMember>> MembersByTeam { get; } = new();
        public Dictionary<string, List<TeamRoleInfo>> RolesByTeam { get; } = new();
        public Dictionary<string, List<CollectionTeamShare>> ColTeams { get; } = new();
        public int SyncCount { get; set; }

        public Task<string> CreateAsync(string name) => Task.FromResult("c1");
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => Task.FromResult<IReadOnlyList<SharedCollectionInfo>>([]);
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
        public Task InviteTeamMemberAsync(string teamId, string email)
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
        public Task UpdateTeamMemberRoleAsync(string teamId, string email, string role) => Task.CompletedTask;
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
        public Task ShareCollectionWithTeamAsync(string collectionId, string teamId, string role = "editor")
        {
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
        var signIn = new FakeSignIn();
        var vm = new TeamsViewModel(client, signIn, () => { client.SyncCount++; return Task.CompletedTask; }, e => e.Message);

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
        var vm = new TeamsViewModel(client, new FakeSignIn(), () => { client.SyncCount++; return Task.CompletedTask; }, e => e.Message);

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

        var membership = new SharingMembershipViewModel(client, new FakeSignIn(), () => Task.CompletedTask, e => e.Message, _ => { });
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
        var vm = new TeamsViewModel(client, new FakeSignIn(), () => Task.CompletedTask, e => e.Message);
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
        var vm = new TeamsViewModel(client, new FakeSignIn(), () => Task.CompletedTask, e => e.Message);
        await vm.RefreshStatusAndTeamsAsync();

        vm.NewMemberEmail = invalidEmail;
        await vm.InviteMemberCommand.ExecuteAsync(null);

        Assert.Equal("Enter a valid email address.", vm.DialogMessage);
        Assert.Equal(invalidEmail, vm.NewMemberEmail);
        Assert.Equal(0, client.InviteCount);
    }
}
