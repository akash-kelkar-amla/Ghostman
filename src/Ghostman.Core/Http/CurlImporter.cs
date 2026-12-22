using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Reads a curl command (bash quoting, as browsers' "Copy as cURL (bash)" and API docs write it) into a request.
/// Options that do not change what is sent (--location, --compressed, -s, ...) are ignored.
/// </summary>
public static class CurlImporter
{
    // Options whose value is not part of the request; the value is skipped so it is not taken for the URL.
    // Any other option is read as a flag, so a value-taking option missing here would turn its value into the URL.
    static readonly HashSet<string> SkipWithValue =
    [
        "-o", "--output", "-m", "--max-time", "--connect-timeout", "-x", "--proxy", "--retry", "-w", "--write-out", "--cacert", "--cert",
        "--key", "--resolve", "--max-redirs", "--limit-rate", "-c", "--cookie-jar", "-K", "--config", "--proto", "-E", "-r", "--range",
        "-D", "--dump-header", "-U", "--proxy-user", "-Y", "--speed-limit", "-y", "--speed-time", "-z", "--time-cond", "-t", "--telnet-option",
        "-P", "--ftp-port", "-Q", "--quote", "--abstract-unix-socket", "--alt-svc", "--aws-sigv4", "--capath", "--cert-type", "--ciphers",
        "--connect-to", "--create-file-mode", "--crlfile", "--curves", "--delegation", "--dns-interface", "--dns-ipv4-addr", "--dns-ipv6-addr",
        "--dns-servers", "--doh-url", "--egd-file", "--engine", "--etag-compare", "--etag-save", "--expect100-timeout", "--ftp-account",
        "--ftp-alternative-to-user", "--ftp-method", "--ftp-ssl-ccc-mode", "--happy-eyeballs-timeout-ms", "--haproxy-clientip", "--hostpubmd5",
        "--hostpubsha256", "--hsts", "--interface", "--ip-tos", "--keepalive-time", "--key-type", "--krb", "--libcurl", "--local-port",
        "--login-options", "--mail-auth", "--mail-from", "--mail-rcpt", "--max-filesize", "--netrc-file", "--noproxy", "--output-dir",
        "--parallel-max", "--pass", "--pinnedpubkey", "--preproxy", "--proto-default", "--proto-redir", "--proxy-cacert", "--proxy-capath",
        "--proxy-cert", "--proxy-cert-type", "--proxy-ciphers", "--proxy-crlfile", "--proxy-header", "--proxy-key", "--proxy-key-type",
        "--proxy-pass", "--proxy-pinnedpubkey", "--proxy-service-name", "--proxy-tls13-ciphers", "--proxy-tlsauthtype", "--proxy-tlspassword",
        "--proxy-tlsuser", "--proxy1.0", "--pubkey", "--random-file", "--rate", "--request-target", "--retry-delay", "--retry-max-time",
        "--sasl-authzid", "--service-name", "--socks4", "--socks4a", "--socks5", "--socks5-gssapi-service", "--socks5-hostname", "--stderr",
        "--tls-max", "--tls13-ciphers", "--tlsauthtype", "--tlspassword", "--tlsuser", "--trace", "--trace-ascii", "--trace-config",
        "--unix-socket", "--url-query", "--variable", "--ech", "--vlan-priority",
    ];

    /// <summary>The request, or null when <paramref name="text"/> is not a curl command with a URL.</summary>
    public static RequestDef? Parse(string text)
    {
        var args = Tokenize(text);
        if (args.Count == 0 || !(args[0].Equals("curl", StringComparison.OrdinalIgnoreCase) || args[0].Equals("curl.exe", StringComparison.OrdinalIgnoreCase)))
            return null;

        var r = new RequestDef();
        string? method = null, url = null;
        var data = new List<string>();
        bool head = false, get = false, json = false, upload = false;

        for (var i = 1; i < args.Count; i++)
        {
            var a = args[i];
            string Next() => ++i < args.Count ? args[i] : "";
            // -XPOST, -H'Accept: x': a short option with its value attached
            if (a.Length > 2 && a[0] == '-' && a[1] != '-' && "XHdFuAeb".Contains(a[1])) { args.Insert(i + 1, a[2..]); a = a[..2]; }

            switch (a)
            {
                case "-X" or "--request": method = Next().ToUpperInvariant(); break;
                case "-H" or "--header": AddHeader(r, Next()); break;
                case "-d" or "--data" or "--data-raw" or "--data-binary" or "--data-ascii": data.Add(Next()); break;
                case "--data-urlencode": data.Add(UrlEncodeArg(Next())); break;
                case "-F" or "--form": AddForm(r, Next(), canBeFile: true); break;
                case "--form-string": AddForm(r, Next(), canBeFile: false); break;
                case "-u" or "--user":
                    var user = Next();
                    var colon = user.IndexOf(':');
                    r.Auth.Type = AuthType.Basic;
                    (r.Auth.User, r.Auth.Pass) = colon < 0 ? (user, "") : (user[..colon], user[(colon + 1)..]);
                    break;
                case "-A" or "--user-agent": r.Headers.Add(new() { Key = "User-Agent", Value = Next() }); break;
                case "-e" or "--referer": r.Headers.Add(new() { Key = "Referer", Value = Next() }); break;
                case "-b" or "--cookie":
                    var cookie = Next();
                    if (cookie.Contains('=')) r.Headers.Add(new() { Key = "Cookie", Value = cookie });   // otherwise a cookie file
                    break;
                case "--json": data.Add(Next()); json = true; break;
                case "--oauth2-bearer": r.Auth.Type = AuthType.Bearer; r.Auth.Token = Next(); break;
                case "-T" or "--upload-file": r.BodyType = BodyType.Binary; r.BinaryFilePath = Next(); upload = true; break;
                case "-I" or "--head": head = true; break;
                case "-G" or "--get": get = true; break;
                case "--url": url = Next(); break;
                case var s when SkipWithValue.Contains(s): Next(); break;
                case var s when s.StartsWith("--"): break;   // --location, --compressed, --insecure, ...
                case var s when s.Length > 1 && s[0] == '-':   // a cluster of flags such as -sSL or -sI
                    // As curl reads it: the first option that takes a value ends the cluster (-ofile, -sSo file).
                    for (var k = 1; k < s.Length; k++)
                    {
                        head |= s[k] == 'I';
                        get |= s[k] == 'G';
                        upload |= s[k] == 'T';
                        if (s[k] != 'T' && !SkipWithValue.Contains("-" + s[k])) continue;
                        if (k == s.Length - 1) Next();
                        break;
                    }
                    break;
                default: url ??= a; break;
            }
        }
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (get && data.Count > 0)
        {
            url += (url.Contains('?') ? "&" : "?") + string.Join("&", data);
            data.Clear();
        }
        r.Url = url;
        r.Method = head ? "HEAD" : method ?? (upload ? "PUT" : data.Count > 0 || r.FormDataFields.Count > 0 ? "POST" : "GET");

        // --json is -d plus these two headers unless the command sets its own (curl 7.82+).
        if (json)
        {
            r.RawLanguage = RawLanguage.Json;
            foreach (var (key, value) in new[] { ("Content-Type", "application/json"), ("Accept", "application/json") })
                if (!r.Headers.Any(h => h.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) r.Headers.Add(new() { Key = key, Value = value });
        }

        if (r.FormDataFields.Count > 0) r.BodyType = BodyType.FormData;
        else if (data.Count > 0) SetData(r, string.Join("&", data));
        if (r.BodyType == BodyType.Raw && r.Method == "POST") ReadGraphQL(r);
        return r;
    }

    // A JSON body with a GraphQL document as its "query" becomes a GraphQL request (ADR 0094), but only when nothing of the
    // body would be lost: a batch, another member or a "query" in some other language stays a raw body.
    static void ReadGraphQL(RequestDef r)
    {
        var type = r.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
        if (type == null || !type.Value.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(r.Body); }
        catch (JsonException) { return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("query", out var q) || q.ValueKind != JsonValueKind.String) return;
            var query = q.GetString()!;
            if (GraphQLDocuments.Parse(query) is not (_, null) || GraphQLDocuments.Operations(query).Count == 0) return;
            string? variables = null, operation = null;
            var persisted = false;
            foreach (var p in root.EnumerateObject())
                switch (p.Name, p.Value.ValueKind)
                {
                    case ("query", _) or (_, JsonValueKind.Null): break;
                    case ("variables", JsonValueKind.Object): variables = p.Value.GetRawText(); break;
                    case ("operationName", JsonValueKind.String): operation = p.Value.GetString(); break;
                    case ("extensions", JsonValueKind.Object) when p.Value.EnumerateObject().All(e => e.Name == "persistedQuery"):
                        persisted = p.Value.EnumerateObject().Any();
                        break;
                    default: return;
                }
            r.BodyType = BodyType.GraphQL;
            r.Body = "";
            r.GraphQLQuery = query;
            r.GraphQLVariables = variables is null or "{}" ? null : BodyBeautifier.Beautify(variables, RawLanguage.Json, 2).Text;
            r.GraphQLOperation = operation;
            r.GraphQLPersisted = persisted;
            if (type.Value.Equals("application/json", StringComparison.OrdinalIgnoreCase)) r.Headers.Remove(type);   // sent anyway
        }
    }

    // curl sends -d data as application/x-www-form-urlencoded unless a Content-Type header says otherwise.
    static void SetData(RequestDef r, string body)
    {
        if (r.Headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            r.Body = body;
            return;
        }
        var pairs = body.Split('&');
        if (pairs.All(p => p.IndexOf('=') > 0 && !p.Any(char.IsWhiteSpace)))
        {
            r.BodyType = BodyType.UrlEncoded;
            foreach (var p in pairs)
            {
                var eq = p.IndexOf('=');
                r.UrlEncodedFields.Add(new() { Key = WebUtility.UrlDecode(p[..eq]), Value = WebUtility.UrlDecode(p[(eq + 1)..]) });
            }
            return;
        }
        r.Body = body;
        r.Headers.Add(new() { Key = "Content-Type", Value = "application/x-www-form-urlencoded" });   // what curl would send
    }

    static void AddHeader(RequestDef r, string header)
    {
        var colon = header.IndexOf(':');
        if (colon > 0) r.Headers.Add(new() { Key = header[..colon].Trim(), Value = header[(colon + 1)..].Trim() });
        else if (header.EndsWith(';')) r.Headers.Add(new() { Key = header[..^1].Trim(), Value = "" });   // curl's "Name;" sends an empty header
    }

    static void AddForm(RequestDef r, string field, bool canBeFile)
    {
        var eq = field.IndexOf('=');
        if (eq <= 0) return;
        var (name, value) = (field[..eq], field[(eq + 1)..]);
        var isFile = canBeFile && value.StartsWith('@');
        if (isFile)
        {
            value = value[1..];
            var type = value.IndexOf(";type=", StringComparison.OrdinalIgnoreCase);
            if (type >= 0) value = value[..type];
            value = value.Trim('"');
        }
        r.FormDataFields.Add(new() { Key = name, Value = value, IsFile = isFile });
    }

    // --data-urlencode: "content", "=content" or "name=content"; only the content is encoded.
    static string UrlEncodeArg(string s)
    {
        var eq = s.IndexOf('=');
        return eq < 0 ? Uri.EscapeDataString(s) : (eq > 0 ? s[..(eq + 1)] : "") + Uri.EscapeDataString(s[(eq + 1)..]);
    }

    /// <summary>Splits a shell command line: '...' literal, "..." with \ escapes, $'...' with C escapes, \ outside quotes,
    /// and line continuations (\ for bash, ^ for cmd, ` for PowerShell).</summary>
    static List<string> Tokenize(string text)
    {
        foreach (var cont in new[] { "\\\r\n", "\\\n", "^\r\n", "^\n", "`\r\n", "`\n" }) text = text.Replace(cont, " ");
        var args = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                if (inToken) { args.Add(current.ToString()); current.Clear(); inToken = false; }
                continue;
            }
            inToken = true;
            if (c == '\'')
            {
                var end = text.IndexOf('\'', i + 1);
                if (end < 0) end = text.Length;
                current.Append(text, i + 1, end - i - 1);
                i = end;
            }
            else if (c == '$' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                for (i += 2; i < text.Length && text[i] != '\''; i++)
                {
                    if (text[i] != '\\' || i + 1 >= text.Length) { current.Append(text[i]); continue; }
                    var e = text[++i];
                    switch (e)
                    {
                        case 'n': current.Append('\n'); break;
                        case 'r': current.Append('\r'); break;
                        case 't': current.Append('\t'); break;
                        case 'x' when i + 2 < text.Length: current.Append((char)Convert.ToInt32(text.Substring(i + 1, 2), 16)); i += 2; break;
                        case 'u' when i + 4 < text.Length: current.Append((char)Convert.ToInt32(text.Substring(i + 1, 4), 16)); i += 4; break;
                        default: current.Append(e); break;   // \\ \' \"
                    }
                }
            }
            else if (c == '"')
            {
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\' or '$' or '`') i++;
                    current.Append(text[i]);
                }
            }
            else if (c == '\\' && i + 1 < text.Length) current.Append(text[++i]);
            else current.Append(c);
        }
        if (inToken) args.Add(current.ToString());
        return args;
    }
}
