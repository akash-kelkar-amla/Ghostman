using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>Edits a working copy of a request; loading a request never touches the original.</summary>
public class RequestEditorViewModel : ObservableObject
{
    public static string[] Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    public static AuthType[] AuthTypes { get; } = Enum.GetValues<AuthType>();

    public RequestDef Request { get; private set; } = new();

    public string Name { get => Request.Name; set { Request.Name = value; Raise(); } }
    public string Method { get => Request.Method; set { Request.Method = value; Raise(); } }
    public string Url { get => Request.Url; set { Request.Url = value; Raise(); } }
    public string Body { get => Request.Body; set { Request.Body = value; Raise(); } }
    public ObservableCollection<KeyValue> Params => Request.Params;
    public ObservableCollection<KeyValue> Headers => Request.Headers;
    public AuthDef Auth => Request.Auth;

    public void Load(RequestDef request)
    {
        Request = request.Clone();
        Raise(string.Empty); // refresh every binding
    }
}
