using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>One open request: its editor, its last response, and the saved request it came from.</summary>
public class RequestTabViewModel : ObservableObject
{
    const int MaxTitleLength = 28;

    public RequestTabViewModel(Func<RequestTabViewModel, Task> send, Action<RequestTabViewModel> close,
        RequestDef? request = null, RequestDef? origin = null)
    {
        Editor = new();
        if (request != null) Editor.Load(request);
        Origin = origin;
        Response = new();
        if (request?.SavedResponse != null) Response.ShowSaved(request.SavedResponse);
        SendCommand = new(() => send(this));
        CloseCommand = new(() => close(this));
        Editor.PropertyChanged += (_, _) => Raise(nameof(Title));
    }

    public RequestEditorViewModel Editor { get; }
    public ResponseViewModel Response { get; }
    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand CloseCommand { get; }

    /// <summary>The saved request this tab edits; Save overwrites it. Null for a new or history request.</summary>
    public RequestDef? Origin { get; set; }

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
