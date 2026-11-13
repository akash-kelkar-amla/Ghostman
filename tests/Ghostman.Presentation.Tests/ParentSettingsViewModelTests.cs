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

    // Opens the settings of a tree node through its context-menu command; the "dialog" is what the test does to the view model.
    void Edit(object node, Action<ParentSettingsViewModel> dialog)
    {
        vm.ShowParentSettings = dialog;
        vm.Collections.OnSelectionChanged(node);
        vm.Collections.SettingsCommand.Execute(null);
    }

    async Task SendStored()
    {
        vm.Tabs.Open(stored, stored);
        vm.Tabs.Selected.SendCommand.Execute(null);
        for (var i = 0; i < 100 && vm.Tabs.Selected.IsSending; i++) await Task.Delay(10);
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
}
