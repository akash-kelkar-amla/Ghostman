using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Models;

public class RequestDef : INotifyPropertyChanged, ISyncItem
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

    /// <summary>Stable identity across machines, used to match a request in a shared collection.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Server revision this request was last synced at (0 = never synced). Local sync bookkeeping.</summary>
    public long Revision { get; set; }
    /// <summary>Content hash at the last sync; a different <see cref="ContentHash"/> means unsynced local edits.</summary>
    public string SyncedHash { get; set; } = "";
    /// <summary>How many times a pull changed this stored request (not saved). A tab compares it with the value it saw to tell that its copy is out of date.</summary>
    [JsonIgnore] public int PullCount { get; set; }

    string? folderId;

    /// <summary>The folder this request sits in (null = directly in the collection). Part of the shared content, so moving a request syncs.</summary>
    public string? FolderId
    {
        get => folderId;
        set { if (folderId != value) { folderId = value; PropertyChanged?.Invoke(this, new(nameof(FolderId))); } }
    }

    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public ObservableCollection<KeyValue> Params { get; set; } = new();

    /// <summary>Values for the URL's <c>/:name</c> segments (ADR 0025), kept in step with the URL by the editor.</summary>
    [JsonIgnore] public ObservableCollection<KeyValue> PathVariables { get; set; } = new();

    /// <summary>
    /// <see cref="PathVariables"/> as stored: left out while empty, so requests without path variables serialize - and
    /// hash - exactly as before, and a shared collection does not look edited.
    /// </summary>
    [JsonPropertyName("PathVariables"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservableCollection<KeyValue>? StoredPathVariables
    {
        get => PathVariables.Count == 0 ? null : PathVariables;
        set => PathVariables = value ?? new();
    }

    public ObservableCollection<KeyValue> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public BodyType BodyType { get; set; } = BodyType.Raw;
    /// <summary>Language of the raw body; picks its Content-Type.</summary>
    public RawLanguage RawLanguage { get; set; } = RawLanguage.Auto;
    /// <summary>Fields sent when <see cref="BodyType"/> is UrlEncoded. Kept apart from <see cref="FormDataFields"/> so switching type loses nothing.</summary>
    public ObservableCollection<KeyValue> UrlEncodedFields { get; set; } = new();
    public ObservableCollection<FormField> FormDataFields { get; set; } = new();
    /// <summary>A new request inherits from its folder or collection, as in Postman (ADR 0036); a stored one keeps the type it was saved with.</summary>
    public AuthDef Auth { get; set; } = new() { Type = AuthType.Inherit };
    string? preRequestScript, postResponseScript;

    /// <summary>
    /// JavaScript run before the request is sent (ADR 0035). Null when empty and then not stored, so requests without
    /// scripts serialize and hash as before. Shared with the request.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreRequestScript { get => preRequestScript; set => preRequestScript = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>JavaScript run after the response arrives (Postman's Tests tab). Stored like <see cref="PreRequestScript"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PostResponseScript { get => postResponseScript; set => postResponseScript = string.IsNullOrEmpty(value) ? null : value; }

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
    public RequestDef Duplicate()
    {
        var copy = JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(this))!;
        copy.ResetIdentity();
        foreach (var s in copy.SavedResponses) s.Id = Guid.NewGuid().ToString("N");
        return copy;
    }

    /// <summary>Gives this request a new identity (new id, never synced), e.g. after a move or a Save as, so it is not mistaken for the original.</summary>
    public void ResetIdentity()
    {
        Id = Guid.NewGuid().ToString("N");
        Revision = 0;
        SyncedHash = "";
    }

    /// <summary>Takes over the content of <paramref name="o"/> in place, so anything holding this instance (tabs, the tree) stays linked. Identity and sync fields are left alone.</summary>
    public void CopyFrom(RequestDef o)
    {
        Name = o.Name;
        FolderId = o.FolderId;
        Method = o.Method;
        Url = o.Url;
        Params = o.Params;
        PathVariables = o.PathVariables;
        Headers = o.Headers;
        Body = o.Body;
        BodyType = o.BodyType;
        RawLanguage = o.RawLanguage;
        UrlEncodedFields = o.UrlEncodedFields;
        FormDataFields = o.FormDataFields;
        Auth = o.Auth;
        PreRequestScript = o.PreRequestScript;
        PostResponseScript = o.PostResponseScript;
        SavedResponses = o.SavedResponses;
        PropertyChanged?.Invoke(this, new(string.Empty)); // the tree shows Method too
    }

    /// <summary>Hash of everything that is shared (sync bookkeeping excluded).</summary>
    public string ContentHash()
    {
        var copy = Clone();
        copy.Revision = 0;
        copy.SyncedHash = "";
        copy.SavedResponses = SavedResponses;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(copy, HashedShape)));
    }

    /// <summary>
    /// What <see cref="ContentHash"/> covers: everything but the id of a saved response. Counting that id would make
    /// every shared request with a saved response look edited after the upgrade that added it; it joins the hash when
    /// the wire format is versioned (ADR 0029 point 6, plan step 3.2).
    /// </summary>
    static readonly JsonSerializerOptions HashedShape = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type != typeof(SavedResponse)) return;
                    for (var i = type.Properties.Count - 1; i >= 0; i--)
                        if (type.Properties[i].Name == nameof(SavedResponse.Id)) type.Properties.RemoveAt(i);
                },
            },
        },
    };

    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}
