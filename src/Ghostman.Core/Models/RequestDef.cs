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
    /// <summary>Responses kept with a stored request. Not part of the editable working copy (see <see cref="Clone"/>).</summary>
    public ObservableCollection<SavedResponse> SavedResponses { get; set; } = new();

    /// <summary>
    /// Deep copy of the editable parts, so editing a request never mutates the saved one until it is saved.
    /// Saved responses belong to the stored request and are not copied.
    /// </summary>
    public RequestDef Clone()
    {
        var copy = JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(this))!;
        copy.SavedResponses = new();
        return copy;
    }

    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}
