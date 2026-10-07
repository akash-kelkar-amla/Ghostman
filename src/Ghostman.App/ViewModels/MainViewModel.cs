using Ghostman.Mvvm;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>Wires the feature view models together; holds no feature logic itself.</summary>
public class MainViewModel
{
    readonly AppData data;
    readonly IAppDataStore store;
    readonly RequestExecutor executor;

    public MainViewModel(IAppDataStore store, RequestExecutor executor)
    {
        this.store = store;
        this.executor = executor;
        data = store.Load();

        Editor = new();
        Response = new();
        Collections = new(data.Collections);
        History = new(data.History);
        Environments = new(data.Envs, data.ActiveEnv);

        Collections.RequestOpened += Editor.Load;
        History.RequestOpened += r => { Collections.Detach(); Editor.Load(r); };

        SendCommand = new(SendAsync);
        SaveCommand = new(Save);
    }

    public RequestEditorViewModel Editor { get; }
    public ResponseViewModel Response { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand SaveCommand { get; }

    public void Persist()
    {
        data.ActiveEnv = Environments.Selected?.Name ?? "";
        store.Save(data);
    }

    async Task SendAsync()
    {
        var request = Editor.Request;
        Response.Status = "Sending...";
        Response.Show(await executor.ExecuteAsync(request, Environments.Selected));
        History.Add(request.Clone());
    }

    void Save()
    {
        if (!Collections.Save(Editor.Request.Clone())) Response.Status = "Add a collection first.";
    }
}
