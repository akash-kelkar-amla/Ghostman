using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

public class TeamsDialogTests
{
    sealed class FakeServer : ISharingClient
    {
        public List<SharedCollectionInfo> SharedCols { get; } = new();
        public Task<string> CreateAsync(string name) => Task.FromResult("c1");
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => Task.FromResult<IReadOnlyList<SharedCollectionInfo>>(SharedCols);
        public string? LastInvitedEmail { get; private set; }
        public string? LastInvitedRole { get; private set; }
        public Task InviteTeamMemberAsync(string teamId, string email, string? role = null)
        {
            LastInvitedEmail = email;
            LastInvitedRole = role;
            return Task.CompletedTask;
        }
        public Task InviteAsync(string collectionId, string email) => Task.CompletedTask;
        public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => Task.FromResult<IReadOnlyList<Member>>(CollectionMembers);
        public List<Member> CollectionMembers { get; } = [];
        public Task RemoveMemberAsync(string collectionId, string email) => Task.CompletedTask;
        public Task DeleteAsync(string collectionId) => Task.CompletedTask;
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => Task.FromResult<IReadOnlyList<Invitation>>([]);
        public Task AcceptAsync(string collectionId) => Task.CompletedTask;
        public Task DeclineAsync(string collectionId) => Task.CompletedTask;
        public Task<ChangeSet> PullAsync(string collectionId, long since) => Task.FromResult(new ChangeSet(0, []));
        public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) => Task.FromResult(new PushResult(0, [], []));
        public Task<PushResult?> ReceiptAsync(string collectionId, string key) => Task.FromResult<PushResult?>(null);

        public Task<ServerStatusInfo> GetStatusAsync() => Task.FromResult(new ServerStatusInfo("ok", TeamsEnabled: true));
        public Task<IReadOnlyList<TeamInfo>> ListTeamsAsync() =>
            Task.FromResult<IReadOnlyList<TeamInfo>>(createdTeams.ToList());
        readonly List<TeamInfo> createdTeams = [new("t1", "Platform", "owner", DateTime.UtcNow, "iss|alice", ["team:read", "team:share", "team:delete", "member:invite", "role:manage_roles"])];
        public Task<TeamInfo> CreateTeamAsync(string name)
        {
            var t = new TeamInfo("t-" + (createdTeams.Count + 1), name, "owner", DateTime.UtcNow, "iss|alice", ["team:read", "team:share", "team:delete", "member:invite", "role:manage_roles"]);
            createdTeams.Add(t);
            return Task.FromResult(t);
        }
        public List<TeamMember> Members { get; } = [new("alice@x.com", "owner", DateTime.UtcNow)];
        public Task<IReadOnlyList<TeamMember>> TeamMembersAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamMember>>(Members.ToList());
        public string? LastTransferredTo { get; private set; }
        public Task TransferTeamOwnershipAsync(string teamId, string newOwnerEmail)
        {
            LastTransferredTo = newOwnerEmail;
            var idx = createdTeams.FindIndex(t => t.Id == teamId);
            if (idx >= 0)
                createdTeams[idx] = createdTeams[idx] with { Role = "admin", Permissions = ["team:read", "team:share"] };
            for (var i = 0; i < Members.Count; i++)
            {
                if (Members[i].Role == "owner") Members[i] = Members[i] with { Role = "admin" };
                else if (Members[i].Email == newOwnerEmail) Members[i] = Members[i] with { Role = "owner" };
            }
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<TeamInvitation>> TeamInvitationsAsync() =>
            Task.FromResult<IReadOnlyList<TeamInvitation>>([new("t2", "Mobile", "bob@x.com", DateTime.UtcNow)]);
        readonly List<TeamRoleInfo> createdRoles = [new("owner", ["team:read"], true)];
        public Task<IReadOnlyList<TeamRoleInfo>> TeamRolesAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamRoleInfo>>(createdRoles.ToList());
        public Task UpsertTeamRoleAsync(string teamId, string roleName, IReadOnlyList<string> permissions)
        {
            createdRoles.RemoveAll(r => r.Name == roleName);
            createdRoles.Add(new TeamRoleInfo(roleName, permissions.ToList(), false));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<CollectionTeamShare>> CollectionTeamsAsync(string collectionId) =>
            Task.FromResult<IReadOnlyList<CollectionTeamShare>>(SharedWithTeam ? [new(collectionId, "t1", "Platform", "editor", "alice@x.com", DateTime.UtcNow)] : []);
        public bool SharedWithTeam { get; init; } = true;
    }

    [AvaloniaFact]
    public async Task TeamsView_renders_teams_invitations_and_create_team_flow()
    {
        var vm = new TeamsViewModel(new FakeServer(), new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();
        var view = new TeamsView { DataContext = vm };
        var host = new Window { Width = 900, Height = 640, Content = view };
        host.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Platform");
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Mobile");

            var newBtn = view.FindControl<Button>("NewTeamButton")!;
            newBtn.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsCreatingTeam);

            var box = view.FindControl<TextBox>("NewTeamNameBox")!;
            var btn = view.FindControl<Button>("CreateTeamButton")!;
            box.Text = "QA Squad";
            Dispatcher.UIThread.RunJobs();
            Assert.True(btn.Command!.CanExecute(null));
            btn.Command.Execute(null);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.IsCreatingTeam);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "QA Squad");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task TeamsView_organizes_details_into_members_and_settings_tabs()
    {
        var vm = new TeamsViewModel(new FakeServer(), new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();
        var view = new TeamsView { DataContext = vm };
        var host = new Window { Width = 900, Height = 640, Content = view };
        host.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var tabs = view.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
            Assert.NotNull(tabs);
            var headers = tabs!.Items.OfType<TabItem>().Select(t => t.Header?.ToString()).ToList();
            Assert.Equal(["Members", "Settings"], headers);

            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "alice@x.com");
            Assert.NotNull(view.FindControl<ComboBox>("MemberRoleBox"));
            Assert.Null(view.FindControl<ListBox>("TeamRoleList"));

            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(view.FindControl<TextBox>("RenameTeamBox"));
            Assert.NotNull(view.FindControl<Button>("DeleteTeamButton"));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task ShareDialog_renders_teams_section_when_enabled()
    {
        var col = new Collection { Name = "Orders", SharedId = "col-1" };
        var membership = new SharingMembershipViewModel(new FakeServer(), new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, _ => { })
        {
            TeamsEnabled = true
        };
        membership.UpdateVisibleState([new SharedCollectionInfo("col-1", "Orders", "owner", ["Platform"])], [], [col]);
        membership.PrepareOpen(col);

        var dlg = new ShareDialog(membership);
        dlg.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var panel = dlg.FindControl<StackPanel>("TeamsSharePanel");
            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.Contains(dlg.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Platform");
        }
        finally
        {
            dlg.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("owner", new[] { "bob@x.com" }, true)]
    [InlineData("editor", new string[0], false)]
    public async Task ShareDialog_offers_only_the_removals_the_server_allows(string role, string[] removable, bool canShareWithTeam)
    {
        var server = new FakeServer();
        server.CollectionMembers.AddRange([new("alice@x.com", "owner"), new("bob@x.com", "invited")]);
        var col = new Collection { Name = "Orders", SharedId = "col-1" };
        var membership = new SharingMembershipViewModel(server, new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, _ => { });
        membership.UpdateVisibleState([new SharedCollectionInfo("col-1", "Orders", role)], [], [col]);
        membership.PrepareOpen(col);

        var dlg = new ShareDialog(membership);
        dlg.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var shown = dlg.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.Equal(removable, shown.Where(b => b.Name == "RemoveMemberButton").Select(b => ((Member)b.DataContext!).Email));
            Assert.Equal(canShareWithTeam, shown.Any(b => b.Name == "UnshareTeamButton"));
            Assert.Equal(canShareWithTeam, shown.Any(b => b.Name == "ShareWithTeamButton"));
            Assert.Equal(role == "owner", shown.Any(b => b.Name == "StopSharingButton"));
            Assert.Equal(role != "owner", shown.Any(b => b.Name == "LeaveButton"));
        }
        finally
        {
            dlg.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true, false, false, "MakeLocalButton")]
    [InlineData(true, true, false, "StopSharingButton")]
    [InlineData(true, false, true, "StopSharingButton")]
    [InlineData(false, false, false, null)]
    public async Task ShareDialog_offers_Stop_sharing_only_when_someone_else_has_access(bool onServer, bool invited, bool team, string? expected)
    {
        var server = new FakeServer { SharedWithTeam = team };
        server.CollectionMembers.Add(new("alice@x.com", "owner"));
        if (invited) server.CollectionMembers.Add(new("bob@x.com", "invited"));
        var col = new Collection { Name = "Orders", SharedId = onServer ? "col-1" : null };
        var membership = new SharingMembershipViewModel(server, new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, _ => { });
        if (onServer) membership.UpdateVisibleState([new SharedCollectionInfo("col-1", "Orders", "owner")], [], [col]);
        membership.PrepareOpen(col);

        var dlg = new ShareDialog(membership);
        dlg.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            string?[] Shown() => dlg.GetVisualDescendants().OfType<Button>()
                .Where(b => b is { IsEffectivelyVisible: true, Name: "StopSharingButton" or "MakeLocalButton" }).Select(b => b.Name).ToArray();
            Assert.Equal(expected == null ? [] : [expected], Shown());

            if (!onServer) return;
            await membership.StopSharingCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(col.IsShared);
            Assert.Empty(Shown());
        }
        finally
        {
            dlg.Close();
        }
    }

    [AvaloniaFact]
    public async Task SettingsView_manages_per_team_roles_and_keeps_assignment_in_teams()
    {
        var server = new FakeServer();
        var signIn = new SharingAccountTests.FakeSignIn("alice@x.com");
        var vm = new MainViewModel(
            new JsonAppDataStore(TestShell.ScratchDataPath(), TestShell.DeviceKey),
            new Ghostman.Core.Http.RequestExecutor(),
            sharingClient: server,
            signIn: signIn,
            updateChecker: TestShell.NoUpdates.Instance);
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        var settingsView = new SettingsView { DataContext = vm };
        var host = new Window { Width = 900, Height = 640, Content = settingsView };
        host.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var categories = settingsView.FindControl<TabControl>("Categories")!;
            var rolesTab = settingsView.FindControl<TabItem>("RolesCategory")!;
            categories.SelectedItem = rolesTab;
            Dispatcher.UIThread.RunJobs();

            var teamPicker = settingsView.FindControl<ComboBox>("RoleTeamPicker")!;
            Assert.Same(vm.Sharing.Teams.Teams[0], teamPicker.SelectedItem);
            Assert.NotNull(settingsView.FindControl<ListBox>("TeamRoleList"));

            var roleNameBox = settingsView.FindControl<TextBox>("NewRoleNameBox")!;
            var saveRoleButton = settingsView.FindControl<Button>("SaveTeamRoleButton")!;
            roleNameBox.Text = "reviewer";
            vm.Sharing.Teams.RolePermissionChoices[0].IsSelected = true;
            Dispatcher.UIThread.RunJobs();

            Assert.True(saveRoleButton.Command!.CanExecute(null));
            saveRoleButton.Command.Execute(null);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(vm.Sharing.Teams.Roles, r => r.Name == "reviewer");
            Assert.Contains("reviewer", vm.Sharing.Teams.AssignableMemberRoles);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task TeamsView_allows_choosing_role_when_inviting_member()
    {
        var server = new FakeServer();
        var vm = new TeamsViewModel(server, new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true));
        await vm.RefreshStatusAndTeamsAsync();
        var view = new TeamsView { DataContext = vm };
        var host = new Window { Width = 900, Height = 640, Content = view };
        host.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var roleBox = view.FindControl<ComboBox>("InviteMemberRoleBox")!;
            Assert.True(roleBox.IsVisible);
            roleBox.SelectedItem = "admin";
            view.FindControl<TextBox>("InviteTeamMemberBox")!.Text = "newuser@x.com";
            Dispatcher.UIThread.RunJobs();

            var inviteBtn = view.FindControl<Button>("InviteTeamMemberButton")!;
            Assert.True(inviteBtn.Command!.CanExecute(null));
            inviteBtn.Command.Execute(null);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("newuser@x.com", server.LastInvitedEmail);
            Assert.Equal("admin", server.LastInvitedRole);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_TeamSwitcher_switches_active_team_live_and_updates_account_menu()
    {
        var server = new FakeServer();
        server.SharedCols.Add(new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, ["t1"]));
        await server.CreateTeamAsync("Mobile");
        var data = new AppData();
        var localCol = new Collection { Name = "Personal Col" };
        var teamCol = new Collection { Name = "Platform API", SharedId = "s1" };
        data.Collections.Add(localCol);
        data.Collections.Add(teamCol);

        var store = new TestStore(data);
        var vm = new MainViewModel(store, new Ghostman.Core.Http.RequestExecutor(), server, new SharingAccountTests.FakeSignIn("alice@x.com"));
        vm.Sharing.Membership.UpdateVisibleState(
            [new SharedCollectionInfo("s1", "Platform API", "editor", ["Platform"], null, ["t1"])],
            [],
            data.Collections);
        await vm.Sharing.Teams.RefreshStatusAndTeamsAsync();

        var win = new MainWindow(vm);
        win.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var btn = win.FindControl<Button>("TeamSwitcherButton")!;
            var label = win.FindControl<TextBlock>("TeamSwitcherLabel")!;
            Assert.True(btn.IsVisible);
            Assert.Equal("All workspaces", label.Text);

            var teamFlyout = Assert.IsType<MenuFlyout>(btn.Flyout);
            MainWindow.FillTeamSwitcherMenu(teamFlyout, vm.Sharing.Teams, () => vm.Tabs.OpenTeams());
            var menuItems = teamFlyout.Items.OfType<MenuItem>().ToList();
            MenuIconTests.AllHaveIcons(teamFlyout.Items);
            Assert.Contains(menuItems, i => (string?)i.Header == "✓ All workspaces");
            Assert.Contains(menuItems, i => (string?)i.Header == "Personal");
            Assert.Contains(menuItems, i => (string?)i.Header == "Platform");
            Assert.Contains(menuItems, i => (string?)i.Header == "Mobile");
            Assert.Contains(menuItems, i => (string?)i.Header == "Manage teams");

            // Switch to Platform live
            var platformItem = menuItems.First(i => (string?)i.Header == "Platform");
            platformItem.Command!.Execute(platformItem.CommandParameter);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Platform", label.Text);
            Assert.Equal([teamCol], vm.Collections.VisibleItems);

            // Switch to Personal live
            var personalItem = menuItems.First(i => (string?)i.Header == "Personal");
            personalItem.Command!.Execute(personalItem.CommandParameter);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Personal", label.Text);
            Assert.Equal([localCol], vm.Collections.VisibleItems);

            // Account menu does not include Switch team or Teams
            var acctMenu = new MenuFlyout();
            var profiles = new Profiles(Path.Combine(Path.GetTempPath(), $"ghostman-test-prof-{Guid.NewGuid():N}.json"));
            var accountVm = new AccountViewModel(profiles, null, new SharingAccountTests.FakeSignIn("alice@x.com"), () => new SharingAccountTests.FakeSignIn("alice@x.com"), _ => null!);
            MainWindow.FillAccountMenu(acctMenu, accountVm, vm.Sharing);
            Assert.DoesNotContain(acctMenu.Items.OfType<MenuItem>(), i => i.Name is "SwitchTeamMenuItem" or "TeamsMenuItem");
        }
        finally
        {
            win.Close();
        }
    }

    [AvaloniaFact]
    public async Task TeamsView_settings_shows_transfer_ownership_in_danger_zone()
    {
        var server = new FakeServer();
        var vm = new TeamsViewModel(server, new SharingAccountTests.FakeSignIn("alice@x.com"), () => Task.CompletedTask, e => e.Message, () => Task.FromResult(true))
        {
            ConfirmAsync = _ => Task.FromResult(true)
        };
        await vm.RefreshStatusAndTeamsAsync();
        var view = new TeamsView { DataContext = vm };
        var host = new Window { Width = 900, Height = 640, Content = view };
        host.Show();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        try
        {
            var tabs = view.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 1; // Settings
            Dispatcher.UIThread.RunJobs();

            // Sole owner sees hint when no other accepted members exist
            var hint = view.FindControl<TextBlock>("NoTransferableMembersHint")!;
            Assert.True(hint.IsVisible);

            // Add accepted member and refresh
            server.Members.Add(new("bob@x.com", "member", DateTime.UtcNow));
            await vm.RefreshCommand.ExecuteAsync(null);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            Assert.False(hint.IsVisible);
            var transferBtn = view.FindControl<Button>("TransferOwnershipSettingsButton")!;
            Assert.True(transferBtn.IsVisible);
            Assert.True(transferBtn.Command!.CanExecute(null));

            transferBtn.Command.Execute(null);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("bob@x.com", server.LastTransferredTo);
            Assert.False(vm.CanTransferOwnership);
            Assert.True(vm.CanLeaveTeam);
        }
        finally
        {
            host.Close();
        }
    }

    sealed class TestStore(AppData data) : IAppDataStore
    {
        public bool ReadOnly => false;
        public AppData Load() => data;
        public void Save(AppData d) { }
        public void Backup(string reason) { }
    }
}
