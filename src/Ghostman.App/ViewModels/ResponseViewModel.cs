using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

public class ResponseViewModel : ObservableObject
{
    string status = "No response yet", body = "", headers = "", notice = "";
    ResponseResult? last;

    public string Status { get => status; set => Set(ref status, value); }
    public string Body { get => body; private set => Set(ref body, value); }
    public string Headers { get => headers; private set => Set(ref headers, value); }

    /// <summary>One-line feedback about the last save or export; cleared when a new response arrives.</summary>
    public string Notice { get => notice; set => Set(ref notice, value); }

    /// <summary>The response currently shown, live or saved. Null before the first send.</summary>
    public ResponseResult? Last
    {
        get => last;
        private set { last = value; Raise(); Raise(nameof(HasResponse)); }
    }

    /// <summary>True when there is a real HTTP response to save or export (not an error, not empty).</summary>
    public bool HasResponse => last?.IsHttpResponse == true;

    public void Show(ResponseResult r)
    {
        Display(r, Describe(r));
        Notice = "";
    }

    public void ShowSaved(SavedResponse saved)
    {
        Display(ResponseResult.FromSaved(saved), $"Saved response ({saved.SavedAt.ToLocalTime():g}): {Describe(ResponseResult.FromSaved(saved))}");
        Notice = "";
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
