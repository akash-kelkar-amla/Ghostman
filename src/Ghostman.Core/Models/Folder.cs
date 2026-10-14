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
public class Folder : INotifyPropertyChanged, ISyncItem
{
    string name = "";
    string? parentId;
    bool isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => name;
        set { if (name != value) { name = value; Raise(nameof(Name)); } }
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

    /// <summary>What the tree shows inside this folder (subfolders, then requests). Derived, not saved.</summary>
    [JsonIgnore] public ObservableCollection<object> Children { get; } = new();

    public string ContentHash() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Id, Name, ParentId })));

    /// <summary>What is sent to the server: the shared fields only.</summary>
    public Folder Snapshot() => new() { Id = Id, Name = Name, ParentId = ParentId };

    /// <summary>Takes over the shared content of <paramref name="o"/> in place (identity, sync fields and expansion stay).</summary>
    public void CopyFrom(Folder o)
    {
        Name = o.Name;
        ParentId = o.ParentId;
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
