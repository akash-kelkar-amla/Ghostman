using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>Edits a working copy of a request; loading a request never touches the original.</summary>
public class RequestEditorViewModel : ObservableObject
{
    public static string[] Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    public static AuthType[] AuthTypes { get; } = Enum.GetValues<AuthType>();
    public static BodyType[] BodyTypes { get; } = Enum.GetValues<BodyType>();

    public RequestEditorViewModel() => BrowseFileCommand = new(BrowseFile);

    public RequestDef Request { get; private set; } = new();

    public string Name { get => Request.Name; set { Request.Name = value; Raise(); } }
    public string Method { get => Request.Method; set { Request.Method = value; Raise(); } }
    public string Url { get => Request.Url; set { Request.Url = value; Raise(); } }
    public string Body { get => Request.Body; set { Request.Body = value; Raise(); } }
    public ObservableCollection<KeyValue> Params => Request.Params;
    public ObservableCollection<KeyValue> Headers => Request.Headers;
    public AuthDef Auth => Request.Auth;

    public BodyType BodyType
    {
        get => Request.BodyType;
        set
        {
            if (Request.BodyType == value) return;
            Request.BodyType = value;
            Raise();
            Raise(nameof(IsRawBody));
            Raise(nameof(IsUrlEncodedBody));
            Raise(nameof(IsFormDataBody));
        }
    }

    // One panel per body type is shown; the others keep their content so switching type loses nothing.
    public bool IsRawBody => BodyType == BodyType.Raw;
    public bool IsUrlEncodedBody => BodyType == BodyType.UrlEncoded;
    public bool IsFormDataBody => BodyType == BodyType.FormData;

    public ObservableCollection<KeyValue> UrlEncodedFields => Request.UrlEncodedFields;
    public ObservableCollection<FormField> FormDataFields => Request.FormDataFields;

    /// <summary>Set by the view: lets the user pick a file to upload; null when cancelled.</summary>
    public Func<string?>? AskFilePath { get; set; }

    /// <summary>Picks a file for a form-data row and marks the row as a file field.</summary>
    public RelayCommand<FormField> BrowseFileCommand { get; }

    void BrowseFile(FormField field)
    {
        if (AskFilePath?.Invoke() is not { } path) return;
        field.Value = path;
        field.IsFile = true;
    }

    public void Load(RequestDef request)
    {
        Request = request.Clone();
        Raise(string.Empty); // refresh every binding
    }
}
