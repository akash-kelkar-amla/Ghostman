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
    sealed class FakeSignIn : ISignIn
    {
        public string? Account => "alice@x.com";
        public string Issuer => "https://issuer.test";
        public string? Subject => "oid-alice";
        public Task<string> TokenAsync() => Task.FromResult("tok");
        public Task SignInAsync() => Task.CompletedTask;
        public void SignOut() { }
        public Task SignOutAsync() => Task.CompletedTask;
        public void Remember(string folder, IDeviceKeyStore keys) { }
    }

    sealed class FakeServer : ISharingClient
    {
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
        public Task<IReadOnlyList<TeamMember>> TeamMembersAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamMember>>([new("alice@x.com", "owner", DateTime.UtcNow)]);
        public Task<IReadOnlyList<TeamInvitation>> TeamInvitationsAsync() =>
            Task.FromResult<IReadOnlyList<TeamInvitation>>([new("t2", "Mobile", "bob@x.com", DateTime.UtcNow)]);
        public Task<IReadOnlyList<TeamRoleInfo>> TeamRolesAsync(string teamId) =>
            Task.FromResult<IReadOnlyList<TeamRoleInfo>>([new("owner", ["team:read"], true)]);
        public Task<IReadOnlyList<CollectionTeamShare>> CollectionTeamsAsync(string collectionId) =>
            Task.FromResult<IReadOnlyList<CollectionTeamShare>>([new(collectionId, "t1", "Platform", "editor", "alice@x.com", DateTime.UtcNow)]);
    }

    [AvaloniaFact]
    public async Task TeamsView_renders_teams_invitations_and_create_team_flow()
    {
        var vm = new TeamsViewModel(new FakeServer(), new FakeSignIn(), () => Task.CompletedTask, e => e.Message);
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
    public async Task TeamsView_organizes_details_into_members_roles_and_settings_tabs()
    {
        var vm = new TeamsViewModel(new FakeServer(), new FakeSignIn(), () => Task.CompletedTask, e => e.Message);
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
            Assert.Equal(["Members", "Roles", "Settings"], headers);

            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "alice@x.com");

            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(view.FindControl<ListBox>("TeamRoleList"));

            tabs.SelectedIndex = 2;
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
        var membership = new SharingMembershipViewModel(new FakeServer(), new FakeSignIn(), () => Task.CompletedTask, e => e.Message, _ => { })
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
}
