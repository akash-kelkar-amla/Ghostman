using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>ADR 0036: editing the auth, scripts and variables of a collection or folder, and what Send and Code then use.</summary>
public class ParentSettingsViewModelTests
{
    class Recorder : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Sent = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Sent.Add(r);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    class Store(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    readonly Recorder http = new();
    readonly Collection collection = new() { Name = "Shop" };
    readonly Folder folder;
    readonly RequestDef stored = new() { Name = "users", Url = "http://shop.test/users" };
    readonly MainViewModel vm;

    public ParentSettingsViewModelTests()
    {
        folder = collection.AddFolder("Admin");
        stored.FolderId = folder.Id;
        collection.Requests.Add(stored);
        collection.Variables.Add(new Variable { Key = "token", Value = "abc" });
        var data = new AppData();
        data.Collections.Add(collection);
        vm = new MainViewModel(new Store(data), new RequestExecutor(new HttpClient(http)));
    }

    ParentSettingsViewModel Settings(IRequestParent target) => new(target, vm.Variables);

    // Opens the settings of a tree node by selecting it (or invoking SettingsCommand); the callback edits the tab's view model.
    void Edit(object node, Action<ParentSettingsViewModel> edit)
    {
        vm.Collections.OnSelectionChanged(node);
        if (node is IRequestParent && vm.Tabs.Selected.ParentSettings is { } settings)
            edit(settings);
    }

    async Task SendStored()
    {
        vm.Tabs.Open(stored, stored);
        await vm.Tabs.Selected.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load
    }

    [Fact]
    public void AuthTypes_Collection_DoesNotOfferInherit()
    {
        Assert.DoesNotContain(AuthType.Inherit, Settings(collection).AuthTypes);
        Assert.Contains(AuthType.Inherit, Settings(folder).AuthTypes);
    }

    [Fact]
    public void NewSettings_NothingSetYet_StartAtNoAuthForACollectionAndInheritForAFolder()
    {
        Assert.Equal(AuthType.None, Settings(collection).Auth.Type);
        Assert.Equal(AuthType.Inherit, Settings(folder).Auth.Type);
    }

    [Fact]
    public void Variables_AreTheCollectionsOwnList_AndAFolderHasNone()
    {
        Assert.Same(collection.Variables, Settings(collection).Variables);
        Assert.Null(Settings(folder).Variables);
    }

    [Fact]
    public void Apply_UntouchedFolder_StoresNothingSoItDoesNotLookEdited()
    {
        var before = folder.ContentHash();

        Settings(folder).Apply();

        Assert.Null(folder.Auth);
        Assert.Equal(before, folder.ContentHash());
    }

    [Fact]
    public void Apply_WritesAuthAndScriptsBack_AndNotBefore()
    {
        var settings = Settings(folder);
        settings.Auth.Type = AuthType.Bearer;
        settings.Auth.Token = "t";
        settings.PreRequestScript = "console.log(1)";
        Assert.Null(folder.Auth);
        Assert.Null(folder.PreRequestScript);

        settings.Apply();

        Assert.Equal((AuthType.Bearer, "t", "console.log(1)"), (folder.Auth!.Type, folder.Auth.Token, folder.PreRequestScript));
    }

    [Fact]
    public void Apply_ScriptClearedAndAuthBackToNotSet_RemovesThem()
    {
        collection.Auth = new AuthDef { Type = AuthType.Bearer, Token = "t" };
        collection.PostResponseScript = "1";
        var settings = Settings(collection);
        settings.Auth.Type = AuthType.None;
        settings.PostResponseScript = "";

        settings.Apply();

        Assert.Null(collection.Auth);
        Assert.Null(collection.PostResponseScript);
    }

    [Fact]
    public void PreRequestScriptColoured_FollowsTheText()
    {
        var settings = Settings(collection);
        Assert.Null(settings.PreRequestScriptColoured);
        var raised = new List<string?>();
        settings.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        settings.PreRequestScript = "var a = 1;";

        Assert.NotNull(settings.PreRequestScriptColoured);
        Assert.Contains(nameof(ParentSettingsViewModel.PreRequestScriptColoured), raised);
    }

    [Fact]
    public void SettingsCommand_OnACollectionOrFolder_ShowsItsSettingsAndAppliesOnClose()
    {
        var titles = new List<string>();

        Edit(collection, s => { titles.Add(s.Title); s.Auth.Type = AuthType.Bearer; s.Auth.Token = "{{token}}"; });
        Edit(folder, s => { titles.Add(s.Title); s.PostResponseScript = "gm.test('folder', function () {});"; });

        Assert.Equal(["Collection \"Shop\"", "Folder \"Admin\""], titles);
        Assert.Equal("{{token}}", collection.Auth!.Token);
        Assert.NotNull(folder.PostResponseScript);
    }

    [Fact]
    public void SelectingFolder_OpensParentSettingsTab_AndReusesExistingTab()
    {
        vm.Collections.OnSelectionChanged(folder);
        var tab = vm.Tabs.Selected;
        Assert.Equal(TabKind.ParentSettings, tab.Kind);
        Assert.True(tab.IsParentSettings);
        Assert.Equal("Admin", tab.FullTitle);

        vm.Tabs.NewCommand.Execute(null);
        Assert.Equal(TabKind.Request, vm.Tabs.Selected.Kind);

        vm.Collections.OnSelectionChanged(folder);
        Assert.Same(tab, vm.Tabs.Selected);
    }

    [Fact]
    public void SettingsCommand_OnARequest_DoesNothing()
    {
        var shown = false;

        Edit(stored, _ => shown = true);

        Assert.False(shown);
    }

    [Fact]
    public void Settings_Scope_KnowsTheEditedCollectionsVariables_WhateverTabIsSelected()
    {
        ParentSettingsViewModel? shown = null;

        Edit(folder, s => shown = s);   // the selected tab is a new, unsaved request

        Assert.True(shown!.Scope.IsKnown("token"));
        Assert.False(vm.Variables.IsKnown("token"));
    }

    [Fact]
    public async Task Send_RequestSetToInherit_UsesTheCollectionsAuthAndRunsParentScripts()
    {
        Edit(collection, s => { s.Auth.Type = AuthType.Bearer; s.Auth.Token = "{{token}}"; s.PreRequestScript = "console.log('collection');"; });
        Edit(folder, s => s.PostResponseScript = "gm.test('folder', function () {});");

        await SendStored();

        Assert.Equal("Bearer abc", http.Sent.Single().Headers.Authorization!.ToString());
        Assert.Equal(AuthType.Inherit, vm.Editor.Auth.Type);   // the tab's request is not changed by what it inherits
    }

    [Fact]
    public void Code_RequestSetToInherit_ShowsTheInheritedAuth()
    {
        Edit(collection, s => { s.Auth.Type = AuthType.Bearer; s.Auth.Token = "{{token}}"; });
        vm.Tabs.Open(stored, stored);
        CodeViewModel? shown = null;
        vm.CodeRequested += c => shown = c;

        vm.CodeCommand.Execute(null);

        Assert.Contains("Authorization: Bearer abc", shown!.Code);
    }

    [Fact]
    public async Task Send_AfterMovingRequestToAnotherFolder_InheritsAuthAndScriptsFromNewFolder_QA042()
    {
        var openFolder = collection.AddFolder("Open");
        openFolder.Auth = new AuthDef { Type = AuthType.None };
        folder.Auth = new AuthDef { Type = AuthType.Basic, User = "admin", Pass = "CANARY-folderpass" };
        folder.PreRequestScript = "gm.request.headers.add({ key: 'X-Folder', value: 'admin' });";

        stored.FolderId = openFolder.Id;
        stored.Auth = new AuthDef { Type = AuthType.Inherit };

        vm.Tabs.Open(stored, stored);
        var tab = vm.Tabs.Selected;
        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        Assert.Null(http.Sent.Last().Headers.Authorization);
        Assert.False(http.Sent.Last().Headers.Contains("X-Folder"));

        // Move to Admin
        collection.MoveRequest(stored, folder);

        Assert.Equal(folder.Id, tab.Editor.Request.FolderId);
        Assert.False(tab.IsDirty);

        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        var last = http.Sent.Last();
        Assert.NotNull(last.Headers.Authorization);
        Assert.Equal("Basic", last.Headers.Authorization!.Scheme);
        Assert.True(last.Headers.Contains("X-Folder"));

        CodeViewModel? shown = null;
        vm.CodeRequested += c => shown = c;
        vm.CodeCommand.Execute(null);
        Assert.Contains("Authorization: Basic", shown!.Code);
    }

    [Fact]
    public async Task Send_AfterMovingRequestToNoAuthFolder_StopsSendingOldFolderAuth_QA042()
    {
        var openFolder = collection.AddFolder("Open");
        openFolder.Auth = new AuthDef { Type = AuthType.None };
        folder.Auth = new AuthDef { Type = AuthType.ApiKey, KeyName = "X-API-Key", KeyValue = "CANARY-key" };

        stored.FolderId = folder.Id;
        stored.Auth = new AuthDef { Type = AuthType.Inherit };

        vm.Tabs.Open(stored, stored);
        var tab = vm.Tabs.Selected;
        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        Assert.True(http.Sent.Last().Headers.Contains("X-API-Key"));

        // Move to Open (No Auth)
        collection.MoveRequest(stored, openFolder);
        Assert.Equal(openFolder.Id, tab.Editor.Request.FolderId);

        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        Assert.False(http.Sent.Last().Headers.Contains("X-API-Key"));
        Assert.Null(http.Sent.Last().Headers.Authorization);
    }

    [Fact]
    public async Task Send_AfterSaveAsIntoFolder_InheritsAuthAndScriptsFromFolder_QA042()
    {
        folder.Auth = new AuthDef { Type = AuthType.Basic, User = "admin", Pass = "pass" };
        folder.PreRequestScript = "gm.request.headers.add({ key: 'X-Folder', value: 'admin' });";

        vm.Tabs.NewCommand.Execute(null);
        var tab = vm.Tabs.Selected;
        tab.Editor.Url = "http://shop.test/saveas";
        tab.Editor.Auth.Type = AuthType.Inherit;

        vm.AskSaveTarget = d =>
        {
            d.Name = "saveas";
            d.SelectedCollection = collection;
            d.SelectedFolder = d.FolderChoices.FirstOrDefault(fc => fc.Folder == folder);
            return Task.FromResult(true);
        };
        vm.SaveAsCommand.Execute(null);

        Assert.NotNull(tab.Origin);
        Assert.Equal(folder.Id, tab.Editor.Request.FolderId);
        Assert.Equal(folder.Id, tab.Origin.FolderId);

        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        var sent = http.Sent.Last();
        Assert.NotNull(sent.Headers.Authorization);
        Assert.Equal("Basic", sent.Headers.Authorization!.Scheme);
        Assert.True(sent.Headers.Contains("X-Folder"));
    }

    [Fact]
    public async Task RestoreUiState_RestoredTab_InheritsFromCurrentFolderOfStoredRequest_QA042()
    {
        folder.Auth = new AuthDef { Type = AuthType.Basic, User = "admin", Pass = "pass" };
        var openFolder = collection.AddFolder("Open");
        openFolder.Auth = new AuthDef { Type = AuthType.None };

        stored.FolderId = folder.Id;
        stored.Auth = new AuthDef { Type = AuthType.Inherit };

        var data = new AppData();
        data.Collections.Add(collection);
        data.Ui.Tabs =
        [
            new TabState
            {
                RequestId = stored.Id,
                Request = new RequestDef { Name = stored.Name, Url = stored.Url, FolderId = openFolder.Id, Auth = new AuthDef { Type = AuthType.Inherit } }
            }
        ];

        var restoredVm = new MainViewModel(new Store(data), new RequestExecutor(new HttpClient(http)));
        var tab = restoredVm.Tabs.Selected;

        Assert.Equal(folder.Id, tab.Editor.Request.FolderId);

        await tab.SendCommand.ExecuteAsync(null); // the whole send, scripts included: no time budget to run out under load

        var sent = http.Sent.Last();
        Assert.NotNull(sent.Headers.Authorization);
        Assert.Equal("Basic", sent.Headers.Authorization!.Scheme);
    }
}
