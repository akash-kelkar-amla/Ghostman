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
        public int SaveCount { get; private set; }
        public AppData Load() => data;
        public void Save(AppData d) => SaveCount++;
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
    public void Editor_settings_default_to_Cascadia_Mono_12_and_wrap_on()
    {
        var vm = Vm();

        Assert.Equal("Cascadia Mono", vm.EditorFont);
        Assert.Equal(12, vm.EditorFontSize);
        Assert.True(vm.WordWrap);
    }

    [Fact]
    public void Editor_settings_edit_the_saved_settings_and_say_so()
    {
        var data = new AppData();
        var vm = Vm(data);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.EditorFont = "Consolas";
        vm.EditorFontSize = 16;
        vm.WordWrap = false;

        Assert.Equal(("Consolas", 16, false), (data.Settings.EditorFont, data.Settings.EditorFontSize, data.Settings.WordWrap));
        Assert.Equal([nameof(vm.EditorFont), nameof(vm.EditorFontSize), nameof(vm.WordWrap)], changes);
    }

    [Theory]
    [InlineData("", "Cascadia Mono")]
    [InlineData("   ", "Cascadia Mono")]
    [InlineData("JetBrains Mono", "JetBrains Mono")]
    public void EditorFont_blank_goes_back_to_the_default(string typed, string expected)
    {
        var vm = Vm();
        vm.EditorFont = "Consolas";

        vm.EditorFont = typed;

        Assert.Equal(expected, vm.EditorFont);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(100, 32)]
    [InlineData(14, 14)]
    public void EditorFontSize_is_kept_between_8_and_32(int typed, int expected)
    {
        var vm = Vm();

        vm.EditorFontSize = typed;

        Assert.Equal(expected, vm.EditorFontSize);
    }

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
        vm.AskSaveTarget = d => { shown++; choose?.Invoke(d); return Task.FromResult(true); };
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
        vm.AskSaveTarget = _ => Task.FromResult(false);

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
        vm.AskSaveTarget = d => { seen = d; return Task.FromResult(false); };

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
        for (var i = 0; i < 500 && (sender.Response.Status == "Sending..." || vm.History.Items.Count == 0); i++)
            await Task.Delay(10);

        Assert.StartsWith("200", sender.Response.Status);
        Assert.Equal("No response yet", other.Response.Status);
        Assert.Single(vm.History.Items);
    }

    [Fact]
    public async Task History_keeps_the_request_as_sent_when_the_tab_is_edited_in_flight()
    {
        var gate = new TaskCompletionSource();
        var vm = Vm(gate: gate.Task);
        var tab = vm.Tabs.Selected;
        tab.Editor.Url = "http://x.test/sent";
        tab.SendCommand.Execute(null);
        tab.Editor.Url = "http://x.test/edited";

        gate.SetResult();
        for (var i = 0; i < 500 && vm.History.Items.Count == 0; i++)
            await Task.Delay(10);

        Assert.Equal("http://x.test/sent", Assert.Single(vm.History.Items).Url);
    }

    // ---- saved responses ----

    // Waits for the send to finish without leaving the calling thread: the collections tree binds to WPF
    // views that must be changed on the thread that created them (in the app that is the UI thread).
    static void SendOne(MainViewModel vm, string url = "http://x.test/a")
    {
        var before = vm.History.Items.Count;
        vm.Editor.Url = url;
        vm.Tabs.Selected.SendCommand.Execute(null);
        Assert.True(SpinWait.SpinUntil(() => vm.History.Items.Count > before, TimeSpan.FromSeconds(5)), "send did not finish");
    }

    static (MainViewModel vm, AppData data) Stored(out Func<int> shown)
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        shown = Confirm(vm, d => d.Name = "r");
        vm.Editor.Url = "http://x.test/saved";
        vm.SaveCommand.Execute(null);
        return (vm, data);
    }

    [Fact]
    public void Saving_responses_on_a_stored_request_appends_each_one()
    {
        var (vm, data) = Stored(out var shown);
        SendOne(vm, "http://x.test/edited-not-saved");

        vm.SaveResponseCommand.Execute(null);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);

        Assert.Equal(1, shown());                                  // dialog only for the request itself
        var stored = data.Collections[0].Requests.Single();
        Assert.Equal(2, stored.SavedResponses.Count);
        Assert.Equal("http://x.test/saved", stored.Url);           // unsaved URL edit not persisted
        Assert.Same(stored.SavedResponses[1], vm.Response.SelectedSaved);
        Assert.StartsWith("Saved as", vm.Response.Notice);
    }

    [Fact]
    public void A_saved_response_cannot_be_saved_twice()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);

        vm.SaveResponseCommand.Execute(null);   // still showing the saved one

        Assert.Single(data.Collections[0].Requests.Single().SavedResponses);
    }

    [Fact]
    public void Save_response_on_an_unstored_request_runs_the_save_dialog_first()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "r");
        SendOne(vm);

        vm.SaveResponseCommand.Execute(null);

        Assert.Equal(1, shown());
        Assert.Equal("ok", data.Collections[0].Requests.Single().SavedResponses.Single().Body);
    }

    [Fact]
    public void Cancelling_the_dialog_saves_neither_request_nor_response()
    {
        var data = WithCollections("one");
        var vm = Vm(data);
        vm.AskSaveTarget = _ => Task.FromResult(false);
        SendOne(vm);

        vm.SaveResponseCommand.Execute(null);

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
    public void Overwriting_the_request_keeps_its_saved_responses()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);

        vm.Editor.Url = "http://x.test/changed";
        vm.SaveCommand.Execute(null);

        var stored = data.Collections[0].Requests.Single();
        Assert.Equal("http://x.test/changed", stored.Url);
        Assert.Single(stored.SavedResponses);
        Assert.Single(vm.Tabs.Selected.SavedResponses);
    }

    [Fact]
    public void History_and_save_as_copies_start_without_saved_responses()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);
        SendOne(vm);

        vm.SaveAsCommand.Execute(null);

        Assert.All(vm.History.Items, h => Assert.Empty(h.SavedResponses));
        Assert.Equal(2, data.Collections[0].Requests.Count);
        Assert.Empty(data.Collections[0].Requests[1].SavedResponses);
    }

    [Fact]
    public void Reopening_a_stored_request_shows_its_latest_saved_response_and_lists_all()
    {
        var saved = new RequestDef { Name = "a" };
        saved.SavedResponses.Add(new SavedResponse { Name = "first", Status = 200, Body = "one", SavedAt = DateTime.UtcNow });
        saved.SavedResponses.Add(new SavedResponse { Name = "second", Status = 200, Body = "two", SavedAt = DateTime.UtcNow });
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { saved } } } };
        var vm = Vm(data);

        vm.Collections.OnSelectionChanged(saved);

        Assert.Equal("two", vm.Response.Body);
        Assert.Equal(2, vm.Tabs.Selected.SavedResponses.Count);
        Assert.Equal("second", vm.Response.SelectedSaved!.Name);
    }

    [Fact]
    public void Rename_changes_the_name_and_refreshes_the_status()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);
        vm.AskRename = current => Task.FromResult<string?>("  happy path ");

        vm.RenameResponseCommand.Execute(null);

        Assert.Equal("happy path", data.Collections[0].Requests[0].SavedResponses.Single().Name);
        Assert.Equal("Renamed.", vm.Response.Notice);
    }

    [Fact]
    public void Rename_cancel_blank_or_unchanged_keeps_the_name()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);
        var original = data.Collections[0].Requests[0].SavedResponses.Single().Name;

        foreach (var answer in new string?[] { null, "   ", original })
        {
            vm.AskRename = _ => Task.FromResult(answer);
            vm.RenameResponseCommand.Execute(null);
            Assert.Equal(original, data.Collections[0].Requests[0].SavedResponses.Single().Name);
        }
    }

    [Fact]
    public void Rename_and_delete_without_a_selected_saved_response_do_nothing()
    {
        var vm = Vm();
        var asked = false;
        vm.AskRename = _ => { asked = true; return Task.FromResult<string?>("x"); };

        vm.RenameResponseCommand.Execute(null);
        vm.DeleteResponseCommand.Execute(null);

        Assert.False(asked);
    }

    [Fact]
    public void Delete_removes_it_and_falls_back_to_the_previous_then_to_empty()
    {
        var (vm, data) = Stored(out _);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);
        SendOne(vm);
        vm.SaveResponseCommand.Execute(null);
        var list = data.Collections[0].Requests[0].SavedResponses;
        var first = list[0];

        vm.DeleteResponseCommand.Execute(null);          // deletes the second (selected)
        Assert.Single(list);
        Assert.Same(first, vm.Response.SelectedSaved);

        vm.DeleteResponseCommand.Execute(null);          // deletes the last one
        Assert.Empty(list);
        Assert.Null(vm.Response.Last);
        Assert.Equal("Saved response deleted.", vm.Response.Notice);
    }

    [Fact]
    public void Export_writes_the_body_to_the_chosen_path()
    {
        var vm = Vm();
        SendOne(vm);
        var path = Path.Combine(Path.GetTempPath(), $"gm-export-{Guid.NewGuid()}.txt");
        string? suggested = null;
        vm.AskExportPath = s => { suggested = s; return Task.FromResult<string?>(path); };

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
    public void Export_cancel_and_failure_are_handled()
    {
        var vm = Vm();
        SendOne(vm);

        vm.AskExportPath = _ => Task.FromResult<string?>(null);
        vm.ExportResponseCommand.Execute(null);
        Assert.Equal("", vm.Response.Notice);

        vm.AskExportPath = _ => Task.FromResult<string?>(Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid(), "f.txt"));
        vm.ExportResponseCommand.Execute(null);
        Assert.StartsWith("Export failed", vm.Response.Notice);
    }

    [Fact]
    public void Export_without_a_response_does_nothing()
    {
        var vm = Vm();
        var asked = false;
        vm.AskExportPath = _ => { asked = true; return Task.FromResult<string?>(null); };

        vm.ExportResponseCommand.Execute(null);

        Assert.False(asked);
    }

    // ---- manage collections ----

    [Fact]
    public void Renaming_a_request_renames_the_open_tab_so_the_next_save_keeps_the_new_name()
    {
        var saved = new RequestDef { Name = "old", Url = "http://x/a" };
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { saved } } } };
        var vm = Vm(data);
        vm.Collections.OnSelectionChanged(saved);
        vm.Collections.AskRename = _ => Task.FromResult<string?>("new");

        vm.Collections.RenameCommand.Execute(null);
        vm.SaveCommand.Execute(null);

        Assert.Equal("new", vm.Editor.Name);
        Assert.Equal("new", data.Collections[0].Requests.Single().Name);
    }

    [Fact]
    public void A_tab_whose_name_was_edited_keeps_its_own_name_when_the_request_is_renamed()
    {
        var saved = new RequestDef { Name = "old", Url = "http://x/a" };
        var data = new AppData { Collections = { new Collection { Name = "c", Requests = { saved } } } };
        var vm = Vm(data);
        vm.Collections.OnSelectionChanged(saved);
        vm.Editor.Name = "my edit";
        vm.Collections.AskRename = _ => Task.FromResult<string?>("new");

        vm.Collections.RenameCommand.Execute(null);

        Assert.Equal("my edit", vm.Editor.Name);
    }

    [Fact]
    public void After_a_move_save_overwrites_in_the_new_collection_without_asking()
    {
        var saved = new RequestDef { Name = "a", Url = "http://x/1" };
        var data = new AppData
        {
            Collections = { new Collection { Name = "from", Requests = { saved } }, new Collection { Name = "to" } }
        };
        var vm = Vm(data);
        var shown = Confirm(vm, d => d.Name = "unexpected");
        vm.Collections.OnSelectionChanged(saved);
        vm.Collections.MoveCommand.Execute(new MoveTarget(data.Collections[1], null, "target"));

        vm.Editor.Url = "http://x/2";
        vm.SaveCommand.Execute(null);

        Assert.Equal(0, shown());
        Assert.Empty(data.Collections[0].Requests);
        Assert.Equal("http://x/2", data.Collections[1].Requests.Single().Url);
    }

    // ---- response viewer wiring ----

    const string JsonBody = "{\"a\":1,\"b\":[2]}";

    static void ShowJson(MainViewModel vm) =>
        vm.Response.Show(new Ghostman.Core.Http.ResponseResult(200, "OK", 1, JsonBody.Length, "", JsonBody, null));

    [Fact]
    public void Export_writes_exactly_what_the_viewer_shows_indented_or_raw()
    {
        var vm = Vm();
        ShowJson(vm);
        var path = Path.Combine(Path.GetTempPath(), $"gm-view-{Guid.NewGuid()}.json");
        vm.AskExportPath = _ => Task.FromResult<string?>(path);
        try
        {
            vm.ExportResponseCommand.Execute(null);
            Assert.Contains("  \"a\": 1", File.ReadAllText(path));   // indented

            vm.Response.ViewMode = ResponseView.Raw;
            vm.ExportResponseCommand.Execute(null);
            Assert.Equal(JsonBody, File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_clipboard_is_wired_to_every_tab_including_ones_opened_later()
    {
        var vm = Vm();
        var copied = new List<string>();
        vm.SetClipboardText = copied.Add;

        ShowJson(vm);
        vm.Response.CopyCommand.Execute(null);           // first tab
        vm.Tabs.NewCommand.Execute(null);
        ShowJson(vm);
        vm.Response.CopyCommand.Execute(null);           // a tab created after the delegate was set

        Assert.Equal(2, copied.Count);
    }

    [Fact]
    public void ToggleSidebarCommand_hides_and_shows_the_sidebar()
    {
        var vm = Vm();
        var changes = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName != null) changes.Add(e.PropertyName); };
        Assert.False(vm.IsSidebarCollapsed);
        Assert.Equal("Hide sidebar", vm.SidebarToggleTooltip);

        vm.ToggleSidebarCommand.Execute(null);
        Assert.True(vm.IsSidebarCollapsed);
        Assert.Equal("Show sidebar", vm.SidebarToggleTooltip);
        Assert.Contains(nameof(vm.SidebarToggleTooltip), changes);

        vm.ToggleSidebarCommand.Execute(null);
        Assert.False(vm.IsSidebarCollapsed);
    }

    [Fact]
    public void TogglePaneLayoutCommand_flips_layout_state()
    {
        var vm = Vm();
        var changes = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName != null) changes.Add(e.PropertyName); };

        Assert.Equal(PaneLayout.Stacked, vm.PaneLayout);
        Assert.False(vm.IsSideBySide);
        Assert.Equal("\uE740", vm.PaneLayoutToggleGlyph);
        Assert.Contains("side-by-side", vm.PaneLayoutToggleTooltip, StringComparison.OrdinalIgnoreCase);

        vm.TogglePaneLayoutCommand.Execute(null);

        Assert.Equal(PaneLayout.SideBySide, vm.PaneLayout);
        Assert.True(vm.IsSideBySide);
        Assert.Equal("\uE799", vm.PaneLayoutToggleGlyph);
        Assert.Contains("stacked", vm.PaneLayoutToggleTooltip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(vm.PaneLayout), changes);
        Assert.Contains(nameof(vm.IsSideBySide), changes);
        Assert.Contains(nameof(vm.PaneLayoutToggleGlyph), changes);
        Assert.Contains(nameof(vm.PaneLayoutToggleTooltip), changes);

        changes.Clear();
        vm.TogglePaneLayoutCommand.Execute(null);

        Assert.Equal(PaneLayout.Stacked, vm.PaneLayout);
        Assert.False(vm.IsSideBySide);
        Assert.Equal("\uE740", vm.PaneLayoutToggleGlyph);
        Assert.Contains(nameof(vm.PaneLayout), changes);
        Assert.Contains(nameof(vm.IsSideBySide), changes);
    }

    [Fact]
    public void CaptureUiState_and_RestoreUiState_round_trip_PaneLayout()
    {
        var appData = new AppData();
        var vm1 = Vm(appData);

        vm1.PaneLayout = PaneLayout.SideBySide;
        vm1.StackedSplitRatio = 0.42;
        vm1.SideBySideSplitRatio = 0.58;
        vm1.CaptureUiState();

        Assert.Equal(PaneLayout.SideBySide, appData.Ui.PaneLayout);
        Assert.Equal(0.42, appData.Ui.StackedSplitRatio);
        Assert.Equal(0.58, appData.Ui.SideBySideSplitRatio);

        var vm2 = Vm(appData);
        vm2.RestoreUiState();

        Assert.Equal(PaneLayout.SideBySide, vm2.PaneLayout);
        Assert.True(vm2.IsSideBySide);
        Assert.Equal(0.42, vm2.StackedSplitRatio);
        Assert.Equal(0.58, vm2.SideBySideSplitRatio);
    }

    [Fact]
    public void Empty_or_corrupted_UiState_defaults_safely_to_Stacked()
    {
        var appDataNull = new AppData { Ui = new UiState { PaneLayout = null! } };
        var vmNull = Vm(appDataNull);
        vmNull.RestoreUiState();
        Assert.Equal(PaneLayout.Stacked, vmNull.PaneLayout);
        Assert.False(vmNull.IsSideBySide);

        var appDataEmpty = new AppData { Ui = new UiState { PaneLayout = "" } };
        var vmEmpty = Vm(appDataEmpty);
        vmEmpty.RestoreUiState();
        Assert.Equal(PaneLayout.Stacked, vmEmpty.PaneLayout);
        Assert.False(vmEmpty.IsSideBySide);

        var appData = new AppData { Ui = new UiState { PaneLayout = "corrupted-value" } };
        var vm = Vm(appData);
        vm.RestoreUiState();

        Assert.Equal(PaneLayout.Stacked, vm.PaneLayout);
        Assert.False(vm.IsSideBySide);

        vm.PaneLayout = "invalid-setting";
        Assert.Equal(PaneLayout.Stacked, vm.PaneLayout);

        vm.PaneLayout = "Side-by-side";
        Assert.Equal(PaneLayout.SideBySide, vm.PaneLayout);
        Assert.True(vm.IsSideBySide);
    }

    [Fact]
    public void Tab_InheritedAuthNote_UpdatesFromUnsavedToSavedInFolder()
    {
        var data = WithCollections("Shop");
        var folder = data.Collections[0].AddFolder("Admin");
        folder.Auth = new AuthDef { Type = AuthType.Basic, User = "root" };

        var vm = Vm(data);
        Assert.Equal("This request is not saved in a collection yet. Inherited authorization will take effect once saved into a collection or folder.", vm.Editor.ParentAuthSummary);

        Confirm(vm, d => { d.Name = "req"; d.SelectedCollection = data.Collections[0]; d.SelectedFolder = d.FolderChoices.First(f => f.Folder == folder); });
        vm.SaveCommand.Execute(null);

        Assert.Equal("Inheriting Basic Auth from folder 'Admin'.", vm.Editor.ParentAuthSummary);
    }

    [Fact]
    public void SaveResponse_Below2Mb_SavesWithoutPrompt()
    {
        var (vm, data) = Stored(out _);
        var prompted = false;
        vm.AskSaveLargeResponse = _ => { prompted = true; return true; };

        // 500 KB response
        var body = new string('a', 500 * 1024);
        vm.Tabs.Selected.Response.Show(new ResponseResult(200, "OK", 1, body.Length, "", body, null));

        vm.SaveResponseCommand.Execute(null);

        Assert.False(prompted);
        Assert.Single(data.Collections[0].Requests.Single().SavedResponses);
        Assert.StartsWith("Saved as", vm.Response.Notice);
    }

    [Fact]
    public void SaveResponse_Above2Mb_PromptsAndCancelsWhenRejected()
    {
        var (vm, data) = Stored(out _);
        double promptedSize = 0;
        vm.AskSaveLargeResponse = sizeMb => { promptedSize = sizeMb; return false; };

        // 3 MB response
        var body = new string('a', 3 * 1024 * 1024);
        vm.Tabs.Selected.Response.Show(new ResponseResult(200, "OK", 1, body.Length, "", body, null));

        vm.SaveResponseCommand.Execute(null);

        Assert.True(promptedSize >= 2.0);
        Assert.Empty(data.Collections[0].Requests.Single().SavedResponses);
        Assert.Equal("Response not saved.", vm.Response.Notice);
    }

    [Fact]
    public void SaveResponse_Above2Mb_PromptsAndSavesWhenAccepted()
    {
        var (vm, data) = Stored(out _);
        double promptedSize = 0;
        vm.AskSaveLargeResponse = sizeMb => { promptedSize = sizeMb; return true; };

        // 3 MB response
        var body = new string('a', 3 * 1024 * 1024);
        vm.Tabs.Selected.Response.Show(new ResponseResult(200, "OK", 1, body.Length, "", body, null));

        vm.SaveResponseCommand.Execute(null);

        Assert.True(promptedSize >= 2.0);
        Assert.Single(data.Collections[0].Requests.Single().SavedResponses);
        Assert.StartsWith("Saved as", vm.Response.Notice);
    }

    [Fact]
    public void Save_OnEnvironmentsTab_PersistsWithoutSaveRequestPopup()
    {
        var data = new AppData();
        var store = new MemoryStore(data);
        var vm = new MainViewModel(store, new RequestExecutor(new HttpClient(new GatedHandler(Task.CompletedTask))));
        var prompted = false;
        vm.AskSaveTarget = _ => { prompted = true; return Task.FromResult(true); };

        vm.Tabs.OpenEnvironments();
        var env = new EnvironmentSet { Name = "Prod" };
        env.Vars.Add(new Variable { Key = "BASE_URL", Value = "https://api.example.com" });
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        var savesBefore = store.SaveCount;

        vm.SaveCommand.Execute(null);

        Assert.False(prompted);
        Assert.Equal(savesBefore + 1, store.SaveCount);
        Assert.Equal(env.Id, data.ActiveEnvId);
    }

    [Fact]
    public void Save_OnSettingsTab_PersistsWithoutSaveRequestPopup()
    {
        var data = new AppData();
        var store = new MemoryStore(data);
        var vm = new MainViewModel(store, new RequestExecutor(new HttpClient(new GatedHandler(Task.CompletedTask))));
        var prompted = false;
        vm.AskSaveTarget = _ => { prompted = true; return Task.FromResult(true); };

        vm.Tabs.OpenSettings();
        vm.Settings.TimeoutSeconds = 45;
        var savesBefore = store.SaveCount;

        vm.SaveCommand.Execute(null);

        Assert.False(prompted);
        Assert.Equal(savesBefore + 1, store.SaveCount);
        Assert.Equal(45, data.Settings.TimeoutSeconds);
    }

    [Fact]
    public void SaveAs_OnNonRequestTabs_DoesNotOpenSaveRequestPopup()
    {
        var vm = Vm();
        var prompted = false;
        vm.AskSaveTarget = _ => { prompted = true; return Task.FromResult(true); };

        vm.Tabs.OpenEnvironments();
        vm.SaveAsCommand.Execute(null);
        Assert.False(prompted);

        vm.Tabs.OpenSettings();
        vm.SaveAsCommand.Execute(null);
        Assert.False(prompted);
    }

    [Fact]
    public void Closing_a_tab_unsubscribes_MainViewModel_from_its_PropertyChanged()
    {
        var data = WithCollections("api", "other-col");
        var stored = new RequestDef { Name = "users", Url = "https://example.test/users" };
        var other = new RequestDef { Name = "other", Url = "https://example.test/other" };
        data.Collections[0].Requests.Add(stored);
        data.Collections[1].Requests.Add(other);
        var vm = Vm(data);

        var tab = vm.Tabs.Open(stored, stored);
        var authSummaryNotifications = 0;
        tab.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RequestEditorViewModel.ParentAuthSummary))
                authSummaryNotifications++;
        };

        // While wired and selected, changing Origin triggers Editor.Origin (1) + FollowSelectedTab (1) = 2.
        tab.Origin = other;
        Assert.Equal(2, authSummaryNotifications);

        tab.CloseCommand.Execute(null);
        Assert.DoesNotContain(tab, vm.Tabs.Items);

        // After closing, MainViewModel's PropertyChanged handler is detached, so only Editor.Origin (1) fires.
        authSummaryNotifications = 0;
        tab.Origin = stored;
        Assert.Equal(1, authSummaryNotifications);
    }
}
