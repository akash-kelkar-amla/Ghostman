using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuthType { None, Bearer, Basic, ApiKey }

public class AuthDef
{
    public AuthType Type { get; set; } = AuthType.None;
    public string Token { get; set; } = "";
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";
    public string KeyName { get; set; } = "X-API-Key";
    public string KeyValue { get; set; } = "";
    public bool InQuery { get; set; }
}
