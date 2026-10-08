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
        RestoreUi();

        Collections.RequestOpened += r => Tabs.Open(r, r);
        History.RequestOpened += r => Tabs.Open(r);
        Collections.VariablesImported += Environments.AddImported;
        Collections.RequestRenamed += OnRequestRenamed;

        // Every tab has its own editor and response view; each uses the one file picker and clipboard the view provides.
        foreach (var tab in Tabs.Items) Wire(tab);
        Tabs.Items.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (RequestTabViewModel tab in e.NewItems) Wire(tab);
        };
        Tabs.PropertyChanged += (_, _) => { Raise(nameof(Editor)); Raise(nameof(Response)); };

        SaveCommand = new(Save);
        SaveAsCommand = new(() => SaveAs());
        SaveResponseCommand = new(SaveResponse);
        RenameResponseCommand = new(RenameResponse);
        DeleteResponseCommand = new(DeleteResponse);
        ExportResponseCommand = new(ExportResponse);
    }

    public TabsViewModel Tabs { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand SaveResponseCommand { get; }
    public RelayCommand RenameResponseCommand { get; }
    public RelayCommand DeleteResponseCommand { get; }
    public RelayCommand ExportResponseCommand { get; }

    /// <summary>Set by the view to show the save dialog; returns true when the user confirmed.</summary>
    public Func<SaveRequestViewModel, bool>? AskSaveTarget { get; set; }

    /// <summary>Set by the view: lets the user pick a file to upload in a form-data field; null when cancelled.</summary>
    public Func<string?>? AskFilePath { get; set; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? SetClipboardText { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the chosen path or null.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>Set by the view to ask for a new name; takes the current name, returns the new one or null.</summary>
    public Func<string, string?>? AskRename { get; set; }

    /// <summary>The selected tab's editor and response, so views bind to one shared panel.</summary>
    public RequestEditorViewModel Editor => Tabs.Selected.Editor;
    public ResponseViewModel Response => Tabs.Selected.Response;

    public static ThemeChoice[] Themes { get; } = Enum.GetValues<ThemeChoice>();

    public ThemeChoice Theme
    {
        get => data.Theme;
        set { if (data.Theme == value) return; data.Theme = value; Raise(); }
    }

    public void Persist()
    {
        data.ActiveEnv = Environments.Selected?.Name ?? "";
        CaptureUi();
        store.Save(data);
    }

    // Writes to the tab that sent the request, even if the user has switched tabs meanwhile.
    async Task SendAsync(RequestTabViewModel tab)
    {
        var request = tab.Editor.Request;
        tab.Response.Status = "Sending...";
        tab.Response.Show(await executor.ExecuteAsync(request, Environments.Selected));
        History.Add(request.Clone());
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

    void Wire(RequestTabViewModel tab)
    {
        tab.Editor.AskFilePath = () => AskFilePath?.Invoke();
        tab.Response.CopyToClipboard = text => SetClipboardText?.Invoke(text);
    }

    // A tab editing the renamed request follows the new name; otherwise its next Save would put the old one back.
    void OnRequestRenamed(RequestDef request, string oldName)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Origin == request && t.Editor.Name == oldName))
            tab.Editor.Name = request.Name;
    }

    // Adds the live response to the stored request's saved responses. A request that is not stored yet
    // goes through the save dialog first; cancelling it saves nothing.
    void SaveResponse()
    {
        var tab = Tabs.Selected;
        var response = tab.Response;
        if (!response.CanSave) return;
        var shown = response.Last!;

        if (!Collections.IsStored(tab.Origin) && !SaveAs())
        {
            response.Notice = "Response not saved.";
            return;
        }
        var saved = shown.ToSaved(DateTime.UtcNow);
        tab.Origin!.SavedResponses.Add(saved);
        response.SelectedSaved = saved;
        response.Notice = $"Saved as \"{saved.Name}\".";
    }

    void RenameResponse()
    {
        var response = Tabs.Selected.Response;
        if (response.SelectedSaved is not { } saved) return;
        var name = AskRename?.Invoke(saved.Name)?.Trim();
        if (string.IsNullOrEmpty(name) || name == saved.Name) return;
        saved.Name = name;
        response.Refresh();
        response.Notice = "Renamed.";
    }

    void DeleteResponse()
    {
        var tab = Tabs.Selected;
        if (tab.Response.SelectedSaved is not { } saved || tab.Origin == null) return;
        tab.Origin.SavedResponses.Remove(saved);
        if (tab.Origin.SavedResponses.LastOrDefault() is { } latest) tab.Response.ShowSaved(latest);
        else tab.Response.Clear();
        tab.Response.Notice = "Saved response deleted.";
    }

    void ExportResponse()
    {
        var response = Tabs.Selected.Response;
        if (response.Last is not { IsHttpResponse: true } shown) return;
        var path = AskExportPath?.Invoke(ResponseFile.SuggestedName(shown));
        if (path == null) return;
        try
        {
            ResponseFile.WriteText(path, response.DisplayText);   // what the viewer shows: indented or raw
            response.Notice = $"Exported to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            response.Notice = $"Export failed: {e.Message}";
        }
    }
}
