using System.Text.RegularExpressions;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Security;

/// <summary>
/// A detected literal credential or token found during pre-upload scanning (ADR 0057, Step 4.7).
/// </summary>
public record TokenScanMatch(
    string ItemName,
    string Location,
    string MaskedValue,
    string Description
);

/// <summary>
/// Pre-upload scanner that inspects requests, collections, and changes for literal tokens and credentials (ADR 0057).
/// Prevents accidental cloud sync leaks of live API keys, tokens, and private keys.
/// </summary>
public static class TokenScanner
{
    static readonly (Regex Pattern, string Description)[] PrefixPatterns =
    {
        (new Regex(@"\b(sk_live_[0-9a-zA-Z_]{8,})\b", RegexOptions.Compiled), "Stripe live secret key"),
        (new Regex(@"\b(rk_live_[0-9a-zA-Z_]{8,})\b", RegexOptions.Compiled), "Stripe live restricted key"),
        (new Regex(@"\b(ghp_[0-9a-zA-Z]{10,})\b", RegexOptions.Compiled), "GitHub personal access token"),
        (new Regex(@"\b(github_pat_[0-9a-zA-Z_]{10,})\b", RegexOptions.Compiled), "GitHub fine-grained access token"),
        (new Regex(@"\b(gho_[0-9a-zA-Z]{10,})\b", RegexOptions.Compiled), "GitHub OAuth access token"),
        (new Regex(@"\b(glpat-[0-9a-zA-Z_-]{10,})\b", RegexOptions.Compiled), "GitLab personal access token"),
        (new Regex(@"\b(xoxb-[0-9a-zA-Z-]{10,})\b", RegexOptions.Compiled), "Slack bot token"),
        (new Regex(@"\b(xoxp-[0-9a-zA-Z-]{10,})\b", RegexOptions.Compiled), "Slack user token"),
        (new Regex(@"\b(xapp-[0-9a-zA-Z-]{10,})\b", RegexOptions.Compiled), "Slack app token"),
        (new Regex(@"\b(AKIA[0-9A-Z]{12,})\b", RegexOptions.Compiled), "AWS access key ID"),
    };

    static readonly Regex JwtRegex = new(@"\b(eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]+)\b", RegexOptions.Compiled);
    static readonly Regex PemRegex = new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled);
    static readonly Regex UrlQueryCredentialRegex = new(@"(?i)[?&](api_key|apikey|access_token|token|secret|client_secret|auth_token|key)=([^&#\s]+)", RegexOptions.Compiled);

    static readonly HashSet<string> SensitiveParamNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "api_key", "apikey", "access_token", "token", "secret", "client_secret", "key", "auth_token", "private_key"
    };

    static readonly HashSet<string> SensitiveHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "x-api-key", "api-key", "apikey", "x-auth-token"
    };

    /// <summary>
    /// Masks a detected token string so the actual secret is not fully revealed in UI dialogs.
    /// </summary>
    public static string Mask(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith("-----BEGIN", StringComparison.OrdinalIgnoreCase))
        {
            var endHeader = value.IndexOf("-----", 5, StringComparison.Ordinal);
            var header = endHeader > 0 ? value[..(endHeader + 5)] : "-----BEGIN PRIVATE KEY-----";
            return $"{header}...";
        }
        if (value.Length <= 8) return "***";
        return $"{value[..4]}...{value[^4..]}";
    }

    /// <summary>
    /// Returns true when a value is a variable reference (e.g. {{my_token}} or Bearer {{my_token}}), which is safe from leak detection.
    /// </summary>
    public static bool IsVariableReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var trimmed = value.Trim();
        if (trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["Bearer ".Length..].Trim();
        }
        return trimmed.StartsWith("{{") && trimmed.EndsWith("}}");
    }

    /// <summary>
    /// Returns true if a match in text is enclosed within a {{ ... }} variable reference.
    /// </summary>
    public static bool IsInsideVariable(string text, int index, int length)
    {
        var openBrace = text.LastIndexOf("{{", index, StringComparison.Ordinal);
        if (openBrace >= 0)
        {
            var closeBrace = text.IndexOf("}}", openBrace + 2, StringComparison.Ordinal);
            if (closeBrace >= index + length) return true;
        }
        return false;
    }

    /// <summary>
    /// Scans an AuthDef for literal credentials.
    /// </summary>
    public static void ScanAuth(string itemName, string locationPrefix, AuthDef? auth, List<TokenScanMatch> matches)
    {
        if (auth == null) return;

        if (auth.Type == AuthType.Bearer && !string.IsNullOrWhiteSpace(auth.Token) && !IsVariableReference(auth.Token))
        {
            var desc = "Hardcoded Bearer authentication token";
            foreach (var (pat, d) in PrefixPatterns) if (pat.IsMatch(auth.Token)) { desc = d; break; }
            if (JwtRegex.IsMatch(auth.Token)) desc = "JSON Web Token (JWT)";
            matches.Add(new TokenScanMatch(itemName, $"{locationPrefix} (Bearer token)", Mask(auth.Token), desc));
        }
        else if (auth.Type == AuthType.ApiKey && !string.IsNullOrWhiteSpace(auth.KeyValue) && !IsVariableReference(auth.KeyValue))
        {
            var desc = "Hardcoded API key";
            foreach (var (pat, d) in PrefixPatterns) if (pat.IsMatch(auth.KeyValue)) { desc = d; break; }
            if (JwtRegex.IsMatch(auth.KeyValue)) desc = "JSON Web Token (JWT)";
            matches.Add(new TokenScanMatch(itemName, $"{locationPrefix} (API key '{auth.KeyName}')", Mask(auth.KeyValue), desc));
        }
        else if (auth.Type is AuthType.Basic or AuthType.Digest or AuthType.Ntlm && !string.IsNullOrWhiteSpace(auth.Pass) && !IsVariableReference(auth.Pass))
        {
            matches.Add(new TokenScanMatch(itemName, $"{locationPrefix} ({auth.Type} password)", Mask(auth.Pass), $"Hardcoded {auth.Type} authentication password"));
        }
        else if (auth.Type == AuthType.OAuth1)
        {
            CheckLiteral(auth.OAuth1ConsumerSecret, "OAuth 1.0 consumer secret", "Hardcoded OAuth 1.0 consumer secret");
            CheckLiteral(auth.OAuth1TokenSecret, "OAuth 1.0 token secret", "Hardcoded OAuth 1.0 token secret");
        }
        else if (auth.Type == AuthType.OAuth2)
        {
            CheckLiteral(auth.OAuth2AccessToken, "OAuth 2.0 access token", "Hardcoded OAuth 2.0 access token");
            CheckLiteral(auth.OAuth2ClientSecret, "OAuth 2.0 client secret", "Hardcoded OAuth 2.0 client secret");
            CheckLiteral(auth.OAuth2Password, "OAuth 2.0 password", "Hardcoded OAuth 2.0 password");
            CheckLiteral(auth.OAuth2RefreshToken, "OAuth 2.0 refresh token", "Hardcoded OAuth 2.0 refresh token");
        }
        else if (auth.Type == AuthType.Aws)
        {
            CheckLiteral(auth.AwsAccessKey, "AWS access key", "Hardcoded AWS access key");
            CheckLiteral(auth.AwsSecretKey, "AWS secret key", "Hardcoded AWS secret key");
            CheckLiteral(auth.AwsSessionToken, "AWS session token", "Hardcoded AWS session token");
        }
        else if (auth.Type == AuthType.Hawk)
        {
            CheckLiteral(auth.HawkKey, "Hawk auth key", "Hardcoded Hawk auth key");
        }

        void CheckLiteral(string value, string loc, string defaultDesc)
        {
            if (string.IsNullOrWhiteSpace(value) || IsVariableReference(value)) return;
            var desc = defaultDesc;
            foreach (var (pat, d) in PrefixPatterns) if (pat.IsMatch(value)) { desc = d; break; }
            if (JwtRegex.IsMatch(value)) desc = "JSON Web Token (JWT)";
            matches.Add(new TokenScanMatch(itemName, $"{locationPrefix} ({loc})", Mask(value), desc));
        }
    }

    /// <summary>
    /// Scans a single request for literal credentials and returns all matches.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(RequestDef request, string? parentName = null)
    {
        var matches = new List<TokenScanMatch>();
        var itemName = string.IsNullOrEmpty(parentName) ? request.Name : $"{parentName} / {request.Name}";
        if (string.IsNullOrEmpty(itemName)) itemName = "Untitled Request";

        // URL query scan
        if (!string.IsNullOrWhiteSpace(request.Url))
        {
            ScanText(itemName, "URL", request.Url, matches);

            var queryMatches = UrlQueryCredentialRegex.Matches(request.Url);
            foreach (Match qm in queryMatches)
            {
                var val = qm.Groups[2].Value;
                if (!IsVariableReference(val) && val.Length >= 8)
                {
                    matches.Add(new TokenScanMatch(itemName, $"URL query parameter '{qm.Groups[1].Value}'", Mask(val), "Query parameter credential"));
                }
            }
        }

        // Params scan
        foreach (var p in request.Params)
        {
            if (string.IsNullOrWhiteSpace(p.Value) || IsVariableReference(p.Value)) continue;

            var paramMatches = new List<TokenScanMatch>();
            ScanText(itemName, $"Param '{p.Key}'", p.Value, paramMatches);
            if (paramMatches.Count > 0)
            {
                matches.AddRange(paramMatches);
            }
            else if (SensitiveParamNames.Contains(p.Key) && p.Value.Length >= 8)
            {
                matches.Add(new TokenScanMatch(itemName, $"Param '{p.Key}'", Mask(p.Value), "Query parameter credential"));
            }
        }

        // Headers scan
        foreach (var h in request.Headers)
        {
            if (string.IsNullOrWhiteSpace(h.Value)) continue;

            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase))
            {
                var val = h.Value.Trim();
                if (val.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = val["Bearer ".Length..].Trim();
                    if (!string.IsNullOrEmpty(token) && !IsVariableReference(token))
                    {
                        var desc = "Hardcoded Bearer authentication token";
                        foreach (var (pat, d) in PrefixPatterns) if (pat.IsMatch(token)) { desc = d; break; }
                        if (JwtRegex.IsMatch(token)) desc = "JSON Web Token (JWT)";
                        matches.Add(new TokenScanMatch(itemName, $"Header '{h.Key}'", Mask(token), desc));
                        continue;
                    }
                }
            }

            var headerMatches = new List<TokenScanMatch>();
            ScanText(itemName, $"Header '{h.Key}'", h.Value, headerMatches);
            if (headerMatches.Count > 0)
            {
                matches.AddRange(headerMatches);
            }
            else if (SensitiveHeaderNames.Contains(h.Key) && !IsVariableReference(h.Value) && h.Value.Length >= 8)
            {
                matches.Add(new TokenScanMatch(itemName, $"Header '{h.Key}'", Mask(h.Value), "API key header credential"));
            }
        }

        // Body scan
        if (!string.IsNullOrWhiteSpace(request.Body))
        {
            ScanText(itemName, "Request body", request.Body, matches);
        }

        // UrlEncoded and FormData fields
        foreach (var f in request.UrlEncodedFields)
        {
            ScanText(itemName, $"UrlEncoded field '{f.Key}'", f.Value, matches);
        }
        foreach (var f in request.FormDataFields)
        {
            if (!f.IsFile) ScanText(itemName, $"FormData field '{f.Key}'", f.Value, matches);
        }

        // AuthDef scan
        ScanAuth(itemName, "Auth", request.Auth, matches);

        return matches;
    }

    /// <summary>
    /// Scans a collection (and its requests and non-secret variables) for literal credentials.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(Collection collection)
    {
        var matches = new List<TokenScanMatch>();
        var colName = string.IsNullOrEmpty(collection.Name) ? "Untitled Collection" : collection.Name;

        // Scan non-secret variables
        foreach (var v in collection.Variables.Where(v => !v.Secret))
        {
            ScanText(colName, $"Collection variable '{v.Key}'", v.Initial, matches);
        }

        // Scan folders
        foreach (var f in collection.Folders)
        {
            ScanAuth(colName, $"Folder '{f.Name}' Auth", f.Auth, matches);
        }

        // Scan requests
        foreach (var r in collection.Requests)
        {
            matches.AddRange(Scan(r, colName));
        }

        return matches;
    }

    /// <summary>
    /// Scans all dirty items in an AppData store about to be synchronized to personal cloud workspace.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> ScanDirty(AppData data)
    {
        var matches = new List<TokenScanMatch>();
        foreach (var c in data.Collections.Where(c => !c.IsShared))
        {
            if (WorkspaceSync.IsDirty(c))
            {
                foreach (var v in c.Variables.Where(v => !v.Secret))
                {
                    ScanText(c.Name, $"Collection variable '{v.Key}'", v.Initial, matches);
                }
            }
            // What sync sends (ADR 0082): a folder's auth goes up without its secrets, so only requests are scanned, in their upload form.
            foreach (var r in c.Requests.Where(WorkspaceSync.IsDirty))
            {
                matches.AddRange(Scan(SyncSecrets.ForUpload(r), c.Name));
            }
        }
        foreach (var env in data.Envs.Where(WorkspaceSync.IsDirty))
        {
            foreach (var v in env.Vars.Where(v => !v.Secret))
            {
                ScanText(env.Name, $"Environment variable '{v.Key}'", v.Initial, matches);
            }
        }
        if (data.Globals.Count > 0 && (data.GlobalsRevision == 0 || data.GlobalsContentHash() != data.GlobalsSyncedHash))
        {
            foreach (var v in data.Globals.Where(v => !v.Secret))
            {
                ScanText("Globals", $"Global variable '{v.Key}'", v.Initial, matches);
            }
        }
        return matches;
    }

    /// <summary>
    /// Scans an entire AppData store for literal credentials.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(AppData data)
    {
        var matches = new List<TokenScanMatch>();
        foreach (var c in data.Collections)
        {
            matches.AddRange(Scan(c));
        }
        foreach (var env in data.Envs)
        {
            foreach (var v in env.Vars.Where(v => !v.Secret))
            {
                ScanText(env.Name, $"Environment variable '{v.Key}'", v.Initial, matches);
            }
        }
        foreach (var v in data.Globals.Where(v => !v.Secret))
        {
            ScanText("Globals", $"Global variable '{v.Key}'", v.Initial, matches);
        }
        return matches;
    }

    /// <summary>
    /// Scans an individual ItemChange payload before wire transmission.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(ItemChange change)
    {
        var matches = new List<TokenScanMatch>();
        if (change.Request is { } r)
        {
            matches.AddRange(Scan(r));
        }
        if (change.Folder is { } f)
        {
            ScanAuth(f.Name, "Folder Auth", f.Auth, matches);
        }
        if (change.Collection is { } cDef && cDef.Variables != null)
        {
            foreach (var v in cDef.Variables.Where(v => !v.Secret))
            {
                ScanText(cDef.Name, $"Collection variable '{v.Key}'", v.Value, matches);
            }
        }
        if (change.Environment is { } eDef && eDef.Variables != null)
        {
            foreach (var v in eDef.Variables.Where(v => !v.Secret))
            {
                ScanText(eDef.Name, $"Environment variable '{v.Key}'", v.Value, matches);
            }
        }
        if (change.Globals is { } gDef && gDef.Variables != null)
        {
            foreach (var v in gDef.Variables.Where(v => !v.Secret))
            {
                ScanText("Globals", $"Global variable '{v.Key}'", v.Value, matches);
            }
        }
        return matches;
    }

    /// <summary>
    /// Scans a batch of ItemChange payloads before wire transmission.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(IEnumerable<ItemChange> changes)
    {
        var matches = new List<TokenScanMatch>();
        foreach (var ch in changes) matches.AddRange(Scan(ch));
        return matches;
    }

    /// <summary>
    /// Scans a batch of RequestDef items.
    /// </summary>
    public static IReadOnlyList<TokenScanMatch> Scan(IEnumerable<RequestDef> requests)
    {
        var matches = new List<TokenScanMatch>();
        foreach (var r in requests) matches.AddRange(Scan(r));
        return matches;
    }

    const string Redacted = "[redacted]";
    static readonly Regex PemBlockRegex = new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)", RegexOptions.Compiled);
    static readonly Regex SchemeCredentialRegex = new(@"(?i)\b(Bearer|Basic|Digest|Token)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled);
    const string SecretNames = "api[_-]?key|access[_-]?token|refresh[_-]?token|id[_-]?token|auth[_-]?token|token|secret|client[_-]?secret|private[_-]?key|password|passwd|key|session[_-]?id|sessionid|sid";
    static readonly Regex JsonCredentialRegex = new($@"(?i)(""(?:{SecretNames})""\s*:\s*"")(?:[^""\\]|\\.)*("")", RegexOptions.Compiled);
    static readonly Regex PairCredentialRegex = new($@"(?i)(?<![A-Za-z0-9_-])((?:{SecretNames})=)[^&#\s;""']+", RegexOptions.Compiled);

    /// <summary>
    /// <paramref name="text"/> with every literal credential this scanner recognises replaced by "[redacted]": known token
    /// prefixes, JWTs, PEM private keys, "Bearer"/"Basic" credentials, and the value of a token, key, secret or password
    /// field in JSON, a query string, a form body or a cookie. Used before text leaves the machine for an AI service (ADR 0083).
    /// </summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = PemBlockRegex.Replace(text, Redacted);
        text = JwtRegex.Replace(text, Redacted);
        foreach (var (pattern, _) in PrefixPatterns) text = pattern.Replace(text, Redacted);
        text = SchemeCredentialRegex.Replace(text, m => $"{m.Groups[1].Value} {Redacted}");
        text = JsonCredentialRegex.Replace(text, m => m.Groups[1].Value + Redacted + m.Groups[2].Value);
        return PairCredentialRegex.Replace(text, m => m.Groups[1].Value + Redacted);
    }

    static void ScanText(string itemName, string location, string? text, List<TokenScanMatch> matches)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (IsVariableReference(text)) return;

        // 1. Well-known prefixes
        foreach (var (pattern, desc) in PrefixPatterns)
        {
            foreach (Match m in pattern.Matches(text))
            {
                if (!IsInsideVariable(text, m.Index, m.Length))
                {
                    matches.Add(new TokenScanMatch(itemName, location, Mask(m.Value), desc));
                }
            }
        }

        // 2. JWT
        foreach (Match jwtMatch in JwtRegex.Matches(text))
        {
            if (!IsInsideVariable(text, jwtMatch.Index, jwtMatch.Length))
            {
                matches.Add(new TokenScanMatch(itemName, location, Mask(jwtMatch.Value), "JSON Web Token (JWT)"));
            }
        }

        // 3. PEM private key
        foreach (Match pemMatch in PemRegex.Matches(text))
        {
            if (!IsInsideVariable(text, pemMatch.Index, pemMatch.Length))
            {
                matches.Add(new TokenScanMatch(itemName, location, Mask(pemMatch.Value), "PEM private key block"));
            }
        }
    }
}
