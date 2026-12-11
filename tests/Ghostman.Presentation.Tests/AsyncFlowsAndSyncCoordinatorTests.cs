using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class AsyncFlowsAndSyncCoordinatorTests
{
    sealed class InMemoryStore : IAppDataStore
    {
        public AppData Data { get; }
        public List<string> Backups { get; } = [];
        public InMemoryStore(AppData? data = null) => Data = data ?? new AppData();
        public AppData Load() => Data;
        public void Save(AppData data) { }
        public string? Warning => null;
        public string? Notice => null;
        public bool ReadOnly => false;
        public string? Backup(string? reason = null) { if (reason != null) Backups.Add(reason); return null; }
    }

    sealed class FakeSyncClient : ISharingClient
    {
        public ScopeInfo PersonalWorkspace { get; set; } = new("ws-1", "Personal", 0, true);
        public ChangeSet PreviewResult { get; set; } = new(0, []);
        public ChangeSet SyncResult { get; set; } = new(0, []);
        public Task<ScopeInfo> GetPersonalWorkspaceAsync() => Task.FromResult(PersonalWorkspace);
        public Task<ChangeSet> PullScopeAsync(string scopeId, long since)
            => Task.FromResult(since == 0 ? PreviewResult : SyncResult);
        public Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key)
            => Task.FromResult(new PushResult(1, [], []));
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => Task.FromResult<IReadOnlyList<SharedCollectionInfo>>([]);
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => Task.FromResult<IReadOnlyList<Invitation>>([]);
        public Task<string> CreateAsync(string name) => Task.FromResult("shared-1");
        public Task DeleteAsync(string sharedId) => Task.CompletedTask;
        public Task InviteAsync(string sharedId, string email) => Task.CompletedTask;
        public Task<IReadOnlyList<Member>> MembersAsync(string sharedId) => Task.FromResult<IReadOnlyList<Member>>([]);
        public Task RemoveMemberAsync(string sharedId, string email) => Task.CompletedTask;
        public Task AcceptAsync(string invitationId) => Task.CompletedTask;
        public Task DeclineAsync(string invitationId) => Task.CompletedTask;
        public Task<ChangeSet> PullAsync(string sharedId, long since) => Task.FromResult(new ChangeSet(0, []));
        public Task<PushResult> PushAsync(string sharedId, IReadOnlyList<ItemChange> changes, string key) => Task.FromResult(new PushResult(0, [], []));
        public Task<PushResult?> ReceiptAsync(string sharedId, string key) => Task.FromResult<PushResult?>(null);
    }

    [Fact]
    public async Task Tabs_CloseAllAsync_awaits_ConfirmClose_for_each_dirty_tab_sequentially()
    {
        var vm = new TabsViewModel((_, _) => Task.CompletedTask);
        var first = vm.Selected;
        first.Editor.Url = "https://one.example";
        var second = vm.Open();
        second.Editor.Url = "https://two.example";

        var prompts = new List<string>();
        var pending = new TaskCompletionSource<bool>();
        vm.ConfirmClose = async tab =>
        {
            prompts.Add(tab.Editor.Url);
            if (prompts.Count == 1) return await pending.Task;
            return false;
        };

        var closeTask = vm.CloseAllCommand.ExecuteAsync(null);
        Assert.Single(prompts);
        Assert.Equal(2, vm.Items.Count);

        pending.SetResult(true);
        await closeTask;

        Assert.Equal(["https://one.example", "https://two.example"], prompts);
        Assert.Single(vm.Items);
        Assert.Same(second, vm.Selected);
    }

    [Fact]
    public async Task MainViewModel_SaveAs_Rename_and_Export_await_async_ports_and_mutate_model()
    {
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "API" });
        var vm = new MainViewModel(new InMemoryStore(data), new RequestExecutor(new HttpClient()));
        vm.Editor.Url = "https://api.example.com/users";

        var savePrompted = new TaskCompletionSource<bool>();
        vm.AskSaveTarget = async d =>
        {
            d.Name = "Get Users";
            return await savePrompted.Task;
        };

        var saveTask = vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(vm.Tabs.Selected.Origin);
        savePrompted.SetResult(true);
        await saveTask;

        Assert.NotNull(vm.Tabs.Selected.Origin);
        Assert.Equal("Get Users", vm.Tabs.Selected.Origin!.Name);
        Assert.Single(data.Collections[0].Requests);

        vm.Response.Show(new ResponseResult(200, "OK", 10, 4, "Content-Type: text/plain", "body", null));
        await vm.SaveResponseCommand.ExecuteAsync(null);
        Assert.Single(vm.Tabs.Selected.Origin.SavedResponses);

        vm.AskRename = async _ => { await Task.Yield(); return "Renamed Example"; };
        await vm.RenameResponseCommand.ExecuteAsync(null);
        Assert.Equal("Renamed Example", vm.Tabs.Selected.Origin.SavedResponses[0].Name);

        var exportPath = Path.Combine(Path.GetTempPath(), $"ghostman-export-{Guid.NewGuid():N}.txt");
        try
        {
            vm.AskExportPath = async _ => { await Task.Yield(); return exportPath; };
            await vm.ExportResponseCommand.ExecuteAsync(null);
            Assert.Equal("body", File.ReadAllText(exportPath));
        }
        finally
        {
            if (File.Exists(exportPath)) File.Delete(exportPath);
        }
    }

    [Fact]
    public void SharingViewModel_exponential_backoff_progresses_and_resets()
    {
        using var vm = new SharingViewModel(new System.Collections.ObjectModel.ObservableCollection<Collection>(), null, null);
        Assert.Equal(0, vm.CurrentBackoffSeconds);

        var msg1 = vm.Describe(new HttpRequestException("offline"));
        Assert.Equal("Offline (retrying in 5s)", msg1);
        Assert.Equal(5, vm.CurrentBackoffSeconds);

        vm.Describe(new HttpRequestException("offline"));
        Assert.Equal(10, vm.CurrentBackoffSeconds);

        vm.Describe(new HttpRequestException("offline"));
        Assert.Equal(20, vm.CurrentBackoffSeconds);

        vm.Describe(new HttpRequestException("offline"));
        Assert.Equal(40, vm.CurrentBackoffSeconds);

        vm.Describe(new HttpRequestException("offline"));
        Assert.Equal(60, vm.CurrentBackoffSeconds);

        vm.Describe(new HttpRequestException("offline"));
        Assert.Equal(60, vm.CurrentBackoffSeconds);

        vm.ResetBackoff();
        Assert.Equal(0, vm.CurrentBackoffSeconds);
    }

    [Fact]
    public async Task SharingViewModel_token_leak_check_fails_closed_when_no_prompt_is_wired()
    {
        var col = new Collection { Name = "Shared", SharedId = "s-1" };
        col.Requests.Add(new RequestDef
        {
            Name = "Auth",
            Url = "https://api.example.com",
            Headers = [new KeyValue { Key = "Authorization", Value = "Bearer ghp_1234567890abcdefghijklmnopqrstuvwxyz", Enabled = true }],
        });
        using var vm = new SharingViewModel(new ObservableCollection<Collection>([col]), null, null);

        Assert.Null(vm.AskTokenLeakWarning);
        Assert.True(await vm.ShouldAbortForTokenLeaksAsync(null)); // #228: nobody to ask, so nothing is uploaded
        Assert.False(await NullWorkspacePrompts.Instance.AskTokenLeakWarningAsync([]));
    }

    [Fact]
    public async Task SharingViewModel_token_leak_check_ignores_auth_secrets_that_sync_does_not_send()
    {
        var col = new Collection { Name = "Shared", SharedId = "s-1" };
        col.Requests.Add(new RequestDef
        {
            Name = "Auth",
            Url = "https://api.example.com",
            Auth = new AuthDef { Type = AuthType.Bearer, Token = "ghp_1234567890abcdefghijklmnopqrstuvwxyz" },
        });
        using var vm = new SharingViewModel(new ObservableCollection<Collection>([col]), null, null);
        var asked = false;
        vm.AskTokenLeakWarning = _ => { asked = true; return Task.FromResult(false); };

        Assert.False(await vm.ShouldAbortForTokenLeaksAsync(null));
        Assert.False(asked);
    }

    [Fact]
    public async Task SharingViewModel_token_leak_check_aborts_when_declined_and_skips_repeat_prompt()
    {
        var col = new Collection { Name = "Shared", SharedId = "s-1" };
        col.Requests.Add(new RequestDef
        {
            Name = "Auth",
            Url = "https://api.example.com",
            Headers = [new KeyValue { Key = "Authorization", Value = "Bearer ghp_1234567890abcdefghijklmnopqrstuvwxyz", Enabled = true }],
        });
        using var vm = new SharingViewModel(new System.Collections.ObjectModel.ObservableCollection<Collection>([col]), null, null);

        var prompts = 0;
        vm.AskTokenLeakWarning = leaks =>
        {
            prompts++;
            Assert.NotEmpty(leaks);
            return Task.FromResult(false);
        };

        Assert.True(await vm.ShouldAbortForTokenLeaksAsync(null));
        Assert.True(await vm.ShouldAbortForTokenLeaksAsync(null));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task SharingViewModel_first_sync_keep_local_only_defers_for_session()
    {
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Local" });
        var store = new InMemoryStore(data);
        var client = new FakeSyncClient
        {
            PreviewResult = new ChangeSet(1, [new RemoteItem("c-remote", 1, null, Collection: new CollectionDef("c-remote", "Remote"))]),
        };
        using var vm = new SharingViewModel(data, client, null, store);

        var asked = 0;
        vm.AskFirstSyncAction = () => { asked++; return Task.FromResult(FirstSyncAction.KeepLocalOnly); };

        var first = await vm.SyncPersonalWorkspaceAsync(data, client, store, client.PersonalWorkspace);
        var second = await vm.SyncPersonalWorkspaceAsync(data, client, store, client.PersonalWorkspace);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(1, asked);
        Assert.True(string.IsNullOrEmpty(data.WorkspaceId));
    }

    [Fact]
    public void ConflictResolutionViewModel_resolves_and_restores_versions()
    {
        var data = new AppData();
        var col = new Collection { Name = "Work" };
        data.Collections.Add(col);
        var store = new InMemoryStore(data);
        var syncTriggered = false;
        var vm = new ConflictResolutionViewModel(data, store, () => syncTriggered = true, _ => { });

        var localEnv = new EnvironmentSet { Id = "env-1", Name = "Prod", Revision = 1 };
        var remoteItem = new RemoteItem("env-1", 2, null, UpdatedBy: "bob", Environment: new EnvironmentDef("env-1", "Prod Remote"));
        vm.SetWorkspaceConflicts([new SyncConflict(localEnv, remoteItem)]);

        var item = Assert.Single(vm.Conflicts);
        vm.KeepMineCommand.Execute(item);

        Assert.Empty(vm.Conflicts);
        Assert.True(syncTriggered);
        Assert.Contains("conflict-resolution", store.Backups);
        var recoverable = Assert.Single(vm.RecoverableVersions);
        vm.RestoreVersion(recoverable);
        Assert.Contains(data.Envs, e => e.Name == "Prod Remote (Restored)");
    }
}
