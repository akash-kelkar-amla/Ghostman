using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

public class ResponseViewModel : ObservableObject
{
    const string Empty = "No response yet";

    string status = Empty, body = "", headers = "", notice = "";
    ResponseResult? last;
    SavedResponse? selectedSaved;

    public string Status { get => status; set => Set(ref status, value); }
    public string Body { get => body; private set => Set(ref body, value); }
    public string Headers { get => headers; private set => Set(ref headers, value); }

    /// <summary>One-line feedback about the last save, rename or export; cleared when another response is shown.</summary>
    public string Notice { get => notice; set => Set(ref notice, value); }

    /// <summary>The response currently shown, live or saved. Null before the first send.</summary>
    public ResponseResult? Last
    {
        get => last;
        private set { last = value; Raise(); Raise(nameof(HasResponse)); Raise(nameof(CanSave)); }
    }

    /// <summary>True when there is a real HTTP response to export (not an error, not empty).</summary>
    public bool HasResponse => last?.IsHttpResponse == true;

    /// <summary>Only a live response can be saved; a saved one is already stored.</summary>
    public bool CanSave => HasResponse && selectedSaved == null;

    /// <summary>
    /// The saved response being viewed, or null while a live one is shown. Choosing one displays it;
    /// null is ignored as input because list controls clear their selection while items change.
    /// </summary>
    public SavedResponse? SelectedSaved
    {
        get => selectedSaved;
        set { if (value != null) ShowSaved(value); }
    }

    public void Show(ResponseResult r)
    {
        SetSelectedSaved(null);
        Display(r, Describe(r));
        Notice = "";
    }

    public void ShowSaved(SavedResponse saved)
    {
        SetSelectedSaved(saved);
        var shown = ResponseResult.FromSaved(saved);
        Display(shown, $"Saved \"{saved.Name}\" ({saved.SavedAt.ToLocalTime():g}): {Describe(shown)}");
        Notice = "";
    }

    /// <summary>Re-renders the status line, e.g. after the viewed saved response was renamed.</summary>
    public void Refresh()
    {
        if (selectedSaved != null) ShowSaved(selectedSaved);
    }

    public void Clear()
    {
        SetSelectedSaved(null);
        Last = null;
        Status = Empty;
        Body = Headers = Notice = "";
    }

    void SetSelectedSaved(SavedResponse? value)
    {
        selectedSaved = value;
        Raise(nameof(SelectedSaved));
        Raise(nameof(CanSave));
    }

    void Display(ResponseResult r, string statusLine)
    {
        Last = r;
        Status = statusLine;
        Body = r.Body;
        Headers = r.Headers;
    }

    static string Describe(ResponseResult r) => r.Error != null
        ? $"Error: {r.Error}  ({r.ElapsedMs} ms)"
        : $"{r.Status} {r.Reason}   {r.ElapsedMs} ms   {r.SizeBytes} B";
}
