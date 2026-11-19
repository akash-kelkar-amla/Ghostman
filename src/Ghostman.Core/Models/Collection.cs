using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

public class Collection : INotifyPropertyChanged, IRequestParent
{
    string name = "";
    string? preRequestScript, postResponseScript;

    /// <summary>Auth for the requests inside set to Inherit (ADR 0036). Null = none. Local, not shared, like <see cref="Variables"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuthDef? Auth { get; set; }

    /// <summary>Run before every request of the collection (ADR 0036). Null when empty and then not stored. Local, not shared.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreRequestScript { get => preRequestScript; set => preRequestScript = string.IsNullOrEmpty(value) ? null : value; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PostResponseScript { get => postResponseScript; set => postResponseScript = string.IsNullOrEmpty(value) ? null : value; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Local identity: stays the same through renames, sharing and unsharing; a copy gets a new one (ADR 0029). Not the server id, see <see cref="SharedId"/>.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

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

    /// <summary>Every request of the collection, folders ignored: the one flat list that tabs, sort, filter and sync work on.</summary>
    public ObservableCollection<RequestDef> Requests { get; set; } = new();

    /// <summary>Every folder of the collection, nested ones included (ADR 0021). A request or folder says which folder it is in.</summary>
    public ObservableCollection<Folder> Folders { get; set; } = new();

    /// <summary>Variables for this collection's requests; the active environment wins over them (ADR 0024). Local, not shared.</summary>
    public ObservableCollection<Variable> Variables { get; set; } = new();

    /// <summary>What the tree shows at the top of the collection (folders, then requests). Derived by <see cref="FolderTree"/>, not saved.</summary>
    [JsonIgnore] public ObservableCollection<object> Children { get; } = new();

    string? sharedId;

    /// <summary>Server id when the collection is shared (null = local only). Notifies so the tree can show a shared badge.</summary>
    public string? SharedId
    {
        get => sharedId;
        set
        {
            if (sharedId == value) return;
            sharedId = value;
            PropertyChanged?.Invoke(this, new(nameof(SharedId)));
            PropertyChanged?.Invoke(this, new(nameof(IsShared)));
        }
    }

    [JsonIgnore] public bool IsShared => sharedId != null;

    bool isExpanded;

    /// <summary>Whether the tree shows the collection open (not saved).</summary>
    [JsonIgnore]
    public bool IsExpanded
    {
        get => isExpanded;
        set { if (isExpanded != value) { isExpanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); } }
    }

    /// <summary>Server revision this collection was last pulled at.</summary>
    public long SyncRevision { get; set; }
    /// <summary>Synced requests and folders removed locally, still to be deleted on the server.</summary>
    public List<DeletedRequest> PendingDeletes { get; set; } = new();

    /// <summary>
    /// A push sent but not answered (ADR 0049, point 3): its idempotency key and, per item id, the content hash sent (empty for a
    /// delete). The next sync asks the server for its receipt before anything else. Local only.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingPush? PendingPush { get; set; }

    /// <summary>Turns the collection back into a purely local one (stopped sharing, left, or lost access), keeping its requests and folders.</summary>
    public void Unshare()
    {
        SharedId = null;
        SyncRevision = 0;
        PendingDeletes.Clear();
        PendingPush = null;
        foreach (var r in Requests) { r.Revision = 0; r.SyncedHash = ""; } // a later share starts from scratch
        foreach (var f in Folders) { f.Revision = 0; f.SyncedHash = ""; }
    }

    /// <summary>Removes a request and, if it was synced, remembers to delete it on the server too.</summary>
    public bool RemoveRequest(RequestDef r)
    {
        if (!Requests.Remove(r)) return false;
        if (SharedId != null && r.Revision > 0) PendingDeletes.Add(new(r.Id, r.Revision));
        return true;
    }

    /// <summary>Removes one folder only (its contents are not touched); see <see cref="RemoveFolderTree"/> for deleting a folder with what is in it.</summary>
    bool RemoveFolder(Folder f)
    {
        if (!Folders.Remove(f)) return false;
        if (SharedId != null && f.Revision > 0) PendingDeletes.Add(new(f.Id, f.Revision));
        return true;
    }

    /// <summary>Adds a folder inside <paramref name="parent"/> (null = the collection itself).</summary>
    public Folder AddFolder(string name, Folder? parent = null)
    {
        var folder = new Folder { Name = name, ParentId = parent?.Id };
        Folders.Add(folder);
        return folder;
    }

    /// <summary>Deletes a folder together with every folder and request inside it; each deletion is remembered for sync.</summary>
    public void RemoveFolderTree(Folder folder)
    {
        var doomed = FolderTree.SelfAndDescendants(this, folder);
        var ids = doomed.Select(f => f.Id).ToHashSet();
        foreach (var r in Requests.Where(r => r.FolderId is { } id && ids.Contains(id)).ToList()) RemoveRequest(r);
        foreach (var f in doomed) RemoveFolder(f);
    }

    /// <summary>Whether <paramref name="folder"/> may go into <paramref name="newParent"/> (null = the collection): not into itself or something inside it.</summary>
    public bool CanMoveFolder(Folder folder, Folder? newParent) =>
        Folders.Contains(folder) && (newParent == null || Folders.Contains(newParent) && !FolderTree.SelfAndDescendants(this, folder).Contains(newParent));

    /// <summary>Moves a folder (with everything in it) to another folder of this collection. False when that is not allowed.</summary>
    public bool MoveFolder(Folder folder, Folder? newParent)
    {
        if (!CanMoveFolder(folder, newParent)) return false;
        folder.ParentId = newParent?.Id;
        return true;
    }

    /// <summary>Moves a request to a folder of this collection (null = the collection itself).</summary>
    public bool MoveRequest(RequestDef request, Folder? folder)
    {
        if (!Requests.Contains(request) || folder != null && !Folders.Contains(folder)) return false;
        request.FolderId = folder?.Id;
        return true;
    }

    /// <summary>
    /// Copies a folder with everything in it (new ids, same structure, saved responses included) next to the original.
    /// The copy is named <paramref name="name"/>; returns it.
    /// </summary>
    public Folder DuplicateFolder(Folder folder, string name)
    {
        var originals = FolderTree.SelfAndDescendants(this, folder);
        var map = originals.ToDictionary(f => f.Id, f => { var copy = f.Snapshot(); copy.ResetIdentity(); return copy; });   // auth and scripts too
        foreach (var f in originals)
            map[f.Id].ParentId = f == folder ? folder.ParentId : map[f.ParentId!].Id;
        map[folder.Id].Name = name;
        foreach (var f in originals) Folders.Add(map[f.Id]);
        foreach (var r in Requests.Where(r => r.FolderId is { } id && map.ContainsKey(id)).ToList())
        {
            var copy = r.Duplicate();
            copy.FolderId = map[r.FolderId!].Id;
            Requests.Add(copy);
        }
        return map[folder.Id];
    }

    /// <summary>Independent deep copy, requests, folders and saved responses included. The copy is not shared.</summary>
    public Collection Duplicate()
    {
        var copy = JsonSerializer.Deserialize<Collection>(JsonSerializer.Serialize(this))!;
        copy.Id = Guid.NewGuid().ToString("N");
        copy.SharedId = null;
        copy.SyncRevision = 0;
        copy.PendingDeletes = new();

        var folderIds = new Dictionary<string, string>();
        foreach (var f in copy.Folders)
        {
            var old = f.Id;
            f.ResetIdentity();
            folderIds[old] = f.Id;
        }
        foreach (var f in copy.Folders)
        {
            f.ParentId = f.ParentId is { } p && folderIds.TryGetValue(p, out var np) ? np : null;
        }

        foreach (var r in copy.Requests)
        {
            r.ResetIdentity();
            r.FolderId = r.FolderId is { } id && folderIds.TryGetValue(id, out var nf) ? nf : null;
            foreach (var s in r.SavedResponses)
                s.Id = Guid.NewGuid().ToString("N");
        }

        return copy;
    }

    public override string ToString() => Name;
}

/// <summary>A synced request or folder deleted locally; Revision is the base the delete is pushed against.</summary>
public record DeletedRequest(string Id, long Revision);

/// <summary>A push whose answer has not arrived: its key and what it sent (item id to content hash, empty for a delete).</summary>
public record PendingPush(string Key, Dictionary<string, string> Sent);
