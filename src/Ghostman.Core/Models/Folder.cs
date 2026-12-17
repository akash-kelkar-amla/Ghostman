using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Models;

/// <summary>
/// A folder in a collection (ADR 0021). Requests point at it with <see cref="RequestDef.FolderId"/>; the flat lists on
/// <see cref="Collection"/> stay the source of truth and <see cref="Children"/> is derived from them by <see cref="FolderTree"/>.
/// </summary>
public class Folder : INotifyPropertyChanged, ISyncItem, IRequestParent
{
    string? preRequestScript, postResponseScript, documentation;

    /// <summary>Auth for the requests inside set to Inherit (ADR 0036). Null = this folder inherits too. Shared with the folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuthDef? Auth { get; set; }

    /// <summary>Run before every request inside (ADR 0036). Null when empty and then not stored, so a folder without scripts hashes as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreRequestScript { get => preRequestScript; set => preRequestScript = string.IsNullOrEmpty(value) ? null : value; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PostResponseScript { get => postResponseScript; set => postResponseScript = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Markdown overview documentation for this folder (ADR 0087). Null when empty so folders without docs hash as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Documentation { get => documentation; set => documentation = string.IsNullOrEmpty(value) ? null : value; }

    string name = "";
    string? parentId;
    string? collectionId;
    bool isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => name;
        set { if (name != value) { name = value; Raise(nameof(Name)); } }
    }

    /// <summary>The collection this folder belongs to in a personal workspace (null = directly in collection scope) (ADR 0054).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CollectionId
    {
        get => collectionId;
        set { if (collectionId != value) { collectionId = value; Raise(nameof(CollectionId)); } }
    }

    /// <summary>The folder this one sits in; null = directly in the collection. A parent that no longer exists also shows at the root.</summary>
    public string? ParentId
    {
        get => parentId;
        set { if (parentId != value) { parentId = value; Raise(nameof(ParentId)); } }
    }

    /// <summary>Whether the tree shows it open. Local UI state: saved with the data, never synced.</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set { if (isExpanded != value) { isExpanded = value; Raise(nameof(IsExpanded)); } }
    }

    public long Revision { get; set; }
    public string SyncedHash { get; set; } = "";

    /// <summary>Fields a newer Ghostman wrote that this version does not know: kept and sent back unchanged (ADR 0049, point 5).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    string? changedBy;

    /// <inheritdoc/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChangedBy
    {
        get => changedBy;
        set { if (changedBy != value) { changedBy = value; Raise(nameof(ChangedBy)); } }
    }

    /// <summary>What the tree shows inside this folder (subfolders, then requests). Derived, not saved.</summary>
    [JsonIgnore] public ObservableCollection<object> Children { get; } = new();

    // A folder without auth, scripts, documentation or unknown fields hashes as it did before it could have them, so shared folders do not look edited.
    // The auth is hashed without its secrets: what sync sends (ADR 0082).
    public string ContentHash() => Convert.ToHexString(SHA256.HashData(
        Extra is { Count: > 0 } ? JsonSerializer.SerializeToUtf8Bytes(new { Id, Name, ParentId, Auth = SyncSecrets.Blank(Auth), PreRequestScript, PostResponseScript, Documentation, Extra })
        : Documentation != null ? JsonSerializer.SerializeToUtf8Bytes(new { Id, Name, ParentId, Auth = SyncSecrets.Blank(Auth), PreRequestScript, PostResponseScript, Documentation })
        : Auth == null && PreRequestScript == null && PostResponseScript == null ? JsonSerializer.SerializeToUtf8Bytes(new { Id, Name, ParentId })
        : JsonSerializer.SerializeToUtf8Bytes(new { Id, Name, ParentId, Auth = SyncSecrets.Blank(Auth), PreRequestScript, PostResponseScript })));

    /// <summary>What is sent to the server: the shared fields only.</summary>
    public Folder Snapshot() => new() { Id = Id, Name = Name, ParentId = ParentId, CollectionId = CollectionId, Auth = Auth?.Clone(), PreRequestScript = PreRequestScript, PostResponseScript = PostResponseScript, Documentation = Documentation, Extra = Extra == null ? null : new(Extra) };

    /// <summary>Takes over the shared content of <paramref name="o"/> in place (identity, sync fields and expansion stay).</summary>
    public void CopyFrom(Folder o)
    {
        Name = o.Name;
        ParentId = o.ParentId;
        CollectionId = o.CollectionId;
        Auth = o.Auth?.Clone();
        PreRequestScript = o.PreRequestScript;
        PostResponseScript = o.PostResponseScript;
        Documentation = o.Documentation;
        Extra = o.Extra;
    }

    public void ResetIdentity()
    {
        Id = Guid.NewGuid().ToString("N");
        Revision = 0;
        SyncedHash = "";
    }

    void Raise(string property) => PropertyChanged?.Invoke(this, new(property));

    public override string ToString() => Name;
}
