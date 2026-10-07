using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class MainViewModelTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    class GatedHandler(Task gate) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            await gate;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }

    static MainViewModel Vm(AppData? data = null, Task? gate = null) =>
        new(new MemoryStore(data ?? new()), new RequestExecutor(new HttpClient(new GatedHandler(gate ?? Task.CompletedTask))));

    [Fact]
    public void Editor_and_Response_follow_the_selected_tab()
    {
        var vm = Vm();
        var first = vm.Editor;

        vm.Tabs.NewCommand.Execute(null);

        Assert.NotSame(first, vm.Editor);
        Assert.Same(vm.Tabs.Selected.Editor, vm.Editor);
    }

    [Fact]
    public void Save_links_the_tab_to_the_stored_request_so_the_next_save_overwrites()
    {
        var data = new AppData { Collections = { new Collection { Name = "c" } } };
        var vm = Vm(data);
        vm.Editor.Url = "http://x/1";

        vm.SaveCommand.Execute(null);
        vm.Editor.Url = "http://x/2";
        vm.SaveCommand.Execute(null);

        var saved = data.Collections[0].Requests.Single();
        Assert.Equal("http://x/2", saved.Url);
        Assert.Same(saved, vm.Tabs.Selected.Origin);
    }

    [Fact]
    public void Save_without_a_collection_reports_it_on_that_tab()
    {
        var vm = Vm();

        vm.SaveCommand.Execute(null);

        Assert.Equal("Add a collection first.", vm.Response.Status);
    }

    [Fact]
    public void Opening_a_saved_request_twice_reuses_its_tab()
    {
        var saved = new RequestDef { Name = "a", Url = "u" };
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { saved } } } };
        var vm = Vm(data);

        vm.Collections.OnSelectionChanged(saved);
        var tab = vm.Tabs.Selected;
        vm.Tabs.NewCommand.Execute(null);
        vm.Collections.OnSelectionChanged(saved);

        Assert.Same(tab, vm.Tabs.Selected);
        Assert.Equal(3, vm.Tabs.Items.Count); // blank + saved + new
    }

    [Fact]
    public async Task Response_lands_in_the_sending_tab_even_after_switching()
    {
        var gate = new TaskCompletionSource();
        var vm = Vm(gate: gate.Task);
        var sender = vm.Tabs.Selected;
        sender.Editor.Url = "http://x.test";
        sender.SendCommand.Execute(null);
        vm.Tabs.NewCommand.Execute(null);
        var other = vm.Tabs.Selected;

        gate.SetResult();
        await Task.Delay(200);

        Assert.StartsWith("200", sender.Response.Status);
        Assert.Equal("No response yet", other.Response.Status);
        Assert.Single(vm.History.Items);
    }
}
