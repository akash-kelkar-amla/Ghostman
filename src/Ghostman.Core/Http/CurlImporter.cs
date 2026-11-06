using System.Net;
using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Reads a curl command (bash quoting, as browsers' "Copy as cURL (bash)" and API docs write it) into a request.
/// Options that do not change what is sent (--location, --compressed, -s, ...) are ignored.
/// </summary>
public static class CurlImporter
{
    // Options whose value is not part of the request; the value is skipped so it is not taken for the URL.
    static readonly HashSet<string> SkipWithValue =
    [
        "-o", "--output", "-m", "--max-time", "--connect-timeout", "-x", "--proxy", "--retry", "-w", "--write-out", "--cacert", "--cert",
        "--key", "--resolve", "--max-redirs", "--limit-rate", "-c", "--cookie-jar", "-K", "--config", "--proto", "-E", "-r", "--range",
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
        bool head = false, get = false;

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
                case "-I" or "--head": head = true; break;
                case "-G" or "--get": get = true; break;
                case "--url": url = Next(); break;
                case var s when SkipWithValue.Contains(s): Next(); break;
                case var s when s.StartsWith("--"): break;   // --location, --compressed, --insecure, ...
                case var s when s.Length > 1 && s[0] == '-':   // a cluster of flags such as -sSL or -sI
                    head |= s.Contains('I');
                    get |= s.Contains('G');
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
        r.Method = head ? "HEAD" : method ?? (data.Count > 0 || r.FormDataFields.Count > 0 ? "POST" : "GET");

        if (r.FormDataFields.Count > 0) r.BodyType = BodyType.FormData;
        else if (data.Count > 0) SetData(r, string.Join("&", data));
        return r;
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
