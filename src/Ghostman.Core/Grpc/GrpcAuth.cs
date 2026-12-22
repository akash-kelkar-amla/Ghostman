using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Grpc;

/// <summary>
/// A gRPC request's auth as metadata (ADR 0080). Only the kinds that are a header carry over: Bearer, Basic, API key
/// in a header and an OAuth 2.0 token in a header. The others sign or negotiate an HTTP request (OAuth 1.0, AWS, Hawk,
/// Digest, NTLM) or use the query string, which a gRPC call does not have, so they are refused with a message.
/// </summary>
public static class GrpcAuth
{
    /// <summary>
    /// The metadata for <paramref name="auth"/> (the effective auth, inheritance already applied), with
    /// <paramref name="resolve"/> filling in variables; or an error when gRPC cannot carry this kind.
    /// </summary>
    public static (IReadOnlyList<KeyValue> Metadata, string? Error) Metadata(AuthDef auth, Func<string, string> resolve)
    {
        switch (auth.Type)
        {
            case AuthType.None or AuthType.Inherit:
                return ([], null);
            case AuthType.Bearer:
                return (Authorization("Bearer", resolve(auth.Token)), null);
            case AuthType.Basic:
                var pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{resolve(auth.User)}:{resolve(auth.Pass)}"));
                return ([Entry("authorization", "Basic " + pair)], null);
            case AuthType.ApiKey when !auth.InQuery:
                var name = resolve(auth.KeyName).Trim();
                return (name == "" ? [] : [Entry(name.ToLowerInvariant(), resolve(auth.KeyValue))], null);
            case AuthType.ApiKey:
                return ([], "gRPC calls have no query string: untick \"Send in the query string\" to send the API key as metadata.");
            case AuthType.OAuth2 when string.Equals(auth.OAuth2AddTokenTo, "Query", StringComparison.OrdinalIgnoreCase):
                return ([], "gRPC calls have no query string: set the OAuth 2.0 token to be added to the header.");
            case AuthType.OAuth2:
                var prefix = string.IsNullOrWhiteSpace(auth.OAuth2HeaderPrefix) ? "Bearer" : resolve(auth.OAuth2HeaderPrefix).Trim();
                return (Authorization(prefix, resolve(auth.OAuth2AccessToken)), null);
            default:
                return ([], $"{Name(auth.Type)} auth cannot be sent with gRPC. Use Bearer, Basic, API key or OAuth 2.0, or add the metadata yourself.");
        }
    }

    /// <summary><c>authorization: {prefix} {token}</c>; a prefix typed into the token is not doubled, and no token sends nothing.</summary>
    static IReadOnlyList<KeyValue> Authorization(string prefix, string token)
    {
        token = token.Trim();
        if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (token.Length == prefix.Length || char.IsWhiteSpace(token[prefix.Length])))
            token = token[prefix.Length..].TrimStart();
        return token == "" ? [] : [Entry("authorization", $"{prefix} {token}")];
    }

    static KeyValue Entry(string key, string value) => new() { Key = key, Value = value };

    static string Name(AuthType type) => type switch
    {
        AuthType.OAuth1 => "OAuth 1.0",
        AuthType.Aws => "AWS Signature",
        AuthType.Ntlm => "NTLM",
        _ => type.ToString(),
    };
}
