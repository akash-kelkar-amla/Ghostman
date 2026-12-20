using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.ViewModels;

public sealed partial class RunnerRequestItem : ObservableObject
{
    [ObservableProperty]
    bool isSelected = true;

    public RunnerRequestItem(RequestDef request) => Request = request;

    public RequestDef Request { get; }
    public string Name => Request.Name;
    public string Method => Request.Method;
}

public sealed class RunnerStepViewModel
{
    public RunnerStepViewModel(RunStepResult step)
    {
        Step = step;
        var tests = new List<ScriptTest>();
        var console = new List<ConsoleLine>();
        if (step.Result.PreRequest is { } pre)
        {
            tests.AddRange(pre.Tests);
            console.AddRange(pre.Console);
        }
        if (step.Result.PostResponse is { } post)
        {
            tests.AddRange(post.Tests);
            console.AddRange(post.Console);
        }
        Tests = tests;
        Console = console;
        PassedCount = tests.Count(t => t.Passed);
        FailedCount = tests.Count(t => !t.Passed);
    }

    public RunStepResult Step { get; }
    public int Iteration => Step.Iteration;
    public int StepIndex => Step.StepIndex;
    public string RequestName => Step.RequestName;
    public string Method => Step.Method;
    public string Url => Step.Url;
    public int Status => Step.Result.Response.Status;
    public string StatusText => Step.Result.Response.IsHttpResponse
        ? $"{Step.Result.Response.Status} {Step.Result.Response.Reason}".Trim()
        : "Error";
    public long ElapsedMs => Step.Result.Response.ElapsedMs;
    public string DurationText => Step.Result.Response.IsHttpResponse ? $"{Step.Result.Response.ElapsedMs} ms" : "—";
    public int PassedCount { get; }
    public int FailedCount { get; }
    public string TestSummary => PassedCount + FailedCount == 0 ? "—" : $"{PassedCount}/{PassedCount + FailedCount} passed";
    public bool HasFailures => FailedCount > 0 || !string.IsNullOrEmpty(Step.Error);
    public string? NextRequestRequested => Step.NextRequestRequested;
    public string? Error => Step.Error;
    public IReadOnlyList<ScriptTest> Tests { get; }
    public IReadOnlyList<ConsoleLine> Console { get; }
    public string ResponseBody => Step.Result.Response.Body;
}

/// <summary>View model for running a collection or folder sequentially (iterations, delay, CSV/JSON data, setNextRequest).</summary>
public sealed partial class CollectionRunnerViewModel : ObservableObject
{
    readonly Func<Collection, IReadOnlyList<RequestDef>, CollectionRunOptions, IProgress<RunStepResult>, CancellationToken, Task<CollectionRunResult>> executeRun;
    IReadOnlyList<IReadOnlyDictionary<string, string>>? dataRows;
    CancellationTokenSource? runCts;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    int iterations = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    int delayMs = 0;

    [ObservableProperty]
    string dataFilePath = "";

    [ObservableProperty]
    string dataSummary = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    string? dataError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    bool isRunning;

    [ObservableProperty]
    string statusText = "Ready";

    [ObservableProperty]
    int totalRequestsRun;

    [ObservableProperty]
    int passedTestsCount;

    [ObservableProperty]
    int failedTestsCount;

    [ObservableProperty]
    long totalDurationMs;

    [ObservableProperty]
    RunnerStepViewModel? selectedResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    RunnerRequestItem? selectedRequest;

    public CollectionRunnerViewModel(
        Collection owner,
        Folder? folder,
        Func<Collection, IReadOnlyList<RequestDef>, CollectionRunOptions, IProgress<RunStepResult>, CancellationToken, Task<CollectionRunResult>> executeRun)
    {
        Owner = owner;
        Folder = folder;
        this.executeRun = executeRun;

        RunCommand = new(RunAsync, CanRun);
        StopCommand = new(Stop, () => IsRunning);
        BrowseDataFileCommand = new(BrowseDataFileAsync);
        ClearDataFileCommand = new(ClearDataFile);
        SelectAllCommand = new(() => SetAllSelected(true));
        DeselectAllCommand = new(() => SetAllSelected(false));
        MoveUpCommand = new(() => MoveSelected(-1), () => CanMoveSelected(-1));
        MoveDownCommand = new(() => MoveSelected(1), () => CanMoveSelected(1));
        ClearResultsCommand = new(ClearResults);

        RefreshRequests();
    }

    public Collection Owner { get; }
    public Folder? Folder { get; }
    public IRequestParent Target => (IRequestParent?)Folder ?? Owner;
    public string TargetName => Folder?.Name ?? Owner.Name;
    public string TargetKind => Folder != null ? "Folder" : "Collection";

    public ObservableCollection<RunnerRequestItem> Requests { get; } = [];
    public ObservableCollection<RunnerStepViewModel> Results { get; } = [];

    public Func<Task<string?>>? AskDataFilePathAsync { get; set; }

    public AsyncRelayCommand RunCommand { get; }
    public RelayCommand StopCommand { get; }
    public AsyncRelayCommand BrowseDataFileCommand { get; }
    public RelayCommand ClearDataFileCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand DeselectAllCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand ClearResultsCommand { get; }

    public void RefreshRequests()
    {
        foreach (var existing in Requests)
            existing.PropertyChanged -= OnRequestItemChanged;
        Requests.Clear();

        foreach (var req in CollectionRunner.CollectRequests(Owner, Folder))
        {
            var item = new RunnerRequestItem(req);
            item.PropertyChanged += OnRequestItemChanged;
            Requests.Add(item);
        }
        SelectedRequest = Requests.FirstOrDefault();
        RunCommand.NotifyCanExecuteChanged();
    }

    bool CanMoveSelected(int delta)
    {
        if (IsRunning || SelectedRequest == null) return false;
        var index = Requests.IndexOf(SelectedRequest);
        var target = index + delta;
        return index >= 0 && target >= 0 && target < Requests.Count;
    }

    void MoveSelected(int delta)
    {
        if (SelectedRequest == null) return;
        var index = Requests.IndexOf(SelectedRequest);
        MoveRequest(index, index + delta);
    }

    public void MoveRequest(int fromIndex, int toIndex)
    {
        if (IsRunning) return;
        if (fromIndex < 0 || fromIndex >= Requests.Count || toIndex < 0 || toIndex >= Requests.Count || fromIndex == toIndex)
            return;
        var item = Requests[fromIndex];
        Requests.Move(fromIndex, toIndex);
        SelectedRequest = item;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    void OnRequestItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunnerRequestItem.IsSelected))
            RunCommand.NotifyCanExecuteChanged();
    }

    bool CanRun() => !IsRunning
        && Requests.Any(r => r.IsSelected)
        && Iterations >= 1
        && DelayMs >= 0
        && string.IsNullOrEmpty(DataError);

    void SetAllSelected(bool selected)
    {
        foreach (var item in Requests) item.IsSelected = selected;
        RunCommand.NotifyCanExecuteChanged();
    }

    async Task BrowseDataFileAsync()
    {
        if (AskDataFilePathAsync == null) return;
        var path = await AskDataFilePathAsync();
        if (!string.IsNullOrWhiteSpace(path))
            LoadDataFile(path);
    }

    public void LoadDataFile(string path)
    {
        DataFilePath = path;
        var parsed = IterationDataParser.ParseFile(path);
        if (parsed.Error != null)
        {
            dataRows = null;
            DataSummary = "";
            DataError = parsed.Error;
        }
        else
        {
            dataRows = parsed.Rows;
            DataError = null;
            DataSummary = $"{parsed.Rows.Count} row(s) loaded ({parsed.Format})";
            Iterations = parsed.Rows.Count;
        }
    }

    public void ClearDataFile()
    {
        DataFilePath = "";
        DataSummary = "";
        DataError = null;
        dataRows = null;
        if (Iterations < 1) Iterations = 1;
    }

    public void ClearResults()
    {
        Results.Clear();
        SelectedResult = null;
        TotalRequestsRun = 0;
        PassedTestsCount = 0;
        FailedTestsCount = 0;
        TotalDurationMs = 0;
        StatusText = "Ready";
    }

    async Task RunAsync()
    {
        var selected = Requests.Where(r => r.IsSelected).Select(r => r.Request).ToList();
        if (selected.Count == 0) return;

        ClearResults();
        IsRunning = true;
        StatusText = $"Running ({Iterations} iteration{(Iterations == 1 ? "" : "s")})...";
        runCts = new CancellationTokenSource();
        var ct = runCts.Token;

        var progress = new SyncOrDirectProgress<RunStepResult>(step =>
        {
            var vm = new RunnerStepViewModel(step);
            Results.Add(vm);
            SelectedResult ??= vm;
            TotalRequestsRun++;
            PassedTestsCount += vm.PassedCount;
            FailedTestsCount += vm.FailedCount;
            StatusText = $"Running iteration {step.Iteration} of {Iterations}: {step.RequestName}...";
        });

        try
        {
            var options = new CollectionRunOptions(Iterations, DelayMs, dataRows);
            var summary = await executeRun(Owner, selected, options, progress, ct);
            TotalRequestsRun = summary.TotalRequests;
            PassedTestsCount = summary.PassedTests;
            FailedTestsCount = summary.FailedTests;
            TotalDurationMs = summary.TotalDurationMs;
            StatusText = summary.Cancelled
                ? $"Stopped after {summary.TotalRequests} request(s) ({summary.PassedTests} passed, {summary.FailedTests} failed)"
                : $"Completed: {summary.TotalRequests} request(s), {summary.PassedTests} passed, {summary.FailedTests} failed ({summary.TotalDurationMs} ms)";
        }
        finally
        {
            runCts.Dispose();
            runCts = null;
            IsRunning = false;
        }
    }

    void Stop() => runCts?.Cancel();

    public void Unhook() => runCts?.Cancel();

    internal sealed class SyncOrDirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        readonly SynchronizationContext? ctx = SynchronizationContext.Current;

        public void Report(T value)
        {
            if (ctx != null && SynchronizationContext.Current != ctx) ctx.Post(_ => handler(value), null);
            else handler(value);
        }
    }
}
