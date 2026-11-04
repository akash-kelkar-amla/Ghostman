using System.Collections.ObjectModel;
using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>One open request: its editor, its last response, and the saved request it came from.</summary>
public class RequestTabViewModel : ObservableObject
{
    const int MaxTitleLength = 28;

    RequestDef? origin;
    string baseline;
    int seenPulls; // origin.PullCount when this tab last took the stored request as its starting point
    bool staleBefore; // already stale in the last session (PullCount is not saved, so it cannot tell)

    public RequestTabViewModel(Func<RequestTabViewModel, CancellationToken, Task> send, Action<RequestTabViewModel> close,
        RequestDef? request = null, RequestDef? origin = null)
    {
        Editor = new();
        if (request != null) Editor.Load(request);
        this.origin = origin;
        seenPulls = origin?.PullCount ?? 0;
        Response = new();
        SendCommand = new(async () =>
        {
            using var cts = new CancellationTokenSource();
            sending = cts;
            Raise(nameof(IsSending));
            try { await send(this, cts.Token); }
            finally { sending = null; Raise(nameof(IsSending)); }
        });
        CancelCommand = new(() => sending?.Cancel());
        CloseCommand = new(() => close(this));
        baseline = Snapshot();
        Editor.PropertyChanged += (_, _) => Raise(nameof(Title));
        if (origin?.SavedResponses.LastOrDefault() is { } latest) Response.ShowSaved(latest);
    }

    public RequestEditorViewModel Editor { get; }
    public ResponseViewModel Response { get; }
    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand CloseCommand { get; }
    /// <summary>Stops this tab's request in flight; other tabs keep sending.</summary>
    public RelayCommand CancelCommand { get; }

    CancellationTokenSource? sending;
    public bool IsSending => sending != null;

    /// <summary>The saved request this tab edits; Save overwrites it. Null for a new or history request.</summary>
    public RequestDef? Origin
    {
        get => origin;
        set { origin = value; seenPulls = value?.PullCount ?? 0; staleBefore = false; baseline = Snapshot(); Raise(); Raise(nameof(SavedResponses)); }
    }

    /// <summary>True when a teammate's change was pulled into the stored request after this tab took it, so saving would replace that change.</summary>
    public bool IsStale => origin != null && (staleBefore || origin.PullCount != seenPulls);

    /// <summary>Restores a tab that was stale when the app closed.</summary>
    public void MarkStale() => staleBefore = origin != null;

    /// <summary>True when the editor differs from what was loaded or last saved.</summary>
    public bool IsDirty => Snapshot() != baseline;

    string Snapshot() => JsonSerializer.Serialize(Editor.Request);

    /// <summary>Responses saved with the stored request; empty while the request is not stored.</summary>
    public ObservableCollection<SavedResponse> SavedResponses => origin?.SavedResponses ?? NoResponses;

    static readonly ObservableCollection<SavedResponse> NoResponses = new();

    public string Title
    {
        get
        {
            var label = Editor.Name != "" ? Editor.Name : Editor.Url != "" ? Editor.Url : "New request";
            var text = $"{Editor.Method} {label}";
            return text.Length <= MaxTitleLength ? text : text[..(MaxTitleLength - 1)] + "…";
        }
    }
}
