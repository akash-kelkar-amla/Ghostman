using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

public class Collection : INotifyPropertyChanged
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

    public ObservableCollection<RequestDef> Requests { get; set; } = new();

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
    /// <summary>Server revision this collection was last pulled at.</summary>
    public long SyncRevision { get; set; }
    /// <summary>Synced requests removed locally, still to be deleted on the server.</summary>
    public List<DeletedRequest> PendingDeletes { get; set; } = new();

    /// <summary>Turns the collection back into a purely local one (stopped sharing, left, or lost access), keeping its requests.</summary>
    public void Unshare()
    {
        SharedId = null;
        SyncRevision = 0;
        PendingDeletes.Clear();
        foreach (var r in Requests) { r.Revision = 0; r.SyncedHash = ""; } // a later share starts from scratch
    }

    /// <summary>Removes a request and, if it was synced, remembers to delete it on the server too.</summary>
    public bool RemoveRequest(RequestDef r)
    {
        if (!Requests.Remove(r)) return false;
        if (SharedId != null && r.Revision > 0) PendingDeletes.Add(new(r.Id, r.Revision));
        return true;
    }

    /// <summary>Independent deep copy, requests and their saved responses included. The copy is not shared.</summary>
    public Collection Duplicate()
    {
        var copy = JsonSerializer.Deserialize<Collection>(JsonSerializer.Serialize(this))!;
        copy.SharedId = null;
        copy.SyncRevision = 0;
        copy.PendingDeletes = new();
        for (int i = 0; i < copy.Requests.Count; i++) copy.Requests[i] = copy.Requests[i].Duplicate();
        return copy;
    }

    public override string ToString() => Name;
}

/// <summary>A synced request deleted locally; Revision is the base the delete is pushed against.</summary>
public record DeletedRequest(string Id, long Revision);
