using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
/// <summary><c>Inherit</c> takes the auth of the nearest folder above, else the collection's (ADR 0036).</summary>
public enum AuthType { None, Inherit, Bearer, Basic, ApiKey, OAuth1, OAuth2, Digest, Aws, Ntlm, Hawk }

/// <summary>Notifies so a request's Authorization tab mark and unsaved mark follow edits made in place.</summary>
[JsonConverter(typeof(AuthDefJsonConverter))]
public class AuthDef : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public AuthType Type { get; set => Set(ref field, value); }
    public string Token { get; set => Set(ref field, value); } = "";
    public string User { get; set => Set(ref field, value); } = "";
    public string Pass { get; set => Set(ref field, value); } = "";
    public string KeyName { get; set => Set(ref field, value); } = "X-API-Key";
    public string KeyValue { get; set => Set(ref field, value); } = "";
    public bool InQuery { get; set => Set(ref field, value); }

    public string OAuth1ConsumerKey { get; set => Set(ref field, value); } = "";
    public string OAuth1ConsumerSecret { get; set => Set(ref field, value); } = "";
    public string OAuth1Token { get; set => Set(ref field, value); } = "";
    public string OAuth1TokenSecret { get; set => Set(ref field, value); } = "";
    public string OAuth1SignatureMethod { get; set => Set(ref field, value); } = "HMAC-SHA1";
    public string OAuth1Timestamp { get; set => Set(ref field, value); } = "";
    public string OAuth1Nonce { get; set => Set(ref field, value); } = "";
    public string OAuth1Version { get; set => Set(ref field, value); } = "1.0";
    public string OAuth1Realm { get; set => Set(ref field, value); } = "";
    public string OAuth1CallbackUrl { get; set => Set(ref field, value); } = "";
    public string OAuth1Verifier { get; set => Set(ref field, value); } = "";
    public bool OAuth1AddParamsToHeader { get; set => Set(ref field, value); } = true;
    public bool OAuth1AddEmptyParamsToSign { get; set => Set(ref field, value); }
    public bool OAuth1IncludeBodyHash { get; set => Set(ref field, value); }

    public string OAuth2AccessToken { get; set => Set(ref field, value); } = "";
    public string OAuth2HeaderPrefix { get; set => Set(ref field, value); } = "Bearer";
    public string OAuth2AddTokenTo { get; set => Set(ref field, value); } = "Header";
    public string OAuth2GrantType { get; set => Set(ref field, value); } = "authorization_code";
    public string OAuth2AuthUrl { get; set => Set(ref field, value); } = "";
    public string OAuth2TokenUrl { get; set => Set(ref field, value); } = "";
    public string OAuth2ClientId { get; set => Set(ref field, value); } = "";
    public string OAuth2ClientSecret { get; set => Set(ref field, value); } = "";
    public string OAuth2Scope { get; set => Set(ref field, value); } = "";
    public string OAuth2RedirectUrl { get; set => Set(ref field, value); } = "";
    public string OAuth2State { get; set => Set(ref field, value); } = "";
    public string OAuth2Username { get; set => Set(ref field, value); } = "";
    public string OAuth2Password { get; set => Set(ref field, value); } = "";
    public string OAuth2ClientAuth { get; set => Set(ref field, value); } = "header";
    public string OAuth2RefreshToken { get; set => Set(ref field, value); } = "";

    public string DigestRealm { get; set => Set(ref field, value); } = "";
    public string DigestNonce { get; set => Set(ref field, value); } = "";
    public string DigestAlgorithm { get; set => Set(ref field, value); } = "MD5";
    public string DigestQop { get; set => Set(ref field, value); } = "";
    public string DigestNonceCount { get; set => Set(ref field, value); } = "";
    public string DigestClientNonce { get; set => Set(ref field, value); } = "";
    public string DigestOpaque { get; set => Set(ref field, value); } = "";
    public bool DigestDisableRetry { get; set => Set(ref field, value); }

    public string AwsAccessKey { get; set => Set(ref field, value); } = "";
    public string AwsSecretKey { get; set => Set(ref field, value); } = "";
    public string AwsRegion { get; set => Set(ref field, value); } = "us-east-1";
    public string AwsService { get; set => Set(ref field, value); } = "execute-api";
    public string AwsSessionToken { get; set => Set(ref field, value); } = "";
    public bool AwsAddToQuery { get; set => Set(ref field, value); }

    public string NtlmDomain { get; set => Set(ref field, value); } = "";
    public string NtlmWorkstation { get; set => Set(ref field, value); } = "";

    public string HawkId { get; set => Set(ref field, value); } = "";
    public string HawkKey { get; set => Set(ref field, value); } = "";
    public string HawkAlgorithm { get; set => Set(ref field, value); } = "sha256";
    public string HawkUser { get; set => Set(ref field, value); } = "";
    public string HawkNonce { get; set => Set(ref field, value); } = "";
    public string HawkExt { get; set => Set(ref field, value); } = "";
    public string HawkApp { get; set => Set(ref field, value); } = "";
    public string HawkDlg { get; set => Set(ref field, value); } = "";
    public string HawkTimestamp { get; set => Set(ref field, value); } = "";
    public bool HawkIncludePayloadHash { get; set => Set(ref field, value); }

    /// <summary>Summary of inherited auth when Type is Inherit (QA-048); not serialized.</summary>
    [JsonIgnore]
    public string? ParentAuthSummary { get; set => Set(ref field, value); }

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

/// <summary>
/// Preserves the exact 7-property wire shape for existing requests (keeping ContentHash and size unchanged)
/// while writing new auth-type fields only when they differ from their defaults. The fields are written in the order
/// <see cref="AuthDef"/> declares them, so moving one there changes the saved and synced JSON.
/// </summary>
sealed class AuthDefJsonConverter : JsonConverter<AuthDef>
{
    const int AlwaysWritten = 7; // Type to InQuery

    // By MetadataToken, which is declaration order; reflection promises no order of its own.
    static readonly PropertyInfo[] Fields = typeof(AuthDef).GetProperties()
        .Where(p => !p.IsDefined(typeof(JsonIgnoreAttribute))).OrderBy(p => p.MetadataToken).ToArray();
    static readonly Dictionary<string, PropertyInfo> ByName = Fields.ToDictionary(p => p.Name);
    static readonly object?[] Defaults = Array.ConvertAll(Fields, p => p.GetValue(new AuthDef()));

    public override AuthDef? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected object for AuthDef.");

        var a = new AuthDef();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return a;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var field = ByName.GetValueOrDefault(reader.GetString()!);
            reader.Read();
            if (field == null) reader.Skip();
            else if (field.PropertyType == typeof(string)) field.SetValue(a, Str(ref reader));
            else if (field.PropertyType == typeof(bool)) field.SetValue(a, Bool(ref reader));
            else if (reader.TokenType == JsonTokenType.String && Enum.TryParse<AuthType>(reader.GetString(), true, out var t)) a.Type = t;
            else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var ti)) a.Type = (AuthType)ti;
        }
        return a;
    }

    public override void Write(Utf8JsonWriter writer, AuthDef value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        for (var i = 0; i < Fields.Length; i++)
        {
            var v = Fields[i].GetValue(value);
            if (i >= AlwaysWritten && Equals(v, Defaults[i])) continue;
            if (v is bool b) writer.WriteBoolean(Fields[i].Name, b);
            else writer.WriteString(Fields[i].Name, v?.ToString());
        }
        writer.WriteEndObject();
    }

    static string Str(ref Utf8JsonReader r) => r.TokenType == JsonTokenType.String ? r.GetString() ?? "" : "";
    static bool Bool(ref Utf8JsonReader r) => r.TokenType == JsonTokenType.True || (r.TokenType != JsonTokenType.False && r.TokenType == JsonTokenType.String && bool.TryParse(r.GetString(), out var b) && b);
}
