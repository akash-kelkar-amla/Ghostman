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

    /// <summary>Hash of non-secret variables (secrets excluded) (ADR 0055).</summary>
    public string ContentHash()
    {
        var nonSecrets = Vars.Where(v => !v.Secret).Select(v => new { v.Key, v.Value, v.Enabled, v.Description }).ToList();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id,
            Name,
            Variables = nonSecrets
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    /// <summary>Creates a snapshot with secret values blanked for syncing (ADR 0055).</summary>
    public EnvironmentDef Snapshot() => new(
        Id,
        Name,
        Vars.Select(v => new Variable
        {
            Key = v.Key,
            Value = v.Secret ? "" : v.Value,
            Enabled = v.Enabled,
            Description = v.Description,
            Secret = v.Secret
        }).ToList()
    );

    /// <summary>Applies server definition, preserving existing local secret values (ADR 0055).</summary>
    public void CopyFrom(EnvironmentDef def)
    {
        Name = def.Name;
        if (def.Variables != null)
        {
            var existingSecrets = Vars.Where(v => v.Secret && !string.IsNullOrEmpty(v.Value)).ToDictionary(v => v.Key, v => v.Value);
            Vars.Clear();
            foreach (var v in def.Variables)
            {
                var val = v.Value;
                if (v.Secret && existingSecrets.TryGetValue(v.Key, out var localVal))
                    val = localVal;
                Vars.Add(new Variable
                {
                    Key = v.Key,
                    Value = val,
                    Enabled = v.Enabled,
                    Description = v.Description,
                    Secret = v.Secret
                });
            }
        }
    }

    public override string ToString() => Name;
}
