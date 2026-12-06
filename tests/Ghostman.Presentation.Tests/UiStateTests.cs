using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class UiStateTests : IDisposable
{
    readonly string path = Path.Combine(Path.GetTempPath(), $"ghostman-ui-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(path);

    MainViewModel Start() => new(new JsonAppDataStore(path, TestKeys.Fixed), new RequestExecutor(new HttpClient()));

    [Fact]
    public void Tabs_filter_view_mode_and_window_survive_a_restart()
    {
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "c", Requests = { new RequestDef { Name = "a", Url = "http://a" }, new RequestDef { Name = "b", Url = "http://b" } } });
        new JsonAppDataStore(path, TestKeys.Fixed).Save(data);

        var vm = Start();
        vm.Tabs.Open(vm.Collections.Items[0].Requests[1], vm.Collections.Items[0].Requests[1]);
        vm.Editor.Url = "http://edited";
        vm.Response.ViewMode = ResponseView.Raw;
        vm.Collections.Filter = "b";
        vm.Window = new() { Left = 10, Top = 20, Width = 900, Height = 600, Maximized = true };
        vm.Persist();

        var again = Start();

        Assert.Equal(2, again.Tabs.Items.Count);
        Assert.Same(again.Tabs.Items[1], again.Tabs.Selected);
        Assert.Equal("http://edited", again.Editor.Url);
        Assert.Same(again.Collections.Items[0].Requests[1], again.Tabs.Selected.Origin);
        Assert.Equal(ResponseView.Raw, again.Response.ViewMode);
        Assert.Equal("b", again.Collections.Filter);
        Assert.Equal(900, again.Window!.Width);
        Assert.True(again.Window.Maximized);
    }

    [Fact]
    public void Restored_edits_are_still_unsaved()
    {
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "c", Requests = { new RequestDef { Url = "http://a" } } });
        new JsonAppDataStore(path, TestKeys.Fixed).Save(data);
        var vm = Start();
        vm.Tabs.Open(vm.Collections.Items[0].Requests[0], vm.Collections.Items[0].Requests[0]);
        vm.Editor.Url = "http://edited";
        vm.Persist();

        Assert.True(Start().Tabs.Selected.IsDirty);
    }

    [Fact]
    public void Old_data_without_ui_state_starts_with_one_blank_tab()
    {
        File.WriteAllText(path, """{"Collections":[],"Envs":[],"History":[],"ActiveEnv":""}""");

        var vm = Start();

        Assert.Single(vm.Tabs.Items);
        Assert.False(vm.Tabs.Selected.IsDirty);
    }

    [Fact]
    public void A_tab_is_dirty_after_an_edit_and_clean_once_saved()
    {
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "c" });
        var vm = new MainViewModel(new JsonAppDataStore(path, TestKeys.Fixed), new RequestExecutor(new HttpClient()));
        vm.AskSaveTarget = d => { d.Name = "r"; d.SelectedCollection = vm.Collections.Items.FirstOrDefault() ?? d.SelectedCollection; d.NewCollectionName = "new"; return Task.FromResult(true); };
        var tab = vm.Tabs.Selected;
        Assert.False(tab.IsDirty);

        tab.Editor.Url = "http://x";
        Assert.True(tab.IsDirty);

        vm.SaveCommand.Execute(null);
        Assert.False(tab.IsDirty);
    }

    [Fact]
    public void Closing_a_dirty_tab_asks_and_can_be_vetoed()
    {
        var vm = new TabsViewModel((_, _) => Task.CompletedTask);
        vm.NewCommand.Execute(null);
        var tab = vm.Selected;
        tab.Editor.Url = "http://x";
        var asked = 0;
        var answer = false;
        vm.ConfirmClose = _ => { asked++; return Task.FromResult(answer); };

        tab.CloseCommand.Execute(null);
        Assert.Equal(2, vm.Items.Count);

        answer = true;
        tab.CloseCommand.Execute(null);
        Assert.Single(vm.Items);
        Assert.Equal(2, asked);
    }

    [Fact]
    public void Closing_a_clean_tab_does_not_ask()
    {
        var vm = new TabsViewModel((_, _) => Task.CompletedTask);
        vm.NewCommand.Execute(null);
        vm.ConfirmClose = _ => throw new InvalidOperationException("should not ask");

        vm.Selected.CloseCommand.Execute(null);

        Assert.Single(vm.Items);
    }
}
