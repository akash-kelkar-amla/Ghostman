using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.ViewModels;

public sealed partial class AiTestRunnerRequestItem : ObservableObject
{
    [ObservableProperty]
    bool isSelected = true;

    public AiTestRunnerRequestItem(RequestDef request) => Request = request;

    public RequestDef Request { get; }
    public string Name => Request.Name;
    public string Method => Request.Method;
    public bool HasTests => !string.IsNullOrWhiteSpace(Request.PostResponseScript);

    public void NotifyTestsChanged() => OnPropertyChanged(nameof(HasTests));
}

/// <summary>
/// ViewModel for generating AI post-response tests across a Collection or Folder and running them (ADR 0088).
/// Combines <see cref="TestSuiteGenerator"/> with <see cref="CollectionRunner"/> execution and live results.
/// </summary>
public sealed partial class AiTestRunnerViewModel : ObservableObject
{
    readonly RequestSettings settings;
    readonly IGeminiClient client;
    readonly Func<Collection, IReadOnlyList<RequestDef>, CollectionRunOptions, IProgress<RunStepResult>, CancellationToken, Task<CollectionRunResult>> executeRun;
    readonly Action? onChanged;
    CancellationTokenSource? activeCts;

    [ObservableProperty]
    string instructions = "";

    [ObservableProperty]
    TestGenerationMode selectedMode = TestGenerationMode.AppendToExisting;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAndRunCommand))]
    int iterations = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAndRunCommand))]
    int delayMs = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(GenerateTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAndRunCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    bool isGenerating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(GenerateTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunTestsCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAndRunCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    bool isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    double progressPercent;

    [ObservableProperty]
    string progressText = "";

    [ObservableProperty]
    string statusText = "Select requests to generate or run tests.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    string errorMessage = "";

    [ObservableProperty]
    int totalRequestsRun;

    [ObservableProperty]
    int passedTestsCount;

    [ObservableProperty]
    int failedTestsCount;

    [ObservableProperty]
    long totalDurationMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRequestPostResponseScript))]
    [NotifyPropertyChangedFor(nameof(HasSelectedRequest))]
    AiTestRunnerRequestItem? selectedRequest;

    [ObservableProperty]
    RunnerStepViewModel? selectedResult;

    public AiTestRunnerViewModel(
        Collection owner,
        Folder? folder,
        RequestSettings settings,
        IGeminiClient? client,
        Func<Collection, IReadOnlyList<RequestDef>, CollectionRunOptions, IProgress<RunStepResult>, CancellationToken, Task<CollectionRunResult>> executeRun,
        Action? onChanged = null)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Folder = folder;
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.client = client ?? new GeminiClient();
        this.executeRun = executeRun ?? throw new ArgumentNullException(nameof(executeRun));
        this.onChanged = onChanged;

        if (Target is INotifyPropertyChanged npc)
            npc.PropertyChanged += OnTargetPropertyChanged;

        GenerateTestsCommand = new(GenerateTestsAsync, () => !IsBusy);
        RunTestsCommand = new(RunTestsAsync, CanRun);
        GenerateAndRunCommand = new(GenerateAndRunAsync, CanRun);
        CancelCommand = new(() => activeCts?.Cancel(), () => IsBusy);
        SelectAllCommand = new(() => SetAllSelected(true));
        DeselectAllCommand = new(() => SetAllSelected(false));
        ClearResultsCommand = new(ClearResults);
        RefreshCommand = new(RefreshRequests);

        RefreshRequests();
    }

    public Collection Owner { get; }
    public Folder? Folder { get; }
    public IRequestParent Target => (IRequestParent?)Folder ?? Owner;
    public string TargetName => Target.Name;
    public string TargetKind => Folder != null ? "Folder" : "Collection";
    public string ScopeLabel => Folder != null ? $"Folder: {Folder.Name}" : $"Collection: {Owner.Name}";

    public static IReadOnlyList<TestGenerationMode> GenerationModes { get; } =
        Enum.GetValues<TestGenerationMode>();

    public bool IsBusy => IsGenerating || IsRunning;
    public bool IsNotBusy => !IsBusy;
    public bool IsProgressIndeterminate => IsRunning || (IsGenerating && ProgressPercent <= 0);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasApiKey => !string.IsNullOrEmpty(GeminiClient.ResolveApiKey(settings));
    public bool HasSelectedRequest => SelectedRequest != null;

    public string SelectedRequestPostResponseScript
    {
        get => SelectedRequest?.Request.PostResponseScript ?? "";
        set
        {
            if (SelectedRequest == null) return;
            var normalized = string.IsNullOrEmpty(value) ? "" : value;
            if (SelectedRequest.Request.PostResponseScript == normalized) return;
            SelectedRequest.Request.PostResponseScript = normalized;
            SelectedRequest.NotifyTestsChanged();
            OnPropertyChanged();
            onChanged?.Invoke();
        }
    }

    public ObservableCollection<AiTestRunnerRequestItem> Requests { get; } = [];
    public ObservableCollection<RunnerStepViewModel> Results { get; } = [];

    public AsyncRelayCommand GenerateTestsCommand { get; }
    public AsyncRelayCommand RunTestsCommand { get; }
    public AsyncRelayCommand GenerateAndRunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand DeselectAllCommand { get; }
    public RelayCommand ClearResultsCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public void RefreshRequests()
    {
        var previousSelectedIds = Requests.Where(r => r.IsSelected).Select(r => r.Request.Id).ToHashSet();
        var hadAny = Requests.Count > 0;
        var currentSelectedId = SelectedRequest?.Request.Id;

        Requests.Clear();
        foreach (var req in CollectionRunner.CollectRequests(Owner, Folder))
        {
            var item = new AiTestRunnerRequestItem(req)
            {
                IsSelected = !hadAny || previousSelectedIds.Contains(req.Id),
            };
            item.PropertyChanged += OnRequestItemPropertyChanged;
            Requests.Add(item);
        }

        SelectedRequest = Requests.FirstOrDefault(r => r.Request.Id == currentSelectedId) ?? Requests.FirstOrDefault();
        OnPropertyChanged(nameof(HasApiKey));
        OnPropertyChanged(nameof(TargetName));
        OnPropertyChanged(nameof(ScopeLabel));
        RunTestsCommand.NotifyCanExecuteChanged();
        GenerateAndRunCommand.NotifyCanExecuteChanged();
    }

    public void Unhook()
    {
        activeCts?.Cancel();
        if (Target is INotifyPropertyChanged npc)
            npc.PropertyChanged -= OnTargetPropertyChanged;
        foreach (var item in Requests)
            item.PropertyChanged -= OnRequestItemPropertyChanged;
    }

    void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IRequestParent.Name) or "" or null)
        {
            OnPropertyChanged(nameof(TargetName));
            OnPropertyChanged(nameof(ScopeLabel));
        }
    }

    void OnRequestItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AiTestRunnerRequestItem.IsSelected))
        {
            RunTestsCommand.NotifyCanExecuteChanged();
            GenerateAndRunCommand.NotifyCanExecuteChanged();
        }
    }

    bool CanRun() => !IsBusy && Iterations >= 1 && DelayMs >= 0 && Requests.Any(r => r.IsSelected);

    void SetAllSelected(bool selected)
    {
        foreach (var item in Requests)
            item.IsSelected = selected;
    }

    void ClearResults()
    {
        Results.Clear();
        SelectedResult = null;
        TotalRequestsRun = 0;
        PassedTestsCount = 0;
        FailedTestsCount = 0;
        TotalDurationMs = 0;
        StatusText = "Ready";
    }

    async Task<bool> GenerateTestsCoreAsync()
    {
        if (IsBusy) return false;
        ErrorMessage = "";

        var selected = Requests.Where(r => r.IsSelected).Select(r => r.Request).ToList();
        if (selected.Count == 0)
        {
            ErrorMessage = "Select at least one request to generate tests.";
            return false;
        }

        var apiKey = GeminiClient.ResolveApiKey(settings);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            var descriptor = AiProviderFactory.Describe(settings.Ai?.ActiveProvider ?? AiProviderKind.Gemini);
            var envHint = string.IsNullOrEmpty(descriptor.ApiKeyEnvVar) ? "" : $" or set {descriptor.ApiKeyEnvVar}";
            ErrorMessage = $"{descriptor.DisplayName} API key is not configured. Add it in Settings > {descriptor.DisplayName}{envHint}.";
            return false;
        }

        var model = string.IsNullOrWhiteSpace(settings.GeminiModel) ? GeminiClient.DefaultModel : settings.GeminiModel;
        var generator = new TestSuiteGenerator(client);

        IsGenerating = true;
        ProgressPercent = 0;
        ProgressText = "Preparing test generation...";
        StatusText = "Generating tests...";

        using var localCts = new CancellationTokenSource();
        activeCts = localCts;

        try
        {
            var progress = new Progress<TestGenerationProgress>(p =>
            {
                ProgressPercent = p.Total > 0 ? Math.Clamp((double)p.Completed / p.Total * 100.0, 0, 100) : 100;
                ProgressText = $"Generating {p.Completed}/{p.Total}: {p.CurrentItemName}";
            });

            var result = await generator.GenerateForRequestsAsync(
                selected, SelectedMode, Instructions, apiKey, model, progress, localCts.Token);

            foreach (var item in Requests)
                item.NotifyTestsChanged();
            OnPropertyChanged(nameof(SelectedRequestPostResponseScript));
            onChanged?.Invoke();

            StatusText = result.Errors.Count == 0
                ? $"Generated tests for {result.GeneratedCount} request(s), skipped {result.SkippedCount}."
                : $"Generated {result.GeneratedCount}, skipped {result.SkippedCount}, {result.Errors.Count} error(s).";

            if (result.Errors.Count > 0)
                ErrorMessage = string.Join(Environment.NewLine, result.Errors.Take(5));

            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = "Test generation cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusText = "Test generation failed.";
            return false;
        }
        finally
        {
            activeCts = null;
            IsGenerating = false;
            ProgressPercent = 0;
            ProgressText = "";
        }
    }

    Task GenerateTestsAsync() => GenerateTestsCoreAsync();

    async Task RunTestsAsync()
    {
        if (IsBusy) return;
        var selected = Requests.Where(r => r.IsSelected).Select(r => r.Request).ToList();
        if (selected.Count == 0) return;

        ErrorMessage = "";
        Results.Clear();
        SelectedResult = null;
        TotalRequestsRun = 0;
        PassedTestsCount = 0;
        FailedTestsCount = 0;
        TotalDurationMs = 0;
        IsRunning = true;
        ProgressPercent = 0;
        ProgressText = $"Running {selected.Count} request(s)...";
        StatusText = $"Running {selected.Count} request(s)...";

        using var localCts = new CancellationTokenSource();
        activeCts = localCts;
        var options = new CollectionRunOptions(Iterations, DelayMs);

        void AddStep(RunStepResult step)
        {
            var stepVm = new RunnerStepViewModel(step);
            Results.Add(stepVm);
            TotalRequestsRun++;
            PassedTestsCount += stepVm.PassedCount;
            FailedTestsCount += stepVm.FailedCount;
            TotalDurationMs += stepVm.ElapsedMs;
            SelectedResult ??= stepVm;
        }

        IProgress<RunStepResult> progress = new CollectionRunnerViewModel.SyncOrDirectProgress<RunStepResult>(AddStep);

        try
        {
            var summary = await executeRun(Owner, selected, options, progress, localCts.Token);
            TotalRequestsRun = summary.TotalRequests;
            PassedTestsCount = summary.PassedTests;
            FailedTestsCount = summary.FailedTests;
            TotalDurationMs = summary.TotalDurationMs;
            StatusText = summary.Cancelled
                ? $"Cancelled after {summary.TotalRequests} request(s)."
                : $"Completed {summary.TotalRequests} request(s) in {summary.TotalDurationMs} ms — {summary.PassedTests} passed, {summary.FailedTests} failed.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Test run cancelled.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusText = $"Run failed: {ex.Message}";
        }
        finally
        {
            activeCts = null;
            IsRunning = false;
            ProgressText = "";
        }
    }

    async Task GenerateAndRunAsync()
    {
        var generatedOk = await GenerateTestsCoreAsync();
        if (!generatedOk) return;
        await RunTestsAsync();
    }
}
