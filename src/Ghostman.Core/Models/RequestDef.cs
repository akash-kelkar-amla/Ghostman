using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;

namespace Ghostman.Core.Models;

public class RequestDef : INotifyPropertyChanged
{
    string name = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Notifies on change so a rename shows up in the tree.</summary>
    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public ObservableCollection<KeyValue> Params { get; set; } = new();
    public ObservableCollection<KeyValue> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public BodyType BodyType { get; set; } = BodyType.Raw;
    /// <summary>Language of the raw body; picks its Content-Type.</summary>
    public RawLanguage RawLanguage { get; set; } = RawLanguage.Auto;
    /// <summary>Fields sent when <see cref="BodyType"/> is UrlEncoded. Kept apart from <see cref="FormDataFields"/> so switching type loses nothing.</summary>
    public ObservableCollection<KeyValue> UrlEncodedFields { get; set; } = new();
    public ObservableCollection<FormField> FormDataFields { get; set; } = new();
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

    /// <summary>Independent deep copy including saved responses (unlike <see cref="Clone"/>, which is the editable working copy).</summary>
    public RequestDef Duplicate() => JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(this))!;

    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}
