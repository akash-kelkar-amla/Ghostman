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
        SaveAsCommand = new(SaveAs);
    }

    public TabsViewModel Tabs { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }

    /// <summary>Set by the view to show the save dialog; returns true when the user confirmed.</summary>
    public Func<SaveRequestViewModel, bool>? AskSaveTarget { get; set; }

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

    void SaveAs()
    {
        var tab = Tabs.Selected;
        var editor = tab.Editor;
        var dialog = new SaveRequestViewModel(Collections.Items, Collections.Current, editor.Name != "" ? editor.Name : editor.Url);
        if (AskSaveTarget?.Invoke(dialog) != true) return;

        var target = dialog.NewCollectionName.Trim() != "" ? Collections.Create(dialog.NewCollectionName) : dialog.SelectedCollection!;
        editor.Name = dialog.Name.Trim();
        tab.Origin = Collections.AddTo(target, editor.Request.Clone());
    }
}
