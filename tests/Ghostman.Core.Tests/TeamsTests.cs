using System.Net;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;

namespace Ghostman.Tests;

public class TeamsStoreTests
{
    static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");
    static readonly User Bob = new(TestAuth.Issuer, "oid-bob", "Bob@X.com");
    static readonly User Carol = new(TestAuth.Issuer, "oid-carol", "carol@x.com");
    static readonly User UnverifiedBob = new(TestAuth.Issuer, "oid-bob", "bob@x.com", EmailVerified: false);

    static SharedStore Open(StoreLimits? limits = null) => new(null, limits);

    [Fact]
    public async Task Create_and_list_team_sets_creator_as_owner_with_permissions()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "  Platform Squad  ");

        Assert.Equal("Platform Squad", team.Name);
        Assert.Equal("owner", team.Role);
        Assert.NotNull(team.Permissions);
        Assert.Contains("team:delete", team.Permissions);
        Assert.Contains("role:manage_roles", team.Permissions);

        var listed = await s.ListTeams(Alice);
        Assert.Single(listed);
        Assert.Equal(team.Id, listed[0].Id);
        Assert.Empty(await s.ListTeams(Bob));
    }

    [Fact]
    public async Task Non_member_gets_404_no_enumeration()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Secret Team");

        var ex = await Assert.ThrowsAsync<AccessDeniedException>(() => s.TeamMembers(Bob, team.Id));
        Assert.StartsWith("No such", ex.Message);
    }

    [Fact]
    public async Task Verified_invite_flow_binds_seat_and_allows_rename_for_admin()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Core");

        await s.InviteTeamMember(Alice, team.Id, "bob@x.com");
        var membersBefore = await s.TeamMembers(Alice, team.Id);
        Assert.Contains(membersBefore, m => m.Email == "bob@x.com" && m.Role == "invited");

        // Unverified email cannot see or accept invite (ADR 0071 invariant 2)
        Assert.Empty(await s.TeamInvitations(UnverifiedBob));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.AcceptTeamInvitation(UnverifiedBob, team.Id));

        var invites = await s.TeamInvitations(Bob);
        Assert.Single(invites);
        Assert.Equal("Core", invites[0].TeamName);

        await s.AcceptTeamInvitation(Bob, team.Id);
        Assert.Empty(await s.TeamInvitations(Bob));

        var bobTeams = await s.ListTeams(Bob);
        Assert.Single(bobTeams);
        Assert.Equal("member", bobTeams[0].Role);

        // Plain member cannot rename or invite (403)
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.RenameTeam(Bob, team.Id, "Hacked"));
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.InviteTeamMember(Bob, team.Id, "carol@x.com"));

        // Promote Bob to admin -> can rename and invite, cannot delete team
        await s.UpdateTeamMemberRole(Alice, team.Id, "bob@x.com", "admin");
        await s.RenameTeam(Bob, team.Id, "Core Platform");
        Assert.Equal("Core Platform", (await s.ListTeams(Alice))[0].Name);

        await Assert.ThrowsAsync<AccessDeniedException>(() => s.DeleteTeam(Bob, team.Id));
    }

    [Fact]
    public async Task Last_owner_cannot_leave_without_transferring_ownership()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Solo");
        await s.InviteTeamMember(Alice, team.Id, "bob@x.com");
        await s.AcceptTeamInvitation(Bob, team.Id);

        await Assert.ThrowsAsync<InvalidInputException>(() => s.RemoveTeamMember(Alice, team.Id, null));

        // Transfer ownership to Bob -> Alice becomes admin and can now leave
        await s.UpdateTeamMemberRole(Alice, team.Id, "bob@x.com", "owner");
        var bobTeam = Assert.Single(await s.ListTeams(Bob));
        Assert.Equal("owner", bobTeam.Role);

        await s.RemoveTeamMember(Alice, team.Id, null);
        Assert.Empty(await s.ListTeams(Alice));
        Assert.Single(await s.TeamMembers(Bob, team.Id));
    }

    [Fact]
    public async Task Quotas_enforce_max_teams_per_user_and_max_members_per_team()
    {
        var caps = new StoreLimits(5_000_000, 50_000_000, 1_000_000_000, MaxTeamsPerUser: 2, MaxMembersPerTeam: 2);
        var s = Open(caps);

        var t1 = await s.CreateTeam(Alice, "T1");
        await s.CreateTeam(Alice, "T2");
        await Assert.ThrowsAsync<TooLargeException>(() => s.CreateTeam(Alice, "T3"));

        await s.InviteTeamMember(Alice, t1.Id, "bob@x.com");
        await Assert.ThrowsAsync<TooLargeException>(() => s.InviteTeamMember(Alice, t1.Id, "carol@x.com"));
    }

    [Fact]
    public async Task Collection_team_sharing_resolves_effective_role_and_revocation()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Backend");
        await s.InviteTeamMember(Alice, team.Id, "bob@x.com");
        await s.AcceptTeamInvitation(Bob, team.Id);

        var colId = await s.Create(Alice, "Orders API");
        await s.ShareCollectionWithTeam(Alice, colId, team.Id, "viewer");

        // Bob sees collection as viewer with SharedViaTeams
        var bobCols = await s.List(Bob);
        var bobCol = Assert.Single(bobCols);
        Assert.Equal("viewer", bobCol.Role);
        Assert.Equal(["Backend"], bobCol.SharedViaTeams);
        Assert.Contains("collection:read", bobCol.Permissions!);
        Assert.DoesNotContain("collection:push", bobCol.Permissions!);

        // Viewer cannot push (403)
        await Assert.ThrowsAsync<AccessDeniedException>(() =>
            s.Push(Bob, colId, [new ItemChange("r1", 0, new RequestDef { Id = "r1", Name = "Get", Url = "https://x" })]));

        // Upgrade team share to editor -> Bob can push
        await s.ShareCollectionWithTeam(Alice, colId, team.Id, "editor");
        var pushRes = await s.Push(Bob, colId, [new ItemChange("r1", 0, new RequestDef { Id = "r1", Name = "Get", Url = "https://x" })]);
        Assert.Single(pushRes.Accepted);

        // Also invite Bob directly as editor, then remove him from the team -> direct seat preserves access
        await s.Invite(Alice, colId, "bob@x.com");
        await s.Accept(Bob, colId);
        await s.RemoveTeamMember(Alice, team.Id, "bob@x.com");
        Assert.Single(await s.List(Bob));
        Assert.Null((await s.List(Bob))[0].SharedViaTeams);

        // Remove direct seat -> Bob loses access (404 on Pull)
        await s.RemoveMember(Alice, colId, "bob@x.com");
        Assert.Empty(await s.List(Bob));
        var ex = await Assert.ThrowsAsync<AccessDeniedException>(() => s.Pull(Bob, colId, 0));
        Assert.StartsWith("No such", ex.Message);
    }

    [Fact]
    public async Task Custom_roles_with_Casbin_enforce_permissions_and_owner_floor()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "SecOps");
        await s.InviteTeamMember(Alice, team.Id, "bob@x.com");
        await s.AcceptTeamInvitation(Bob, team.Id);

        // Built-in roles cannot be overwritten or assigned reserved permissions
        await Assert.ThrowsAsync<InvalidInputException>(() => s.UpsertTeamRole(Alice, team.Id, "owner", ["team:read"]));
        await Assert.ThrowsAsync<InvalidInputException>(() => s.UpsertTeamRole(Alice, team.Id, "deployer", ["team:delete"]));

        // Create custom role "lead" that can invite members & share collections
        await s.UpsertTeamRole(Alice, team.Id, "lead", ["team:read", "member:invite", "collection:share"]);
        await s.UpdateTeamMemberRole(Alice, team.Id, "bob@x.com", "lead");

        var bobTeam = Assert.Single(await s.ListTeams(Bob));
        Assert.Equal("lead", bobTeam.Role);
        Assert.Contains("member:invite", bobTeam.Permissions!);
        Assert.DoesNotContain("team:delete", bobTeam.Permissions!);

        // Bob can invite Carol, cannot remove Carol
        await s.InviteTeamMember(Bob, team.Id, "carol@x.com");
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.RemoveTeamMember(Bob, team.Id, "carol@x.com"));

        // Deleting custom role reverts Bob to "member"
        await s.DeleteTeamRole(Alice, team.Id, "lead");
        var bobAfter = Assert.Single(await s.ListTeams(Bob));
        Assert.Equal("member", bobAfter.Role);
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.InviteTeamMember(Bob, team.Id, "dave@x.com"));
    }

    [Fact]
    public async Task DeleteAccount_transfers_owned_teams_and_ExportAccount_includes_teams()
    {
        var s = Open();
        var t1 = await s.CreateTeam(Alice, "SharedTeam");
        await s.InviteTeamMember(Alice, t1.Id, "bob@x.com");
        await s.AcceptTeamInvitation(Bob, t1.Id);
        await s.UpdateTeamMemberRole(Alice, t1.Id, "bob@x.com", "admin");

        await s.CreateTeam(Alice, "OrphanTeam");

        var export = await s.ExportAccount(Alice);
        Assert.NotNull(export.Teams);
        Assert.Equal(2, export.Teams!.Count);

        await s.DeleteAccount(Alice);

        // SharedTeam transferred to Bob; OrphanTeam deleted
        var bobTeams = await s.ListTeams(Bob);
        Assert.Single(bobTeams);
        Assert.Equal("SharedTeam", bobTeams[0].Name);
        Assert.Equal("owner", bobTeams[0].Role);
    }

    [Fact]
    public async Task Backup_and_Restore_preserve_teams_shares_and_custom_roles()
    {
        var s1 = Open();
        var team = await s1.CreateTeam(Alice, "BackupTeam");
        await s1.UpsertTeamRole(Alice, team.Id, "reviewer", ["team:read"]);
        var colId = await s1.Create(Alice, "Col");
        await s1.ShareCollectionWithTeam(Alice, colId, team.Id, "editor");

        var tmp = Path.Combine(Path.GetTempPath(), $"ghostman-team-backup-{Guid.NewGuid():N}.json");
        try
        {
            await s1.Backup(tmp);
            var s2 = Open();
            await s2.Restore(tmp);

            var restoredTeams = await s2.ListTeams(Alice);
            Assert.Single(restoredTeams);
            Assert.Equal("BackupTeam", restoredTeams[0].Name);
            Assert.Contains(await s2.TeamRoles(Alice, restoredTeams[0].Id), r => r.Name == "reviewer");
            Assert.Single(await s2.CollectionTeams(Alice, colId));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public async Task List_populates_SharedViaTeamIds_for_team_shared_collections()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Platform");
        var colId = await s.Create(Alice, "Platform API");
        await s.ShareCollectionWithTeam(Alice, colId, team.Id, "editor");

        var list = await s.List(Alice);
        var item = Assert.Single(list);
        Assert.Equal(["Platform"], item.SharedViaTeams);
        Assert.Equal([team.Id], item.SharedViaTeamIds);
    }

    [Fact]
    public async Task TransferTeamOwnership_validates_target_and_swaps_roles_atomically()
    {
        var s = Open();
        var team = await s.CreateTeam(Alice, "Ownership");
        await s.InviteTeamMember(Alice, team.Id, "bob@x.com");
        await s.InviteTeamMember(Alice, team.Id, "carol@x.com");
        await s.AcceptTeamInvitation(Bob, team.Id);

        // Non-member receives 404 (no enumeration)
        var nonMember = await Assert.ThrowsAsync<AccessDeniedException>(() => s.TransferTeamOwnership(Carol, team.Id, "bob@x.com"));
        Assert.StartsWith("No such", nonMember.Message);

        // Non-owner member cannot transfer ownership
        await Assert.ThrowsAsync<AccessDeniedException>(() => s.TransferTeamOwnership(Bob, team.Id, "bob@x.com"));

        // Pending invitation cannot receive ownership
        var pendingEx = await Assert.ThrowsAsync<InvalidInputException>(() => s.TransferTeamOwnership(Alice, team.Id, "carol@x.com"));
        Assert.Contains("pending invitation", pendingEx.Message, StringComparison.OrdinalIgnoreCase);

        // Unknown email rejected
        await Assert.ThrowsAsync<InvalidInputException>(() => s.TransferTeamOwnership(Alice, team.Id, "nobody@x.com"));

        // Self-transfer is an idempotent no-op
        await s.TransferTeamOwnership(Alice, team.Id, "alice@x.com");
        Assert.Equal("owner", (await s.ListTeams(Alice)).Single().Role);

        // Transfer to Bob: Bob becomes owner, Alice becomes admin and can leave
        await s.TransferTeamOwnership(Alice, team.Id, "bob@x.com");
        Assert.Equal("admin", (await s.ListTeams(Alice)).Single().Role);
        Assert.Equal("owner", (await s.ListTeams(Bob)).Single().Role);
        await s.RemoveTeamMember(Alice, team.Id, null);
        Assert.Empty(await s.ListTeams(Alice));
    }
}

public class TeamsHttpTests : IAsyncLifetime
{
    WebApplication app = null!;
    string url = "";
    readonly SyncState syncState = new() { TeamsEnabled = false };
    readonly FakeEmailSender emailSender = new();

    sealed class FakeEmailSender : IInviteEmailSender
    {
        public List<(string To, string TeamName, string InvitedBy)> Sent { get; } = new();
        public Task SendTeamInviteAsync(string toEmail, string teamName, string invitedByEmail, CancellationToken ct = default)
        {
            Sent.Add((toEmail, teamName, invitedByEmail));
            return Task.CompletedTask;
        }
    }

    public async Task InitializeAsync()
    {
        syncState.TeamsUsers.Add("alice@x.com");
        app = ServerApp.Build(["--urls=http://127.0.0.1:0"], new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: syncState,
            emailSender: emailSender);
        await app.StartAsync();
        url = app.Urls.First();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    HttpSharingClient As(string oid, string email) =>
        new(new HttpClient { BaseAddress = new Uri(url) }, () => Task.FromResult($"{oid}|{email}"));

    [Fact]
    public async Task Status_reports_TeamsEnabled_per_caller()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");

        Assert.True((await alice.GetStatusAsync()).TeamsEnabled);
        Assert.False((await bob.GetStatusAsync()).TeamsEnabled);
    }

    [Fact]
    public async Task End_to_end_teams_and_collection_sharing_over_http()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");

        var team = await alice.CreateTeamAsync("HTTP Squad");
        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com");
        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com"); // idempotent retry should not send duplicate email
        var sent = Assert.Single(emailSender.Sent);
        Assert.Equal(("bob@x.com", "HTTP Squad", "alice@x.com"), sent);

        await alice.ResendTeamInviteAsync(team.Id, "bob@x.com");
        Assert.Equal(2, emailSender.Sent.Count);

        var invites = await bob.TeamInvitationsAsync();
        Assert.Single(invites);
        await bob.AcceptTeamInvitationAsync(team.Id);

        var colId = await alice.CreateAsync("Team API");
        await alice.ShareCollectionWithTeamAsync(colId, team.Id, "editor");

        var bobCols = await bob.ListAsync();
        Assert.Single(bobCols);
        Assert.Equal(["HTTP Squad"], bobCols[0].SharedViaTeams);

        await alice.UpsertTeamRoleAsync(team.Id, "maintainer", ["team:read", "team:share", "collection:share"]);
        await alice.UpdateTeamMemberRoleAsync(team.Id, "bob@x.com", "maintainer");
        await bob.RenameTeamAsync(team.Id, "HTTP Squad v2");

        Assert.Equal("HTTP Squad v2", (await alice.ListTeamsAsync())[0].Name);
        await bob.RemoveTeamMemberAsync(team.Id, "me");
        Assert.Empty(await bob.ListTeamsAsync());
    }

    [Fact]
    public async Task ResendTeamInviteAsync_returns_503_when_smtp_not_configured_while_invite_still_succeeds()
    {
        var localSync = new SyncState { TeamsEnabled = false };
        localSync.TeamsUsers.Add("alice@x.com");
        await using var noSmtpApp = ServerApp.Build(["--urls=http://127.0.0.1:0"], new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: localSync);
        await noSmtpApp.StartAsync();

        var alice = new HttpSharingClient(
            new HttpClient { BaseAddress = new Uri(noSmtpApp.Urls.First()) },
            () => Task.FromResult("a|alice@x.com"));

        var team = await alice.CreateTeamAsync("No SMTP Squad");
        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com");

        var ex = await Assert.ThrowsAsync<SharingException>(() => alice.ResendTeamInviteAsync(team.Id, "bob@x.com"));
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, ex.Status);
        Assert.Equal("Email delivery is not configured on this server.", ex.Message);
        Assert.False(ex.IsKillSwitchActive);
    }

    [Fact]
    public async Task ResendTeamInviteAsync_returns_502_when_smtp_send_fails_while_invite_still_succeeds()
    {
        var localSync = new SyncState { TeamsEnabled = false };
        localSync.TeamsUsers.Add("alice@x.com");
        await using var failingApp = ServerApp.Build(["--urls=http://127.0.0.1:0"], new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: localSync,
            emailSender: new FailingEmailSender());
        await failingApp.StartAsync();

        var alice = new HttpSharingClient(
            new HttpClient { BaseAddress = new Uri(failingApp.Urls.First()) },
            () => Task.FromResult("a|alice@x.com"));

        var team = await alice.CreateTeamAsync("Failing SMTP Squad");
        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com");

        var ex = await Assert.ThrowsAsync<SharingException>(() => alice.ResendTeamInviteAsync(team.Id, "bob@x.com"));
        Assert.Equal(System.Net.HttpStatusCode.BadGateway, ex.Status);
        Assert.Equal("Failed to send invitation email. Please try again later.", ex.Message);
    }

    sealed class FailingEmailSender : IInviteEmailSender
    {
        public Task SendTeamInviteAsync(string toEmail, string teamName, string invitedByEmail, CancellationToken ct = default) =>
            throw new EmailDeliveryException("Failed to send invitation email. Please try again later.", 502);
    }

    [Fact]
    public async Task InviteTeamMemberAsync_assigns_role_on_accept_for_builtin_and_custom_roles()
    {
        var localSync = new SyncState { TeamsEnabled = false };
        localSync.TeamsUsers.Add("alice@x.com");
        localSync.TeamsUsers.Add("bob@x.com");
        localSync.TeamsUsers.Add("carol@x.com");
        await using var app = ServerApp.Build(["--urls=http://127.0.0.1:0"], new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: localSync);
        await app.StartAsync();

        var baseUri = new Uri(app.Urls.First());
        var alice = new HttpSharingClient(new HttpClient { BaseAddress = baseUri }, () => Task.FromResult("a|alice@x.com"));
        var bob = new HttpSharingClient(new HttpClient { BaseAddress = baseUri }, () => Task.FromResult("b|bob@x.com"));
        var carol = new HttpSharingClient(new HttpClient { BaseAddress = baseUri }, () => Task.FromResult("c|carol@x.com"));

        var team = await alice.CreateTeamAsync("Role On Invite");
        await alice.UpsertTeamRoleAsync(team.Id, "reviewer", ["team:read"]);

        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com", "admin");
        await alice.InviteTeamMemberAsync(team.Id, "carol@x.com", "reviewer");

        await bob.AcceptTeamInvitationAsync(team.Id);
        await carol.AcceptTeamInvitationAsync(team.Id);

        var members = await alice.TeamMembersAsync(team.Id);
        Assert.Equal("admin", members.Single(m => m.Email == "bob@x.com").Role);
        Assert.Equal("reviewer", members.Single(m => m.Email == "carol@x.com").Role);
    }

    [Fact]
    public void SharingConfig_reads_Sharing_section_from_appsettings_and_environment_override()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ghostman-appsettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "appsettings.json"), """
                {
                  "Sharing": {
                    "Server": "https://prod.example.com"
                  }
                }
                """);
            File.WriteAllText(Path.Combine(dir, "appsettings.Development.json"), """
                {
                  // local dev server
                  "Sharing": {
                    "Server": "http://localhost:5042"
                  }
                }
                """);

            var prod = SharingConfig.LoadFromAppSettings(dir, "Production");
            Assert.NotNull(prod);
            Assert.Equal("https://prod.example.com", prod!.Server);
            Assert.Equal(SharingConfig.Hosted.ClientId, prod.ClientId);

        var dev = SharingConfig.LoadFromAppSettings(dir, "Development");
            Assert.NotNull(dev);
            Assert.Equal("http://localhost:5042", dev!.Server);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Http_transfer_ownership_endpoint_transfers_team_ownership()
    {
        syncState.TeamsEnabled = true;
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");

        var team = await alice.CreateTeamAsync("Handover");
        await alice.InviteTeamMemberAsync(team.Id, "bob@x.com");
        await bob.AcceptTeamInvitationAsync(team.Id);

        await alice.TransferTeamOwnershipAsync(team.Id, "bob@x.com");

        Assert.Equal("admin", (await alice.ListTeamsAsync()).Single().Role);
        Assert.Equal("owner", (await bob.ListTeamsAsync()).Single().Role);
    }
}
