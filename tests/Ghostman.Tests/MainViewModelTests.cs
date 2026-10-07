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

    // Makes the save dialog "confirm" with the given choices; returns how many times it was shown.
    static Func<int> Confirm(MainViewModel vm, Action<SaveRequestViewModel>? choose = null)
    {
        var shown = 0;
        vm.AskSaveTarget = d => { shown++; choose?.Invoke(d); return true; };
        return () => shown;
    }

    static AppData WithCollections(params string[] names)
    {
        var data = new AppData();
        foreach (var n in names) data.Collections.Add(new Collection { Name = n });
        return data;
    }

    [Fact]
    public void Save_of_a_new_request_asks_and_stores_it_in_the_chosen_collection()
    {
        var data = WithCollections("one", "two");
        var vm = Vm(data);
        var shown = Confirm(vm, d => { d.Name = "login"; d.SelectedCollection = data.Collections[1]; });
        vm.Editor.Url = "http://x/1";

        vm.SaveCommand.Execute(null);

        Assert.Equal(1, shown());
        Assert.Empty(data.Collections[0].Requests);
        var saved = data.Collections[1].Requests.Single();
        Assert.Equal("login", saved.Name);
        Assert.Equal("http://x/1", saved.Url);
        Assert.Same(saved, vm.Tabs.Selected.Origin);
        Assert.Equal("login", vm.Editor.Name);
    }

    [Fact]
    public void Save_of_an_already_saved_request_overwrites_without_asking()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "r");
        vm.Editor.Url = "http://x/1";
        vm.SaveCommand.Execute(null);

        vm.Editor.Url = "http://x/2";
        vm.SaveCommand.Execute(null);

        Assert.Equal(1, shown());
        Assert.Equal("http://x/2", data.Collections[0].Requests.Single().Url);
    }

    [Fact]
    public void SaveAs_always_asks_and_adds_a_second_entry()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "r");
        vm.Editor.Url = "http://x/1";
        vm.SaveCommand.Execute(null);

        vm.SaveAsCommand.Execute(null);

        Assert.Equal(2, shown());
        Assert.Equal(2, data.Collections[0].Requests.Count);
    }

    [Fact]
    public void Cancelling_the_dialog_saves_nothing()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        vm.AskSaveTarget = _ => false;

        vm.SaveCommand.Execute(null);

        Assert.Empty(data.Collections[0].Requests);
        Assert.Null(vm.Tabs.Selected.Origin);
    }

    [Fact]
    public void Save_without_a_view_does_nothing()
    {
        var data = WithCollections("one");

        Vm(data).SaveCommand.Execute(null);

        Assert.Empty(data.Collections[0].Requests);
    }

    [Fact]
    public void A_new_collection_name_creates_the_collection_and_saves_into_it()
    {
        var data = new AppData();
        var vm = Vm(data);
        Confirm(vm, d => { d.Name = "login"; d.NewCollectionName = " Auth "; });

        vm.SaveCommand.Execute(null);

        var created = data.Collections.Single();
        Assert.Equal("Auth", created.Name);
        Assert.Equal("login", created.Requests.Single().Name);
    }

    [Fact]
    public void Dialog_is_prefilled_with_name_or_url_and_the_current_collection()
    {
        var data = WithCollections("one", "two");
        var vm = Vm(data);
        vm.Collections.OnSelectionChanged(data.Collections[1]);
        vm.Editor.Url = "http://x/1";
        SaveRequestViewModel? seen = null;
        vm.AskSaveTarget = d => { seen = d; return false; };

        vm.SaveCommand.Execute(null);

        Assert.Equal("http://x/1", seen!.Name);
        Assert.Same(data.Collections[1], seen.SelectedCollection);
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

    // ---- save / export response ----

    static async Task SendOne(MainViewModel vm, string url = "http://x.test/a")
    {
        vm.Editor.Url = url;
        vm.Tabs.Selected.SendCommand.Execute(null);
        await Task.Delay(150);
    }

    [Fact]
    public async Task Save_response_on_a_stored_request_updates_only_the_response()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "r");
        vm.Editor.Url = "http://x.test/saved";
        vm.SaveCommand.Execute(null);
        await SendOne(vm, "http://x.test/edited-not-saved");

        vm.SaveResponseCommand.Execute(null);

        Assert.Equal(1, shown());                                   // no second dialog
        var stored = data.Collections[0].Requests.Single();
        Assert.Equal("ok", stored.SavedResponse!.Body);
        Assert.Equal("http://x.test/saved", stored.Url);            // unsaved URL edit not persisted
        Assert.Equal("Response saved with the request.", vm.Response.Notice);
    }

    [Fact]
    public async Task Save_response_on_an_unstored_request_runs_the_save_dialog_first()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "r");
        await SendOne(vm);

        vm.SaveResponseCommand.Execute(null);

        Assert.Equal(1, shown());
        Assert.Equal("ok", data.Collections[0].Requests.Single().SavedResponse!.Body);
    }

    [Fact]
    public async Task Cancelling_the_dialog_discards_the_attached_response()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        vm.AskSaveTarget = _ => false;
        await SendOne(vm);

        vm.SaveResponseCommand.Execute(null);

        Assert.Null(vm.Editor.Request.SavedResponse);
        Assert.Empty(data.Collections[0].Requests);
        Assert.Equal("Response not saved.", vm.Response.Notice);
    }

    [Fact]
    public void Save_response_without_a_response_does_nothing()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm);

        vm.SaveResponseCommand.Execute(null);

        Assert.Equal(0, shown());
        Assert.Empty(data.Collections[0].Requests);
    }

    [Fact]
    public async Task History_entries_never_carry_a_saved_response()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        Confirm(vm, d => d.Name = "r");
        await SendOne(vm);
        vm.SaveResponseCommand.Execute(null);          // request now has a saved response
        await SendOne(vm);                              // sent again

        Assert.All(vm.History.Items, h => Assert.Null(h.SavedResponse));
    }

    [Fact]
    public void Reopening_a_stored_request_shows_its_saved_response()
    {
        var saved = new RequestDef { Name = "a", SavedResponse = new SavedResponse { Status = 200, Reason = "OK", Body = "kept", SavedAt = DateTime.UtcNow } };
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { saved } } } };
        var vm = Vm(data);

        vm.Collections.OnSelectionChanged(saved);

        Assert.Equal("kept", vm.Response.Body);
        Assert.StartsWith("Saved response", vm.Response.Status);
    }

    [Fact]
    public async Task Export_writes_the_body_to_the_chosen_path()
    {
        var vm = Vm();
        await SendOne(vm);
        var path = Path.Combine(Path.GetTempPath(), $"gm-export-{Guid.NewGuid()}.txt");
        string? suggested = null;
        vm.AskExportPath = s => { suggested = s; return path; };

        vm.ExportResponseCommand.Execute(null);

        try
        {
            Assert.Equal("response.txt", suggested);
            Assert.Equal("ok", File.ReadAllText(path));
            Assert.StartsWith("Exported to", vm.Response.Notice);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Export_cancel_and_failure_are_handled()
    {
        var vm = Vm();
        await SendOne(vm);

        vm.AskExportPath = _ => null;
        vm.ExportResponseCommand.Execute(null);
        Assert.Equal("", vm.Response.Notice);

        vm.AskExportPath = _ => Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid(), "f.txt");
        vm.ExportResponseCommand.Execute(null);
        Assert.StartsWith("Export failed", vm.Response.Notice);
    }

    [Fact]
    public void Export_without_a_response_does_nothing()
    {
        var vm = Vm();
        var asked = false;
        vm.AskExportPath = _ => { asked = true; return null; };

        vm.ExportResponseCommand.Execute(null);

        Assert.False(asked);
    }
}
