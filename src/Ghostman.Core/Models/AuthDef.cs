using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
/// <summary><c>Inherit</c> takes the auth of the nearest folder above, else the collection's (ADR 0036).</summary>
public enum AuthType { None, Inherit, Bearer, Basic, ApiKey }

/// <summary>Notifies so a request's Authorization tab mark and unsaved mark follow edits made in place.</summary>
public class AuthDef : INotifyPropertyChanged
{
    AuthType type = AuthType.None;
    string token = "", user = "", pass = "", keyName = "X-API-Key", keyValue = "";
    string? parentAuthSummary;
    bool inQuery;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AuthType Type { get => type; set => Set(ref type, value); }
    public string Token { get => token; set => Set(ref token, value); }
    public string User { get => user; set => Set(ref user, value); }
    public string Pass { get => pass; set => Set(ref pass, value); }
    public string KeyName { get => keyName; set => Set(ref keyName, value); }
    public string KeyValue { get => keyValue; set => Set(ref keyValue, value); }
    public bool InQuery { get => inQuery; set => Set(ref inQuery, value); }

    /// <summary>Summary of inherited auth when Type is Inherit (QA-048); not serialized.</summary>
    [JsonIgnore]
    public string? ParentAuthSummary { get => parentAuthSummary; set => Set(ref parentAuthSummary, value); }

    /// <summary>A copy that keeps none of this one's listeners.</summary>
    public AuthDef Clone()
    {
        var copy = (AuthDef)MemberwiseClone();
        copy.PropertyChanged = null;
        return copy;
    }

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}
