using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
/// <summary><c>Inherit</c> takes the auth of the nearest folder above, else the collection's (ADR 0036).</summary>
public enum AuthType { None, Inherit, Bearer, Basic, ApiKey }

public class AuthDef
{
    public AuthType Type { get; set; } = AuthType.None;
    public string Token { get; set; } = "";
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";
    public string KeyName { get; set; } = "X-API-Key";
    public string KeyValue { get; set; } = "";
    public bool InQuery { get; set; }

    public AuthDef Clone() => (AuthDef)MemberwiseClone();
}
