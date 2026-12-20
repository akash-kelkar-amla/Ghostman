using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// ViewModel for viewing, editing, and AI-generating documentation for a Collection or Folder (ADR 0087).
/// Composes the full Markdown document live from the target's overview and all nested requests/folders.
/// </summary>
public partial class DocumentationViewModel : ObservableObject
{
    readonly RequestSettings settings;
    readonly IGeminiClient client;
    readonly Action? onChanged;
    CancellationTokenSource? cts;

    [ObservableProperty]
    string instructions = "";

    [ObservableProperty]
    DocumentationGenerationMode selectedMode = DocumentationGenerationMode.MissingOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    bool isBusy;

    [ObservableProperty]
    double progressPercent;

    [ObservableProperty]
    string progressText = "";

    [ObservableProperty]
    string statusText = "View or generate AI documentation for this scope.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    string errorMessage = "";

    [ObservableProperty]
    bool isEditingOverview;

    public DocumentationViewModel(
        Collection collection,
        Folder? folder,
        RequestSettings settings,
        IGeminiClient? client = null,
        Action? onChanged = null)
    {
        Collection = collection ?? throw new ArgumentNullException(nameof(collection));
        Folder = folder;
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.client = client ?? new GeminiClient();
        this.onChanged = onChanged;

        if (Target is INotifyPropertyChanged npc)
            npc.PropertyChanged += OnTargetPropertyChanged;

        GenerateCommand = new(GenerateAsync);
        CancelCommand = new(() => cts?.Cancel());
        RefreshCommand = new(Refresh);
        CopyMarkdownCommand = new(() => CopyToClipboard?.Invoke(ComposedMarkdown));
        ExportMarkdownCommand = new(ExportMarkdownInternalAsync);
        ToggleEditOverviewCommand = new(() => IsEditingOverview = !IsEditingOverview);
    }

    public Collection Collection { get; }
    public Folder? Folder { get; }
    public IRequestParent Target => (IRequestParent?)Folder ?? Collection;
    public string TargetName => Target.Name;
    public bool IsFolder => Folder != null;
    public string ScopeLabel => Folder != null ? $"Folder: {Folder.Name}" : $"Collection: {Collection.Name}";

    public static IReadOnlyList<DocumentationGenerationMode> GenerationModes { get; } =
        Enum.GetValues<DocumentationGenerationMode>();

    public bool IsNotBusy => !IsBusy;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasApiKey => !string.IsNullOrEmpty(GeminiClient.ResolveApiKey(settings));

    public string Overview
    {
        get => Target.Documentation ?? "";
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (Target.Documentation == normalized) return;
            Target.Documentation = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ComposedMarkdown));
            onChanged?.Invoke();
        }
    }

    public string ComposedMarkdown => Folder != null
        ? DocumentationComposer.ComposeFolder(Collection, Folder)
        : DocumentationComposer.ComposeCollection(Collection);

    public Action<string>? CopyToClipboard { get; set; }
    public Func<string, string, Task>? ExportMarkdownAsync { get; set; }

    public AsyncRelayCommand GenerateCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CopyMarkdownCommand { get; }
    public AsyncRelayCommand ExportMarkdownCommand { get; }
    public RelayCommand ToggleEditOverviewCommand { get; }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Overview));
        OnPropertyChanged(nameof(ComposedMarkdown));
        OnPropertyChanged(nameof(HasApiKey));
        OnPropertyChanged(nameof(TargetName));
        OnPropertyChanged(nameof(ScopeLabel));
    }

    public void Unhook()
    {
        cts?.Cancel();
        if (Target is INotifyPropertyChanged npc)
            npc.PropertyChanged -= OnTargetPropertyChanged;
    }

    void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IRequestParent.Name) or "" or null)
        {
            OnPropertyChanged(nameof(TargetName));
            OnPropertyChanged(nameof(ScopeLabel));
            OnPropertyChanged(nameof(ComposedMarkdown));
        }
    }

    async Task GenerateAsync()
    {
        if (IsBusy) return;
        ErrorMessage = "";
        var apiKey = GeminiClient.ResolveApiKey(settings);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            var descriptor = AiProviderFactory.Describe(settings.Ai?.ActiveProvider ?? AiProviderKind.Gemini);
            var envHint = string.IsNullOrEmpty(descriptor.ApiKeyEnvVar) ? "" : $" or set {descriptor.ApiKeyEnvVar}";
            ErrorMessage = $"{descriptor.DisplayName} API key is not configured. Add it in Settings > {descriptor.DisplayName}{envHint}.";
            return;
        }

        var model = string.IsNullOrWhiteSpace(settings.GeminiModel) ? GeminiClient.DefaultModel : settings.GeminiModel;
        var generator = new DocumentationGenerator(client);

        IsBusy = true;
        ProgressPercent = 0;
        ProgressText = "Preparing...";
        StatusText = "Generating documentation...";
        using var localCts = new CancellationTokenSource();
        cts = localCts;

        try
        {
            var progress = new Progress<DocumentationProgress>(p =>
            {
                ProgressPercent = p.Total > 0 ? Math.Clamp(p.Completed * 100.0 / p.Total, 0, 100) : 0;
                ProgressText = $"{p.Completed}/{p.Total}: {p.CurrentItemName}";
            });

            var result = Folder != null
                ? await generator.GenerateForFolderAsync(Collection, Folder, SelectedMode, Instructions, apiKey, model, progress, localCts.Token)
                : await generator.GenerateForCollectionAsync(Collection, SelectedMode, Instructions, apiKey, model, progress, localCts.Token);

            Refresh();
            onChanged?.Invoke();

            StatusText = $"Generated {result.GeneratedCount}, skipped {result.SkippedCount}" +
                         (result.Errors.Count > 0 ? $", {result.Errors.Count} error(s)." : ".");
            if (result.Errors.Count > 0)
                ErrorMessage = string.Join("\n", result.Errors);
        }
        catch (OperationCanceledException)
        {
            Refresh();
            onChanged?.Invoke();
            StatusText = "Documentation generation cancelled (completed items were kept).";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusText = "Documentation generation failed.";
        }
        finally
        {
            cts = null;
            IsBusy = false;
            ProgressPercent = 0;
            ProgressText = "";
        }
    }

    async Task ExportMarkdownInternalAsync()
    {
        if (ExportMarkdownAsync == null) return;
        var safeName = string.IsNullOrWhiteSpace(TargetName) ? "documentation" : TargetName.Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            safeName = safeName.Replace(c, '_');
        await ExportMarkdownAsync($"{safeName}.md", ComposedMarkdown);
    }
}
