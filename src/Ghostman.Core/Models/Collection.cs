using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;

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

    /// <summary>Server id when the collection is shared (null = local only).</summary>
    public string? SharedId { get; set; }
    /// <summary>Server revision this collection was last pulled at.</summary>
    public long SyncRevision { get; set; }
    /// <summary>Synced requests removed locally, still to be deleted on the server.</summary>
    public List<DeletedRequest> PendingDeletes { get; set; } = new();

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
