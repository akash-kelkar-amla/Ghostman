using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Models;

public class EnvironmentSet : INotifyPropertyChanged, ISyncItem
{
    string name = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stays the same through renames (ADR 0029).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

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

    public ObservableCollection<Variable> Vars { get; set; } = new();

    /// <summary>Server revision this item was last synced at (0 = never synced) (ADR 0055).</summary>
    public long Revision { get; set; }

    /// <summary>Content hash at the last sync (ADR 0055).</summary>
    public string SyncedHash { get; set; } = "";

    string? changedBy;
    /// <inheritdoc/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChangedBy
    {
        get => changedBy;
        set { if (changedBy != value) { changedBy = value; PropertyChanged?.Invoke(this, new(nameof(ChangedBy))); } }
    }

    /// <summary>Hash of the non-secret variables' initial values (ADR 0055, ADR 0095).</summary>
    public string ContentHash()
    {
        var nonSecrets = Vars.Where(v => !v.Secret).Select(v => new { v.Key, Value = v.Initial, v.Enabled, v.Description }).ToList();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id,
            Name,
            Variables = nonSecrets
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    /// <summary>Creates a snapshot for syncing: initial values only, secrets blank (ADR 0055, ADR 0095).</summary>
    public EnvironmentDef Snapshot() => new(
        Id,
        Name,
        Vars.Select(SyncSecrets.ForUpload).ToList()
    );

    /// <summary>Applies server definition, preserving local secrets and overridden current values (ADR 0055, ADR 0095).</summary>
    public void CopyFrom(EnvironmentDef def)
    {
        Name = def.Name;
        if (def.Variables != null)
        {
            var merged = SyncSecrets.KeepLocal(def.Variables, Vars);
            Vars.Clear();
            foreach (var v in merged) Vars.Add(v);
        }
    }

    public override string ToString() => Name;
}
