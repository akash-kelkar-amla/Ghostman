using Ghostman.Mvvm;
using Ghostman.Core.Http;

namespace Ghostman.ViewModels;

public class ResponseViewModel : ObservableObject
{
    string status = "No response yet", body = "", headers = "";

    public string Status { get => status; set => Set(ref status, value); }
    public string Body { get => body; private set => Set(ref body, value); }
    public string Headers { get => headers; private set => Set(ref headers, value); }

    public void Show(ResponseResult r)
    {
        Status = r.Error != null
            ? $"Error: {r.Error}  ({r.ElapsedMs} ms)"
            : $"{r.Status} {r.Reason}   {r.ElapsedMs} ms   {r.SizeBytes} B";
        Body = r.Body;
        Headers = r.Headers;
    }
}
