using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>
/// Computes HTTP authorization headers and signed query parameters for OAuth 1.0, OAuth 2.0,
/// Digest, AWS Signature v4, and Hawk authentication schemes.
/// </summary>
public static partial class AuthSigner
{
    static readonly string EmptySha256 = Hex(SHA256.HashData([]));

    // ---- OAuth 1.0 (RFC 5849) ----

    public static void ApplyOAuth1(HttpRequestMessage req, RequestDef r, AuthDef a, EnvironmentSet? env)
    {
        var consumerKey = Resolve(a.OAuth1ConsumerKey, env);
        var consumerSecret = Resolve(a.OAuth1ConsumerSecret, env);
        var token = Resolve(a.OAuth1Token, env);
        var tokenSecret = Resolve(a.OAuth1TokenSecret, env);
        var sigMethod = string.IsNullOrWhiteSpace(a.OAuth1SignatureMethod) ? "HMAC-SHA1" : Resolve(a.OAuth1SignatureMethod, env).Trim().ToUpperInvariant();
        var timestamp = string.IsNullOrWhiteSpace(a.OAuth1Timestamp)
            ? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            : Resolve(a.OAuth1Timestamp, env).Trim();
        var nonce = string.IsNullOrWhiteSpace(a.OAuth1Nonce)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()
            : Resolve(a.OAuth1Nonce, env).Trim();
        var version = string.IsNullOrWhiteSpace(a.OAuth1Version) ? "1.0" : Resolve(a.OAuth1Version, env).Trim();
        var callback = Resolve(a.OAuth1CallbackUrl, env).Trim();
        var verifier = Resolve(a.OAuth1Verifier, env).Trim();
        var realm = Resolve(a.OAuth1Realm, env).Trim();

        var oauthParams = new List<(string Key, string Value)>
        {
            ("oauth_consumer_key", consumerKey),
            ("oauth_nonce", nonce),
            ("oauth_signature_method", sigMethod),
            ("oauth_timestamp", timestamp),
            ("oauth_version", version),
        };
        if (token.Length > 0 || a.OAuth1AddEmptyParamsToSign) oauthParams.Add(("oauth_token", token));
        if (callback.Length > 0 || a.OAuth1AddEmptyParamsToSign) oauthParams.Add(("oauth_callback", callback));
        if (verifier.Length > 0 || a.OAuth1AddEmptyParamsToSign) oauthParams.Add(("oauth_verifier", verifier));

        if (a.OAuth1IncludeBodyHash && req.Content != null && r.BodyType != BodyType.UrlEncoded)
        {
            var bodyBytes = ReadContentBytes(req.Content);
            var hash = sigMethod == "HMAC-SHA256"
                ? Convert.ToBase64String(SHA256.HashData(bodyBytes))
                : Convert.ToBase64String(SHA1.HashData(bodyBytes));
            oauthParams.Add(("oauth_body_hash", hash));
        }

        // Collect all parameters for the signature base string (query + form-urlencoded + oauth_*).
        var signParams = new List<(string Key, string Value)>(oauthParams);
        var uri = req.RequestUri!;
        if (!string.IsNullOrEmpty(uri.Query))
            signParams.AddRange(ParseQueryPairs(uri.Query));

        if (r.BodyType == BodyType.UrlEncoded && r.Method is not ("GET" or "HEAD"))
        {
            foreach (var f in r.UrlEncodedFields)
                if (f.Enabled && f.Key.Length > 0)
                    signParams.Add((Resolve(f.Key, env), Resolve(f.Value, env)));
        }

        var normalized = string.Join("&", signParams
            .Select(p => (K: Rfc5849Encode(p.Key), V: Rfc5849Encode(p.Value)))
            .OrderBy(p => p.K, StringComparer.Ordinal)
            .ThenBy(p => p.V, StringComparer.Ordinal)
            .Select(p => $"{p.K}={p.V}"));

        var baseUrl = $"{uri.Scheme.ToLowerInvariant()}://{uri.Authority.ToLowerInvariant()}{uri.AbsolutePath}";
        var baseString = $"{req.Method.Method.ToUpperInvariant()}&{Rfc5849Encode(baseUrl)}&{Rfc5849Encode(normalized)}";
        var signingKey = $"{Rfc5849Encode(consumerSecret)}&{Rfc5849Encode(tokenSecret)}";

        var signature = sigMethod switch
        {
            "PLAINTEXT" => signingKey,
            "HMAC-SHA256" => Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(baseString))),
            _ => Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(baseString))),
        };

        oauthParams.Add(("oauth_signature", signature));

        if (a.OAuth1AddParamsToHeader)
        {
            var headerParts = new List<string>();
            if (realm.Length > 0) headerParts.Add($"realm=\"{Rfc5849Encode(realm)}\"");
            foreach (var (k, v) in oauthParams.OrderBy(p => p.Key, StringComparer.Ordinal))
                headerParts.Add($"{Rfc5849Encode(k)}=\"{Rfc5849Encode(v)}\"");
            req.Headers.Remove("Authorization");
            req.Headers.TryAddWithoutValidation("Authorization", "OAuth " + string.Join(", ", headerParts));
        }
        else
        {
            var query = string.Join("&", oauthParams.Select(p => $"{Rfc5849Encode(p.Key)}={Rfc5849Encode(p.Value)}"));
            req.RequestUri = new Uri(RequestBuilder.AppendQuery(uri.OriginalString, query));
        }
    }

    public static string Rfc5849Encode(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '-' or '.' or '_' or '~')
                sb.Append(c);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    // ---- OAuth 2.0 ----

    public static void ApplyOAuth2(HttpRequestMessage req, AuthDef a, EnvironmentSet? env)
    {
        var token = Resolve(a.OAuth2AccessToken, env).Trim();
        if (token.Length == 0) return;

        if (string.Equals(a.OAuth2AddTokenTo, "Query", StringComparison.OrdinalIgnoreCase))
        {
            req.RequestUri = new Uri(RequestBuilder.AppendQuery(req.RequestUri!.OriginalString, "access_token=" + Uri.EscapeDataString(token)));
            return;
        }

        var prefix = string.IsNullOrWhiteSpace(a.OAuth2HeaderPrefix) ? "Bearer" : Resolve(a.OAuth2HeaderPrefix, env).Trim();
        if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (token.Length == prefix.Length || char.IsWhiteSpace(token[prefix.Length])))
            token = token[prefix.Length..].TrimStart();

        req.Headers.Remove("Authorization");
        req.Headers.TryAddWithoutValidation("Authorization", $"{prefix} {token}");
    }

    // ---- Digest Auth (RFC 2617 / RFC 7616) ----

    public static bool TryApplyDigest(HttpRequestMessage req, AuthDef a, EnvironmentSet? env, string? wwwAuthenticateHeader = null)
    {
        var user = Resolve(a.User, env);
        var pass = Resolve(a.Pass, env);

        var challenge = wwwAuthenticateHeader != null ? ParseDigestChallenge(wwwAuthenticateHeader) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var realm = challenge.GetValueOrDefault("realm", Resolve(a.DigestRealm, env));
        var nonce = challenge.GetValueOrDefault("nonce", Resolve(a.DigestNonce, env));
        if (string.IsNullOrEmpty(nonce)) return false;

        var qopRaw = challenge.GetValueOrDefault("qop", Resolve(a.DigestQop, env));
        var qop = SelectQop(qopRaw);
        var algorithm = challenge.GetValueOrDefault("algorithm", string.IsNullOrWhiteSpace(a.DigestAlgorithm) ? "MD5" : Resolve(a.DigestAlgorithm, env));
        var opaque = challenge.GetValueOrDefault("opaque", Resolve(a.DigestOpaque, env));

        var nc = string.IsNullOrWhiteSpace(a.DigestNonceCount) ? "00000001" : Resolve(a.DigestNonceCount, env);
        var cnonce = string.IsNullOrWhiteSpace(a.DigestClientNonce)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()
            : Resolve(a.DigestClientNonce, env);

        var uri = req.RequestUri!.PathAndQuery;
        var method = req.Method.Method.ToUpperInvariant();

        var ha1 = DigestHash(algorithm, $"{user}:{realm}:{pass}");
        if (algorithm.EndsWith("-sess", StringComparison.OrdinalIgnoreCase))
            ha1 = DigestHash(algorithm, $"{ha1}:{nonce}:{cnonce}");

        var ha2Input = string.Equals(qop, "auth-int", StringComparison.OrdinalIgnoreCase)
            ? $"{method}:{uri}:{DigestHash(algorithm, ReadContentBytes(req.Content))}"
            : $"{method}:{uri}";
        var ha2 = DigestHash(algorithm, ha2Input);

        var response = string.IsNullOrEmpty(qop)
            ? DigestHash(algorithm, $"{ha1}:{nonce}:{ha2}")
            : DigestHash(algorithm, $"{ha1}:{nonce}:{nc}:{cnonce}:{qop}:{ha2}");

        var parts = new List<string>
        {
            $"username=\"{EscapeQuoted(user)}\"",
            $"realm=\"{EscapeQuoted(realm)}\"",
            $"nonce=\"{EscapeQuoted(nonce)}\"",
            $"uri=\"{EscapeQuoted(uri)}\"",
            $"algorithm={algorithm}",
            $"response=\"{response}\"",
        };
        if (!string.IsNullOrEmpty(opaque)) parts.Add($"opaque=\"{EscapeQuoted(opaque)}\"");
        if (!string.IsNullOrEmpty(qop))
        {
            parts.Add($"qop={qop}");
            parts.Add($"nc={nc}");
            parts.Add($"cnonce=\"{EscapeQuoted(cnonce)}\"");
        }

        req.Headers.Remove("Authorization");
        req.Headers.TryAddWithoutValidation("Authorization", "Digest " + string.Join(", ", parts));
        return true;
    }

    static string SelectQop(string qopRaw)
    {
        if (string.IsNullOrWhiteSpace(qopRaw)) return "";
        var options = qopRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (options.Any(o => o.Equals("auth", StringComparison.OrdinalIgnoreCase))) return "auth";
        if (options.Any(o => o.Equals("auth-int", StringComparison.OrdinalIgnoreCase))) return "auth-int";
        return options[0];
    }

    static string DigestHash(string algorithm, string input) => DigestHash(algorithm, Encoding.UTF8.GetBytes(input));

    static string DigestHash(string algorithm, byte[] input)
    {
        var baseAlg = algorithm.EndsWith("-sess", StringComparison.OrdinalIgnoreCase)
            ? algorithm[..^5]
            : algorithm;
        byte[] bytes = baseAlg.ToUpperInvariant() switch
        {
            "SHA-256" => SHA256.HashData(input),
            "SHA-512" or "SHA-512-256" => SHA512.HashData(input)[..32],
            _ => MD5.HashData(input),
        };
        return Hex(bytes);
    }

    [GeneratedRegex(@"(\w+)\s*=\s*(?:""([^""]*)""|([^,\s]+))")]
    private static partial Regex DigestChallengeParamRegex();

    internal static Dictionary<string, string> ParseDigestChallenge(string header)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var body = header.Trim();
        if (body.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
            body = body[7..];
        foreach (Match m in DigestChallengeParamRegex().Matches(body))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            dict[m.Groups[1].Value] = val;
        }
        return dict;
    }

    // ---- AWS Signature Version 4 ----

    public static void ApplyAwsSigV4(HttpRequestMessage req, AuthDef a, EnvironmentSet? env)
    {
        var accessKey = Resolve(a.AwsAccessKey, env).Trim();
        var secretKey = Resolve(a.AwsSecretKey, env).Trim();
        if (accessKey.Length == 0 || secretKey.Length == 0) return;

        var region = string.IsNullOrWhiteSpace(a.AwsRegion) ? "us-east-1" : Resolve(a.AwsRegion, env).Trim();
        var service = string.IsNullOrWhiteSpace(a.AwsService) ? "execute-api" : Resolve(a.AwsService, env).Trim();
        var sessionToken = Resolve(a.AwsSessionToken, env).Trim();

        var uri = req.RequestUri!;
        var amzDate = req.Headers.TryGetValues("X-Amz-Date", out var existingDate)
            ? existingDate.First()
            : DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = amzDate.Length >= 8 ? amzDate[..8] : DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        var payloadHash = a.AwsAddToQuery
            ? "UNSIGNED-PAYLOAD"
            : req.Content == null ? EmptySha256 : Hex(SHA256.HashData(ReadContentBytes(req.Content)));

        if (string.IsNullOrEmpty(req.Headers.Host))
            req.Headers.Host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";

        if (!a.AwsAddToQuery)
        {
            if (!req.Headers.Contains("X-Amz-Date"))
                req.Headers.TryAddWithoutValidation("X-Amz-Date", amzDate);
            if (!req.Headers.Contains("X-Amz-Content-Sha256"))
                req.Headers.TryAddWithoutValidation("X-Amz-Content-Sha256", payloadHash);
            if (sessionToken.Length > 0 && !req.Headers.Contains("X-Amz-Security-Token"))
                req.Headers.TryAddWithoutValidation("X-Amz-Security-Token", sessionToken);
        }

        var canonicalUri = CanonicalAwsPath(uri.AbsolutePath);
        var queryPairs = ParseQueryPairs(uri.Query);

        var scope = $"{dateStamp}/{region}/{service}/aws4_request";

        if (a.AwsAddToQuery)
        {
            var signedHeaders = "host";
            queryPairs.Add(("X-Amz-Algorithm", "AWS4-HMAC-SHA256"));
            queryPairs.Add(("X-Amz-Credential", $"{accessKey}/{scope}"));
            queryPairs.Add(("X-Amz-Date", amzDate));
            queryPairs.Add(("X-Amz-Expires", "86400"));
            if (sessionToken.Length > 0) queryPairs.Add(("X-Amz-Security-Token", sessionToken));
            queryPairs.Add(("X-Amz-SignedHeaders", signedHeaders));

            var canonicalQuery = CanonicalAwsQuery(queryPairs);
            var canonicalHeaders = $"host:{req.Headers.Host}\n";
            var canonicalRequest = $"{req.Method.Method.ToUpperInvariant()}\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
            var signature = ComputeAwsSignature(secretKey, dateStamp, region, service, amzDate, scope, canonicalRequest);

            queryPairs.Add(("X-Amz-Signature", signature));
            var baseUri = uri.GetLeftPart(UriPartial.Path);
            req.RequestUri = new Uri($"{baseUri}?{CanonicalAwsQuery(queryPairs)}{uri.Fragment}");
            return;
        }

        var headersToSign = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = req.Headers.Host!,
        };
        foreach (var h in req.Headers)
        {
            var lower = h.Key.ToLowerInvariant();
            if (lower == "authorization" || lower == "user-agent") continue;
            headersToSign[lower] = string.Join(",", h.Value.Select(v => CollapseSpaces(v.Trim())));
        }
        if (req.Content != null)
        {
            foreach (var h in req.Content.Headers)
            {
                var lower = h.Key.ToLowerInvariant();
                if (lower == "content-length") continue;
                headersToSign[lower] = string.Join(",", h.Value.Select(v => CollapseSpaces(v.Trim())));
            }
        }

        var signedHeaderNames = string.Join(";", headersToSign.Keys);
        var canonicalHeadersBlock = string.Concat(headersToSign.Select(kv => $"{kv.Key}:{kv.Value}\n"));
        var canonicalQueryHeader = CanonicalAwsQuery(queryPairs);
        var canonicalReq = $"{req.Method.Method.ToUpperInvariant()}\n{canonicalUri}\n{canonicalQueryHeader}\n{canonicalHeadersBlock}\n{signedHeaderNames}\n{payloadHash}";

        var sig = ComputeAwsSignature(secretKey, dateStamp, region, service, amzDate, scope, canonicalReq);
        req.Headers.Remove("Authorization");
        req.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedHeaderNames}, Signature={sig}");
    }

    static string ComputeAwsSignature(string secretKey, string dateStamp, string region, string service, string amzDate, string scope, string canonicalRequest)
    {
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}";
        var kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(dateStamp));
        var kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
        var kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes(service));
        var kSigning = HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
        return Hex(HMACSHA256.HashData(kSigning, Encoding.UTF8.GetBytes(stringToSign)));
    }

    static string CanonicalAwsPath(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || absolutePath == "/") return "/";
        var segments = absolutePath.Split('/');
        return string.Join("/", segments.Select(s => Rfc5849Encode(Uri.UnescapeDataString(s))));
    }

    static string CanonicalAwsQuery(IEnumerable<(string Key, string Value)> pairs) =>
        string.Join("&", pairs
            .Select(p => (K: Rfc5849Encode(p.Key), V: Rfc5849Encode(p.Value)))
            .OrderBy(p => p.K, StringComparer.Ordinal)
            .ThenBy(p => p.V, StringComparer.Ordinal)
            .Select(p => $"{p.K}={p.V}"));

    // ---- Hawk Authentication ----

    public static void ApplyHawk(HttpRequestMessage req, AuthDef a, EnvironmentSet? env)
    {
        var id = Resolve(a.HawkId, env).Trim();
        var key = Resolve(a.HawkKey, env);
        if (id.Length == 0) return;

        var alg = string.IsNullOrWhiteSpace(a.HawkAlgorithm) ? "sha256" : Resolve(a.HawkAlgorithm, env).Trim().ToLowerInvariant();
        var ts = string.IsNullOrWhiteSpace(a.HawkTimestamp)
            ? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            : Resolve(a.HawkTimestamp, env).Trim();
        var nonce = string.IsNullOrWhiteSpace(a.HawkNonce)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()
            : Resolve(a.HawkNonce, env).Trim();
        var ext = Resolve(a.HawkExt, env);
        var app = Resolve(a.HawkApp, env).Trim();
        var dlg = Resolve(a.HawkDlg, env).Trim();

        var uri = req.RequestUri!;
        var host = uri.Host;
        var port = uri.Port.ToString(CultureInfo.InvariantCulture);

        var payloadHash = "";
        if (a.HawkIncludePayloadHash && req.Content != null)
        {
            var contentType = req.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            var bodyBytes = ReadContentBytes(req.Content);
            var prefix = Encoding.UTF8.GetBytes($"hawk.1.payload\n{contentType}\n");
            var suffix = Encoding.UTF8.GetBytes("\n");
            var combined = new byte[prefix.Length + bodyBytes.Length + suffix.Length];
            Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
            Buffer.BlockCopy(bodyBytes, 0, combined, prefix.Length, bodyBytes.Length);
            Buffer.BlockCopy(suffix, 0, combined, prefix.Length + bodyBytes.Length, suffix.Length);
            payloadHash = Convert.ToBase64String(alg == "sha1" ? SHA1.HashData(combined) : SHA256.HashData(combined));
        }

        var normalized = new StringBuilder();
        normalized.Append("hawk.1.header\n")
            .Append(ts).Append('\n')
            .Append(nonce).Append('\n')
            .Append(req.Method.Method.ToUpperInvariant()).Append('\n')
            .Append(uri.PathAndQuery).Append('\n')
            .Append(host).Append('\n')
            .Append(port).Append('\n')
            .Append(payloadHash).Append('\n')
            .Append(ext).Append('\n');
        if (app.Length > 0)
            normalized.Append(app).Append('\n').Append(dlg).Append('\n');

        var keyBytes = Encoding.UTF8.GetBytes(key);
        var dataBytes = Encoding.UTF8.GetBytes(normalized.ToString());
        var mac = Convert.ToBase64String(alg == "sha1"
            ? HMACSHA1.HashData(keyBytes, dataBytes)
            : HMACSHA256.HashData(keyBytes, dataBytes));

        var parts = new List<string>
        {
            $"id=\"{EscapeQuoted(id)}\"",
            $"ts=\"{ts}\"",
            $"nonce=\"{EscapeQuoted(nonce)}\"",
        };
        if (payloadHash.Length > 0) parts.Add($"hash=\"{payloadHash}\"");
        if (ext.Length > 0) parts.Add($"ext=\"{EscapeQuoted(ext)}\"");
        parts.Add($"mac=\"{mac}\"");
        if (app.Length > 0)
        {
            parts.Add($"app=\"{EscapeQuoted(app)}\"");
            if (dlg.Length > 0) parts.Add($"dlg=\"{EscapeQuoted(dlg)}\"");
        }

        req.Headers.Remove("Authorization");
        req.Headers.TryAddWithoutValidation("Authorization", "Hawk " + string.Join(", ", parts));
    }

    // ---- Shared Helpers ----

    static List<(string Key, string Value)> ParseQueryPairs(string query)
    {
        var list = new List<(string Key, string Value)>();
        var q = query.TrimStart('?');
        if (q.Length == 0) return list;
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq < 0)
                list.Add((Uri.UnescapeDataString(part.Replace('+', ' ')), ""));
            else
                list.Add((Uri.UnescapeDataString(part[..eq].Replace('+', ' ')), Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '))));
        }
        return list;
    }

    static byte[] ReadContentBytes(HttpContent? content)
    {
        if (content == null) return [];
        using var ms = new MemoryStream();
        content.CopyTo(ms, null, CancellationToken.None);
        return ms.ToArray();
    }

    static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    static string EscapeQuoted(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    static string CollapseSpaces(string s) => MultiSpaceRegex().Replace(s, " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
