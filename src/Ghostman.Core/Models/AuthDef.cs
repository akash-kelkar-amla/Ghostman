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
    AuthType type = AuthType.None;
    string token = "", user = "", pass = "", keyName = "X-API-Key", keyValue = "";
    string? parentAuthSummary;
    bool inQuery;

    // OAuth 1.0
    string oauth1ConsumerKey = "", oauth1ConsumerSecret = "", oauth1Token = "", oauth1TokenSecret = "";
    string oauth1SignatureMethod = "HMAC-SHA1", oauth1Timestamp = "", oauth1Nonce = "", oauth1Version = "1.0";
    string oauth1Realm = "", oauth1CallbackUrl = "", oauth1Verifier = "";
    bool oauth1AddParamsToHeader = true, oauth1AddEmptyParamsToSign, oauth1IncludeBodyHash;

    // OAuth 2.0
    string oauth2AccessToken = "", oauth2HeaderPrefix = "Bearer", oauth2AddTokenTo = "Header";
    string oauth2GrantType = "authorization_code", oauth2AuthUrl = "", oauth2TokenUrl = "";
    string oauth2ClientId = "", oauth2ClientSecret = "", oauth2Scope = "", oauth2RedirectUrl = "", oauth2State = "";
    string oauth2Username = "", oauth2Password = "", oauth2ClientAuth = "header", oauth2RefreshToken = "";

    // Digest
    string digestRealm = "", digestNonce = "", digestAlgorithm = "MD5", digestQop = "";
    string digestNonceCount = "", digestClientNonce = "", digestOpaque = "";
    bool digestDisableRetry;

    // AWS Signature v4
    string awsAccessKey = "", awsSecretKey = "", awsRegion = "us-east-1", awsService = "execute-api", awsSessionToken = "";
    bool awsAddToQuery;

    // NTLM
    string ntlmDomain = "", ntlmWorkstation = "";

    // Hawk
    string hawkId = "", hawkKey = "", hawkAlgorithm = "sha256", hawkUser = "", hawkNonce = "";
    string hawkExt = "", hawkApp = "", hawkDlg = "", hawkTimestamp = "";
    bool hawkIncludePayloadHash;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AuthType Type { get => type; set => Set(ref type, value); }
    public string Token { get => token; set => Set(ref token, value); }
    public string User { get => user; set => Set(ref user, value); }
    public string Pass { get => pass; set => Set(ref pass, value); }
    public string KeyName { get => keyName; set => Set(ref keyName, value); }
    public string KeyValue { get => keyValue; set => Set(ref keyValue, value); }
    public bool InQuery { get => inQuery; set => Set(ref inQuery, value); }

    public string OAuth1ConsumerKey { get => oauth1ConsumerKey; set => Set(ref oauth1ConsumerKey, value); }
    public string OAuth1ConsumerSecret { get => oauth1ConsumerSecret; set => Set(ref oauth1ConsumerSecret, value); }
    public string OAuth1Token { get => oauth1Token; set => Set(ref oauth1Token, value); }
    public string OAuth1TokenSecret { get => oauth1TokenSecret; set => Set(ref oauth1TokenSecret, value); }
    public string OAuth1SignatureMethod { get => oauth1SignatureMethod; set => Set(ref oauth1SignatureMethod, value); }
    public string OAuth1Timestamp { get => oauth1Timestamp; set => Set(ref oauth1Timestamp, value); }
    public string OAuth1Nonce { get => oauth1Nonce; set => Set(ref oauth1Nonce, value); }
    public string OAuth1Version { get => oauth1Version; set => Set(ref oauth1Version, value); }
    public string OAuth1Realm { get => oauth1Realm; set => Set(ref oauth1Realm, value); }
    public string OAuth1CallbackUrl { get => oauth1CallbackUrl; set => Set(ref oauth1CallbackUrl, value); }
    public string OAuth1Verifier { get => oauth1Verifier; set => Set(ref oauth1Verifier, value); }
    public bool OAuth1AddParamsToHeader { get => oauth1AddParamsToHeader; set => Set(ref oauth1AddParamsToHeader, value); }
    public bool OAuth1AddEmptyParamsToSign { get => oauth1AddEmptyParamsToSign; set => Set(ref oauth1AddEmptyParamsToSign, value); }
    public bool OAuth1IncludeBodyHash { get => oauth1IncludeBodyHash; set => Set(ref oauth1IncludeBodyHash, value); }

    public string OAuth2AccessToken { get => oauth2AccessToken; set => Set(ref oauth2AccessToken, value); }
    public string OAuth2HeaderPrefix { get => oauth2HeaderPrefix; set => Set(ref oauth2HeaderPrefix, value); }
    public string OAuth2AddTokenTo { get => oauth2AddTokenTo; set => Set(ref oauth2AddTokenTo, value); }
    public string OAuth2GrantType { get => oauth2GrantType; set => Set(ref oauth2GrantType, value); }
    public string OAuth2AuthUrl { get => oauth2AuthUrl; set => Set(ref oauth2AuthUrl, value); }
    public string OAuth2TokenUrl { get => oauth2TokenUrl; set => Set(ref oauth2TokenUrl, value); }
    public string OAuth2ClientId { get => oauth2ClientId; set => Set(ref oauth2ClientId, value); }
    public string OAuth2ClientSecret { get => oauth2ClientSecret; set => Set(ref oauth2ClientSecret, value); }
    public string OAuth2Scope { get => oauth2Scope; set => Set(ref oauth2Scope, value); }
    public string OAuth2RedirectUrl { get => oauth2RedirectUrl; set => Set(ref oauth2RedirectUrl, value); }
    public string OAuth2State { get => oauth2State; set => Set(ref oauth2State, value); }
    public string OAuth2Username { get => oauth2Username; set => Set(ref oauth2Username, value); }
    public string OAuth2Password { get => oauth2Password; set => Set(ref oauth2Password, value); }
    public string OAuth2ClientAuth { get => oauth2ClientAuth; set => Set(ref oauth2ClientAuth, value); }
    public string OAuth2RefreshToken { get => oauth2RefreshToken; set => Set(ref oauth2RefreshToken, value); }

    public string DigestRealm { get => digestRealm; set => Set(ref digestRealm, value); }
    public string DigestNonce { get => digestNonce; set => Set(ref digestNonce, value); }
    public string DigestAlgorithm { get => digestAlgorithm; set => Set(ref digestAlgorithm, value); }
    public string DigestQop { get => digestQop; set => Set(ref digestQop, value); }
    public string DigestNonceCount { get => digestNonceCount; set => Set(ref digestNonceCount, value); }
    public string DigestClientNonce { get => digestClientNonce; set => Set(ref digestClientNonce, value); }
    public string DigestOpaque { get => digestOpaque; set => Set(ref digestOpaque, value); }
    public bool DigestDisableRetry { get => digestDisableRetry; set => Set(ref digestDisableRetry, value); }

    public string AwsAccessKey { get => awsAccessKey; set => Set(ref awsAccessKey, value); }
    public string AwsSecretKey { get => awsSecretKey; set => Set(ref awsSecretKey, value); }
    public string AwsRegion { get => awsRegion; set => Set(ref awsRegion, value); }
    public string AwsService { get => awsService; set => Set(ref awsService, value); }
    public string AwsSessionToken { get => awsSessionToken; set => Set(ref awsSessionToken, value); }
    public bool AwsAddToQuery { get => awsAddToQuery; set => Set(ref awsAddToQuery, value); }

    public string NtlmDomain { get => ntlmDomain; set => Set(ref ntlmDomain, value); }
    public string NtlmWorkstation { get => ntlmWorkstation; set => Set(ref ntlmWorkstation, value); }

    public string HawkId { get => hawkId; set => Set(ref hawkId, value); }
    public string HawkKey { get => hawkKey; set => Set(ref hawkKey, value); }
    public string HawkAlgorithm { get => hawkAlgorithm; set => Set(ref hawkAlgorithm, value); }
    public string HawkUser { get => hawkUser; set => Set(ref hawkUser, value); }
    public string HawkNonce { get => hawkNonce; set => Set(ref hawkNonce, value); }
    public string HawkExt { get => hawkExt; set => Set(ref hawkExt, value); }
    public string HawkApp { get => hawkApp; set => Set(ref hawkApp, value); }
    public string HawkDlg { get => hawkDlg; set => Set(ref hawkDlg, value); }
    public string HawkTimestamp { get => hawkTimestamp; set => Set(ref hawkTimestamp, value); }
    public bool HawkIncludePayloadHash { get => hawkIncludePayloadHash; set => Set(ref hawkIncludePayloadHash, value); }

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
