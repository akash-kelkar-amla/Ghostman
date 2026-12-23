using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Ghostman.Core.Storage;

/// <summary>
/// Where the key that encrypts secret values comes from (ADR 0031). The one part that differs per operating
/// system: Windows protects it with DPAPI; macOS and Linux get theirs with the port.
/// </summary>
public interface IDeviceKeyStore
{
    /// <summary>The 32-byte key of this device and user, created on first use. Null when the system offers no way to protect one: secrets are then never saved.</summary>
    byte[]? Key();
}

public static class DeviceKeys
{
    /// <summary>A system without a secret store: secret values live for the session only.</summary>
    public static readonly IDeviceKeyStore None = new NoKey();

    sealed class NoKey : IDeviceKeyStore
    {
        public byte[]? Key() => null;
    }
}

/// <summary>Encrypts one secret value at a time with the device key (AES-256-GCM, a fresh nonce per value).</summary>
public sealed class SecretCipher(byte[] key)
{
    const string Prefix = "v1:";
    const int NonceSize = 12, TagSize = 16;

    /// <summary>"v1:" and the base64 of nonce, tag and cipher text.</summary>
    public string Protect(string plain)
    {
        var text = Encoding.UTF8.GetBytes(plain);
        var packed = new byte[NonceSize + TagSize + text.Length];
        RandomNumberGenerator.Fill(packed.AsSpan(0, NonceSize));
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(packed.AsSpan(0, NonceSize), text, packed.AsSpan(NonceSize + TagSize), packed.AsSpan(NonceSize, TagSize));
        return Prefix + Convert.ToBase64String(packed);
    }

    /// <summary>The plain value; null when <paramref name="stored"/> was not written with this key or was altered.</summary>
    public string? Unprotect(string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var packed = new byte[stored.Length];
        if (!Convert.TryFromBase64String(stored[Prefix.Length..], packed, out var length) || length < NonceSize + TagSize) return null;
        var text = new byte[length - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(packed.AsSpan(0, NonceSize), packed.AsSpan(NonceSize + TagSize, text.Length), packed.AsSpan(NonceSize, TagSize), text);
            return Encoding.UTF8.GetString(text);
        }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>
/// The one list of what is secret in a data.json (ADR 0031, point 4): the value of a variable marked Secret, and
/// the password, token and API key of every request, collection and folder, wherever one or a variable is saved, and
/// the value of a credential header (Authorization, Cookie, X-API-Key, ...) typed into a request's Headers (ADR 0083).
/// </summary>
public static class Secrets
{
    public static readonly IReadOnlyList<string> AuthFields = new[]
    {
        "Pass", "Token", "KeyValue",
        "OAuth1ConsumerSecret", "OAuth1Token", "OAuth1TokenSecret",
        "OAuth2AccessToken", "OAuth2ClientSecret", "OAuth2Password", "OAuth2RefreshToken",
        "AwsSecretKey", "AwsSessionToken",
        "HawkKey",
    };

    /// <summary>Header names whose value is a credential and is kept like an auth secret (ADR 0083).</summary>
    public static readonly HashSet<string> CredentialHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "X-API-Key", "Api-Key", "X-Auth-Token",
    };

    /// <summary>
    /// Replaces every non-empty secret value in <paramref name="root"/> by what <paramref name="map"/> makes of it. Returns how many there were.
    /// <paramref name="headers"/> false leaves credential headers out (a file older than ADR 0083 holds them in plain text).
    /// </summary>
    public static int Transform(JsonObject root, Func<string, string> map, bool headers = true)
    {
        var count = 0;

        void Field(JsonObject owner, string name)
        {
            if (DataMigrations.Text(owner[name]) is not { Length: > 0 } value) return;
            owner[name] = map(value);
            count++;
        }

        void Variables(JsonNode? list)
        {
            foreach (var variable in DataMigrations.Objects(list))
                if (variable["Secret"] is JsonValue secret && secret.TryGetValue<bool>(out var yes) && yes)
                {
                    Field(variable, "Value");
                    Field(variable, "Initial"); // ADR 0095
                }
        }

        // A request, or a collection or folder with an auth of its own (ADR 0036).
        void Request(JsonObject request)
        {
            if (headers)
                foreach (var header in DataMigrations.Objects(request["Headers"]))
                    if (DataMigrations.Text(header["Key"])?.Trim() is { } key && CredentialHeaders.Contains(key)) Field(header, "Value");
            Field(request, "GraphQLConnectionParams");   // connection_init usually carries a token (ADR 0094)
            if (request["Auth"] is not JsonObject auth) return;
            foreach (var name in AuthFields) Field(auth, name);
        }

        foreach (var collection in DataMigrations.Objects(root["Collections"]))
        {
            Variables(collection["Variables"]);
            Request(collection);
            foreach (var folder in DataMigrations.Objects(collection["Folders"])) Request(folder);
            foreach (var request in DataMigrations.Objects(collection["Requests"])) Request(request);
        }
        foreach (var env in DataMigrations.Objects(root["Envs"])) Variables(env["Vars"]);
        Variables(root["Globals"]);
        foreach (var request in DataMigrations.Objects(root["History"])) Request(request);
        foreach (var tab in DataMigrations.Objects((root["Ui"] as JsonObject)?["Tabs"]))
            if (tab["Request"] is JsonObject request) Request(request);
        if (root["Settings"] is JsonObject settings)
        {
            Field(settings, "GeminiApiKey");
            if (settings["Ai"] is JsonObject ai && ai["Providers"] is JsonObject providers)
            {
                foreach (var entry in providers)
                {
                    if (entry.Value is JsonObject providerConfig)
                        Field(providerConfig, "ApiKey");
                }
            }
            if (settings["Proxy"] is JsonObject proxy) Field(proxy, "Password");
            foreach (var cert in DataMigrations.Objects(settings["ClientCertificates"])) Field(cert, "Passphrase");
        }
        return count;
    }
}
