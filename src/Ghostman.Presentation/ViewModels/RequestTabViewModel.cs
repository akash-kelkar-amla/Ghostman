using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public enum TabKind { Request, Environments, Settings, Teams, ParentSettings, Runner, Documentation, AiTestRunner, MockServer }

/// <summary>Shared host callbacks injected once into <see cref="TabsViewModel"/> and applied to every tab.</summary>
public sealed record TabHost(
    Func<IReadOnlyList<string>?> AskFilePaths,
    Func<Task<string?>> AskBinaryFilePathAsync,
    Func<RequestTabViewModel, string, bool> IsKnownVariable,
    Func<int> BeautifyIndent,
    Func<RequestTabViewModel, Collection?> GetCollection,
    Action<string> CopyToClipboard,
    Action<RequestTabViewModel>? OnOriginChanged = null,
    Action<string>? OpenHtmlInBrowser = null,
    Func<RequestSettings>? GlobalSettings = null,
    Func<RequestTabViewModel, string?, CancellationToken, Task<string>>? GenerateDocumentationAsync = null,
    Func<RequestTabViewModel, string?, CancellationToken, Task<string>>? GenerateTestsAsync = null,
    Func<RequestTabViewModel, RequestDef, GrpcViewModel>? CreateGrpc = null,
    Func<RequestTabViewModel, GraphQLViewModel>? CreateGraphQL = null);

/// <summary>One open workspace tab: a request (its editor, last response, and origin), Environments, or Settings.</summary>
public partial class RequestTabViewModel : ObservableObject
{
    const int MaxTitleLength = 28;

    readonly TabHost? host;
    bool unhooked;
    RequestDef? origin;
    string baseline = "";
    int seenPulls; // origin.PullCount when this tab last took the stored request as its starting point
    bool staleBefore; // already stale in the last session (PullCount is not saved, so it cannot tell)

    public RequestTabViewModel(Func<RequestTabViewModel, CancellationToken, Task> send, Func<RequestTabViewModel, Task> close,
        RequestDef? request = null, RequestDef? origin = null, TabKind kind = TabKind.Request, ParentSettingsViewModel? parentSettings = null,
        CollectionRunnerViewModel? runner = null, DocumentationViewModel? documentation = null, AiTestRunnerViewModel? aiTestRunner = null,
        MockServerViewModel? mockServer = null, TabHost? host = null)
    {
        this.host = host;
        Kind = kind;
        ParentSettings = parentSettings;
        Runner = runner;
        Documentation = documentation;
        AiTestRunner = aiTestRunner;
        MockServer = mockServer;
        if (parentSettings != null) parentSettings.PropertyChanged += OnParentSettingsPropertyChanged;
        if (documentation != null) documentation.PropertyChanged += OnDocumentationPropertyChanged;
        if (aiTestRunner != null) aiTestRunner.PropertyChanged += OnAiTestRunnerPropertyChanged;
        if (mockServer != null) mockServer.PropertyChanged += OnMockServerPropertyChanged;
        Editor = new();
        if (host != null)
        {
            Editor.AskFilePaths = host.AskFilePaths;
            Editor.AskBinaryFilePathAsync = host.AskBinaryFilePathAsync;
            Editor.IsKnownVariable = name => host.IsKnownVariable(this, name);
            Editor.BeautifyIndent = host.BeautifyIndent;
            Editor.GlobalSettings = host.GlobalSettings;
            Editor.GetCollection = () => host.GetCollection(this);
            Editor.CopyToClipboard = host.CopyToClipboard;
            if (host.GenerateDocumentationAsync != null)
                Editor.GenerateDocumentationAsync = (instructions, ct) => host.GenerateDocumentationAsync(this, instructions, ct);
            if (host.GenerateTestsAsync != null)
                Editor.GenerateTestsAsync = (instructions, ct) => host.GenerateTestsAsync(this, instructions, ct);
        }
        if (request != null) Editor.Load(request);
        Response = new();
        if (host != null)
        {
            Response.IndentSize = host.BeautifyIndent;
            Response.CopyToClipboard = host.CopyToClipboard;
            Response.OpenInBrowser = host.OpenHtmlInBrowser;
        }
        SendCommand = new(async () =>
        {
            using var cts = new CancellationTokenSource();
            sending = cts;
            OnPropertyChanged(nameof(IsSending));
            try { await send(this, cts.Token); }
            finally { sending = null; OnPropertyChanged(nameof(IsSending)); }
        });
        CancelCommand = new(() => sending?.Cancel());
        CloseCommand = new(() => close(this));
        Editor.PropertyChanged += (_, e) =>
        {
            if (this.origin != null && e.PropertyName is nameof(RequestEditorViewModel.Request) or "" or null)
                Editor.Request.FolderId = this.origin.FolderId;
            if (e.PropertyName is nameof(RequestEditorViewModel.Request) or "" or null)
            {
                OnPropertyChanged(nameof(IsGrpc));
                OnPropertyChanged(nameof(IsHttp));
                OnPropertyChanged(nameof(Grpc));
            }
            if (e.PropertyName is nameof(RequestEditorViewModel.BodyType) or "" or null)
            {
                OnPropertyChanged(nameof(IsGraphQL));
                OnPropertyChanged(nameof(GraphQL));
                OnPropertyChanged(nameof(Protocol));
            }
            RaiseTitle();
            OnPropertyChanged(nameof(IsDirty));
            if (example == null && e.PropertyName is nameof(RequestEditorViewModel.Name) or "" or null) OnPropertyChanged(nameof(Name));
        };
        Origin = origin;
        if (origin?.SavedResponses.LastOrDefault() is { } latest) Response.ShowSaved(latest);
    }

    public TabKind Kind { get; }
    public ParentSettingsViewModel? ParentSettings { get; }
    public CollectionRunnerViewModel? Runner { get; }
    public DocumentationViewModel? Documentation { get; }
    public AiTestRunnerViewModel? AiTestRunner { get; }
    public MockServerViewModel? MockServer { get; }
    public bool IsRequest => Kind == TabKind.Request;
    public bool IsEnvironments => Kind == TabKind.Environments;
    public bool IsSettings => Kind == TabKind.Settings;
    public bool IsTeams => Kind == TabKind.Teams;
    public bool IsParentSettings => Kind == TabKind.ParentSettings;
    public bool IsRunner => Kind == TabKind.Runner;
    public bool IsDocumentation => Kind == TabKind.Documentation;
    public bool IsAiTestRunner => Kind == TabKind.AiTestRunner;
    public bool IsMockServer => Kind == TabKind.MockServer;
    /// <summary>A request tab editing a gRPC request (ADR 0080): the view shows the gRPC panel instead of the HTTP editor.</summary>
    public bool IsGrpc => IsRequest && Editor.Request.Kind == RequestKind.Grpc;
    /// <summary>A request tab editing an HTTP request.</summary>
    public bool IsHttp => IsRequest && !IsGrpc;

    /// <summary>A request tab editing an HTTP request with a GraphQL body (ADR 0094).</summary>
    public bool IsGraphQL => IsRequest && Editor.Request.IsGraphQL;
    /// <summary>The word beside the request's name.</summary>
    public string Protocol => IsGraphQL ? "GraphQL" : "HTTP";

    GraphQLViewModel? graphQL;

    /// <summary>The operations, problems and schema of a GraphQL request; null for any other.</summary>
    public GraphQLViewModel? GraphQL => IsGraphQL ? graphQL ??= host?.CreateGraphQL?.Invoke(this) : null;

    GrpcViewModel? grpc;

    /// <summary>The gRPC editor for <see cref="RequestEditorViewModel.Request"/>, made again when the editor loads another request.</summary>
    public GrpcViewModel? Grpc
    {
        get
        {
            if (!IsGrpc || host?.CreateGrpc == null) return null;
            if (grpc?.Request == Editor.Request) return grpc;
            if (grpc != null) { grpc.PropertyChanged -= OnGrpcPropertyChanged; grpc.Dispose(); }
            grpc = host.CreateGrpc(this, Editor.Request);
            grpc.PropertyChanged += OnGrpcPropertyChanged;
            return grpc;
        }
    }

    void OnGrpcPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RaiseTitle();
        OnPropertyChanged(nameof(IsDirty));
    }
    public RequestEditorViewModel Editor { get; }
    public ResponseViewModel Response { get; }
    public AsyncRelayCommand SendCommand { get; }
    public AsyncRelayCommand CloseCommand { get; }
    /// <summary>Stops this tab's request in flight; other tabs keep sending.</summary>
    public RelayCommand CancelCommand { get; }

    CancellationTokenSource? sending;
    public bool IsSending => sending != null;

    /// <summary>The saved request this tab edits; Save overwrites it. Null for a new or history request.</summary>
    public RequestDef? Origin
    {
        get => origin;
        set
        {
            if (origin != null) origin.PropertyChanged -= OnOriginPropertyChanged;
            origin = value;
            Editor.Origin = value;
            if (origin != null)
            {
                origin.PropertyChanged += OnOriginPropertyChanged;
                Editor.Request.FolderId = origin.FolderId;
            }
            seenPulls = value?.PullCount ?? 0;
            staleBefore = false;
            baseline = Snapshot();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChangedBy));
            OnPropertyChanged(nameof(SavedResponses));
            OnPropertyChanged(nameof(IsDirty));
            Editor.RefreshVariables();
            if (!unhooked) host?.OnOriginChanged?.Invoke(this);
        }
    }

    void OnOriginPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
    {
        if (e?.PropertyName is nameof(RequestDef.ChangedBy) or "" or null) OnPropertyChanged(nameof(ChangedBy));
        if (origin != null && e?.PropertyName is nameof(RequestDef.FolderId) or "" or null)
        {
            Editor.Request.FolderId = origin.FolderId;
            Editor.RefreshParentAuthSummary();
        }
    }

    void OnParentSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParentSettingsViewModel.Name) or "" or null) RaiseTitle();
    }

    void OnDocumentationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentationViewModel.TargetName) or "" or null) RaiseTitle();
    }

    void OnAiTestRunnerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiTestRunnerViewModel.TargetName) or "" or null) RaiseTitle();
    }

    void OnMockServerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MockServerViewModel.TargetName) or nameof(MockServerViewModel.IsRunning) or "" or null) RaiseTitle();
    }

    /// <summary>Unsubscribes from external models when the tab is closed.</summary>
    public void Unhook()
    {
        unhooked = true;
        sending?.Cancel();   // nothing is left to show the answer in, or to stop a subscription with
        if (origin != null) origin.PropertyChanged -= OnOriginPropertyChanged;
        if (example != null) example.PropertyChanged -= OnExampleRenamed;
        if (ParentSettings != null)
        {
            ParentSettings.PropertyChanged -= OnParentSettingsPropertyChanged;
            ParentSettings.Unhook();
        }
        if (Documentation != null)
        {
            Documentation.PropertyChanged -= OnDocumentationPropertyChanged;
            Documentation.Unhook();
        }
        if (MockServer != null)
        {
            MockServer.PropertyChanged -= OnMockServerPropertyChanged;
            MockServer.Dispose();
        }
        graphQL?.CancelLoadCommand.Execute(null);
        if (grpc != null)
        {
            grpc.PropertyChanged -= OnGrpcPropertyChanged;
            grpc.Dispose();
        }
        if (AiTestRunner != null)
        {
            AiTestRunner.PropertyChanged -= OnAiTestRunnerPropertyChanged;
            AiTestRunner.Unhook();
        }
        Runner?.Unhook();
    }

    /// <summary>
    /// Who changed the stored request through a sync since the user last saw it (#65); the tab shows it until dismissed.
    /// Null when there is nothing to show.
    /// </summary>
    public string? ChangedBy => origin?.ChangedBy;

    /// <summary>The user has seen the teammate's change: the tab and the tree stop showing it.</summary>
    public RelayCommand DismissChangeCommand => dismissChange ??= new(() => { if (origin != null) origin.ChangedBy = null; });
    RelayCommand? dismissChange;

    /// <summary>True when a teammate's change was pulled into the stored request after this tab took it, so saving would replace that change.</summary>
    public bool IsStale => origin != null && (staleBefore || origin.PullCount != seenPulls);

    /// <summary>Restores a tab that was stale when the app closed.</summary>
    public void MarkStale() => staleBefore = origin != null;

    /// <summary>True when the editor differs from what was loaded or last saved; the tab shows a dot.</summary>
    public bool IsDirty => IsRequest && Snapshot() != baseline;

    string Snapshot()
    {
        var copy = Editor.Request.Clone();
        copy.FolderId = null;
        copy.Id = ""; // identity is not an edit: a blank tab restored after a restart carries its old id, not the baseline's new one
        return JsonSerializer.Serialize(copy);
    }

    /// <summary>Responses saved with the stored request; empty while the request is not stored.</summary>
    public ObservableCollection<SavedResponse> SavedResponses => origin?.SavedResponses ?? NoResponses;

    SavedResponse? example;

    /// <summary>
    /// The saved response (example) this tab was opened for, or null for a request tab. An example tab edits its
    /// request like any tab, starts by showing the example, and is titled and named after it.
    /// </summary>
    public SavedResponse? Example => example;

    /// <summary>Makes this an example tab showing <paramref name="saved"/>; its title follows a rename of the example.</summary>
    public void ShowExample(SavedResponse saved)
    {
        if (example != null) example.PropertyChanged -= OnExampleRenamed;
        example = saved;
        example.PropertyChanged += OnExampleRenamed;
        Response.ShowSaved(saved);
        OnPropertyChanged(nameof(Example));
        OnExampleRenamed(null, null);
    }

    void OnExampleRenamed(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
    {
        RaiseTitle();
        OnPropertyChanged(nameof(Name));
    }

    /// <summary>What the name box edits: the example's name in an example tab, otherwise the request's.</summary>
    public string Name
    {
        get => example?.Name ?? Editor.Name;
        set
        {
            if (example != null) example.Name = value;
            else Editor.Name = value;
            OnPropertyChanged();
        }
    }

    static readonly ObservableCollection<SavedResponse> NoResponses = new();

    /// <summary>The tab's label, cut to fit a tab; <see cref="FullTitle"/> is the whole of it.</summary>
    public string Title => FullTitle.Length <= MaxTitleLength ? FullTitle : FullTitle[..(MaxTitleLength - 1)] + "…";

    /// <summary>The uncut label, shown when hovering a tab or its entry in the open-tabs list.</summary>
    public string FullTitle => Kind switch
    {
        TabKind.Environments => "Environments",
        TabKind.Settings => "Settings",
        TabKind.Teams => "Teams",
        TabKind.ParentSettings => ParentSettings?.Name ?? "Folder",
        TabKind.Runner => $"Run: {Runner?.TargetName ?? "Collection"}",
        TabKind.Documentation => $"Docs: {Documentation?.TargetName ?? "Collection"}",
        TabKind.AiTestRunner => $"Tests: {AiTestRunner?.TargetName ?? "Collection"}",
        TabKind.MockServer => MockServer?.IsRunning == true ? $"Mock (live): {MockServer.TargetName}" : $"Mock: {MockServer?.TargetName ?? "Collection"}",
        _ => $"{Badge} {example?.Name ?? (Editor.Name != "" ? Editor.Name : Editor.Url != "" ? Editor.Url : "New request")}",
    };

    /// <summary>Screen readers and UI Automation fall back to this for an item's name (#46).</summary>
    public override string ToString() => FullTitle;

    /// <summary>The first word of the title, which the view colours by method: the HTTP method, or "e.g." in an example tab.</summary>
    public string Badge => !IsRequest ? "" : example != null ? "e.g." : IsGrpc || IsGraphQL ? Editor.Request.Badge : Editor.Method;

    /// <summary>The rest of <see cref="Title"/> after the <see cref="Badge"/>.</summary>
    public string Label => Badge == "" ? Title : Title[(Badge.Length + 1)..];

    void RaiseTitle()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(FullTitle));
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(Label));
    }
}
