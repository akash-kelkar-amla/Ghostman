using System.Collections.ObjectModel;
using System.Text.Json;

namespace Ghostman.Core.Models;

public class RequestDef
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public ObservableCollection<KeyValue> Params { get; set; } = new();
    public ObservableCollection<KeyValue> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public AuthDef Auth { get; set; } = new();
    public SavedResponse? SavedResponse { get; set; }

    /// <summary>Deep copy, so editing a request never mutates the saved one until it is saved.</summary>
    public RequestDef Clone() => JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(this))!;

    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}
