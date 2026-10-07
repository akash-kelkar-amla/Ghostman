using System.IO;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>Wires the feature view models together; holds no feature logic itself.</summary>
public class MainViewModel : ObservableObject
{
    readonly AppData data;
    readonly IAppDataStore store;
    readonly RequestExecutor executor;

    public MainViewModel(IAppDataStore store, RequestExecutor executor)
    {
        this.store = store;
        this.executor = executor;
        data = store.Load();

        Tabs = new(SendAsync);
        Collections = new(data.Collections);
        History = new(data.History);
        Environments = new(data.Envs, data.ActiveEnv);

        Collections.RequestOpened += r => Tabs.Open(r, r);
        History.RequestOpened += r => Tabs.Open(r);
        Tabs.PropertyChanged += (_, _) => { Raise(nameof(Editor)); Raise(nameof(Response)); };

        SaveCommand = new(Save);
        SaveAsCommand = new(() => SaveAs());
        SaveResponseCommand = new(SaveResponse);
        ExportResponseCommand = new(ExportResponse);
    }

    public TabsViewModel Tabs { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand SaveResponseCommand { get; }
    public RelayCommand ExportResponseCommand { get; }

    /// <summary>Set by the view to show the save dialog; returns true when the user confirmed.</summary>
    public Func<SaveRequestViewModel, bool>? AskSaveTarget { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the chosen path or null.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>The selected tab's editor and response, so views bind to one shared panel.</summary>
    public RequestEditorViewModel Editor => Tabs.Selected.Editor;
    public ResponseViewModel Response => Tabs.Selected.Response;

    public void Persist()
    {
        data.ActiveEnv = Environments.Selected?.Name ?? "";
        store.Save(data);
    }

    // Writes to the tab that sent the request, even if the user has switched tabs meanwhile.
    async Task SendAsync(RequestTabViewModel tab)
    {
        var request = tab.Editor.Request;
        tab.Response.Status = "Sending...";
        tab.Response.Show(await executor.ExecuteAsync(request, Environments.Selected));
        var entry = request.Clone();
        entry.SavedResponse = null; // history must not show an old saved response
        History.Add(entry);
    }

    // Save overwrites a request that is already stored; otherwise it behaves like Save as.
    void Save()
    {
        var tab = Tabs.Selected;
        var saved = Collections.Overwrite(tab.Editor.Request.Clone(), tab.Origin);
        if (saved != null) tab.Origin = saved;
        else SaveAs();
    }

    /// <returns>True when the request was stored; false when the user cancelled.</returns>
    bool SaveAs()
    {
        var tab = Tabs.Selected;
        var editor = tab.Editor;
        var dialog = new SaveRequestViewModel(Collections.Items, Collections.Current, editor.Name != "" ? editor.Name : editor.Url);
        if (AskSaveTarget?.Invoke(dialog) != true) return false;

        var target = dialog.NewCollectionName.Trim() != "" ? Collections.Create(dialog.NewCollectionName) : dialog.SelectedCollection!;
        editor.Name = dialog.Name.Trim();
        tab.Origin = Collections.AddTo(target, editor.Request.Clone());
        return true;
    }

    // Attaches the shown response to the request. A stored request only gets the response (its other
    // unsaved edits are not saved); a request that is not stored yet goes through the save dialog first.
    void SaveResponse()
    {
        var tab = Tabs.Selected;
        if (tab.Response.Last is not { IsHttpResponse: true } shown) return;

        var request = tab.Editor.Request;
        var previous = request.SavedResponse;
        request.SavedResponse = shown.ToSaved(DateTime.UtcNow);

        if (Collections.IsStored(tab.Origin)) tab.Origin!.SavedResponse = request.SavedResponse;
        else if (!SaveAs())
        {
            request.SavedResponse = previous;
            tab.Response.Notice = "Response not saved.";
            return;
        }
        tab.Response.Notice = "Response saved with the request.";
    }

    void ExportResponse()
    {
        var response = Tabs.Selected.Response;
        if (response.Last is not { IsHttpResponse: true } shown) return;
        var path = AskExportPath?.Invoke(ResponseFile.SuggestedName(shown));
        if (path == null) return;
        try
        {
            ResponseFile.Write(path, shown);
            response.Notice = $"Exported to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            response.Notice = $"Export failed: {e.Message}";
        }
    }
}
