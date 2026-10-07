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
    }

    public TabsViewModel Tabs { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    public RelayCommand SaveCommand { get; }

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

    void Save()
    {
        var tab = Tabs.Selected;
        var saved = Collections.Save(tab.Editor.Request.Clone(), tab.Origin);
        if (saved == null) tab.Response.Status = "Add a collection first.";
        else tab.Origin = saved;
    }
}
