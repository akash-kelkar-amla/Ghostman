using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Mock;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>ViewModel for a collection's local mock server tab (ADR 0081).</summary>
public partial class MockServerViewModel : ObservableObject, IDisposable
{
    readonly IMockServer server;
    readonly Action<Action> postToUi;
    readonly Action<Collection>? onStateChanged;

    [ObservableProperty] int port;
    [ObservableProperty] int delayMs;
    [ObservableProperty] bool isRunning;
    [ObservableProperty] string? errorMessage;
    [ObservableProperty] string statusText = "Stopped";

    public MockServerViewModel(
        Collection collection,
        Action<Action>? postToUi = null,
        Action<Collection>? onStateChanged = null,
        Func<Collection, IMockServer>? serverFactory = null)
    {
        Collection = collection;
        this.postToUi = postToUi ?? (action => action());
        this.onStateChanged = onStateChanged;
        server = (serverFactory ?? (c => new MockServer(c)))(collection);
        server.HitRecorded += OnHitRecorded;

        port = collection.Mock?.Port ?? MockConfig.DefaultPort;
        delayMs = collection.Mock?.DelayMs ?? 0;

        StartCommand = new RelayCommand(Start, () => !IsRunning);
        StopCommand = new RelayCommand(Stop, () => IsRunning);
        ReloadCommand = new RelayCommand(Reload);
        ClearLogCommand = new RelayCommand(ClearLog);
        CopyUrlCommand = new RelayCommand(() => CopyToClipboard?.Invoke(Url));
        CreateMockUrlVariableCommand = new RelayCommand(CreateMockUrlVariable);

        RefreshRoutes();
    }

    public Collection Collection { get; }
    public string TargetName => Collection.Name;
    public string Url => $"http://127.0.0.1:{Port}";
    public bool IsNotRunning => !IsRunning;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public ObservableCollection<MockRoute> Routes { get; } = new();
    public ObservableCollection<MockHit> Log { get; } = new();

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand ReloadCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand CopyUrlCommand { get; }
    public RelayCommand CreateMockUrlVariableCommand { get; }

    public Action<string>? CopyToClipboard { get; set; }
    /// <summary>Creates or updates the <c>mockUrl</c> variable in the active environment; returns a status message.</summary>
    public Func<string, string>? SetMockUrlVariable { get; set; }

    partial void OnPortChanged(int value)
    {
        EnsureConfig().Port = value;
        OnPropertyChanged(nameof(Url));
    }

    partial void OnDelayMsChanged(int value)
    {
        var clamped = Math.Max(0, value);
        EnsureConfig().DelayMs = clamped;
        server.DelayMs = clamped;
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotRunning));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        onStateChanged?.Invoke(Collection);
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public void Start()
    {
        ErrorMessage = null;
        if (Port is < 1 or > 65535)
        {
            ErrorMessage = "Port must be between 1 and 65535.";
            StatusText = "Invalid port";
            return;
        }

        try
        {
            RefreshRoutes();
            EnsureConfig();
            server.Start(Port, DelayMs);
            IsRunning = true;
            StatusText = $"Listening on {Url} ({Routes.Count} route(s))";
        }
        catch (Exception ex)
        {
            IsRunning = false;
            ErrorMessage = ex.Message;
            StatusText = "Failed to start";
        }
    }

    public void Stop()
    {
        ErrorMessage = null;
        server.Stop();
        IsRunning = false;
        StatusText = "Stopped";
    }

    public void Reload()
    {
        server.Reload();
        RefreshRoutes();
        if (IsRunning)
            StatusText = $"Listening on {Url} ({Routes.Count} route(s))";
    }

    public void ClearLog()
    {
        server.ClearLog();
        Log.Clear();
    }

    public void RefreshRoutes()
    {
        Routes.Clear();
        foreach (var route in MockMatcher.BuildRoutes(Collection))
            Routes.Add(route);
    }

    void CreateMockUrlVariable()
    {
        if (SetMockUrlVariable == null) return;
        StatusText = SetMockUrlVariable(Url);
    }

    void OnHitRecorded(MockHit hit)
    {
        postToUi(() =>
        {
            Log.Insert(0, hit);
            while (Log.Count > MockServer.MaxLogEntries)
                Log.RemoveAt(Log.Count - 1);
        });
    }

    MockConfig EnsureConfig() => Collection.Mock ??= new MockConfig { Port = Port, DelayMs = DelayMs };

    public void Dispose()
    {
        server.HitRecorded -= OnHitRecorded;
        server.Dispose();
        if (IsRunning) IsRunning = false;
    }
}
