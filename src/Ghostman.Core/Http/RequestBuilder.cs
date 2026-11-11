using System.Net.Http.Headers;
using System.Text;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>Turns a RequestDef into an HttpRequestMessage: variables, params, headers, auth, body.</summary>
public static class RequestBuilder
{
    public static HttpRequestMessage Build(RequestDef r, EnvironmentSet? env)
    {
        var auth = r.Auth;
        var query = r.Params.Where(p => p.Enabled && p.Key != "")
            .Select(p => (Resolve(p.Key, env), Resolve(p.Value, env))).ToList();
        if (auth.Type == AuthType.ApiKey && auth.InQuery)
            query.Add((Resolve(auth.KeyName, env), Resolve(auth.KeyValue, env)));

        var url = PathVariables.Apply(Resolve(r.Url, env), r.PathVariables, v => Resolve(v, env));
        // An empty string would leave RequestUri null, which callers (CodeGenerator) do not expect.
        if (string.IsNullOrWhiteSpace(url)) throw new FormatException("Enter a request URL.");
        url = url.Trim();
        // Like Postman, a URL without a protocol (localhost:3000/api) is sent over http.
        if (!System.Text.RegularExpressions.Regex.IsMatch(url, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) url = "http://" + url;
        else if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Only http:// and https:// URLs can be sent: {url}");
        if (query.Count > 0)
            url += (url.Contains('?') ? "&" : "?") + string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Item1)}={Uri.EscapeDataString(q.Item2)}"));

        var req = new HttpRequestMessage(new HttpMethod(r.Method), url);
        ApplyBody(req, r, env);   // first, so content headers (Content-Language, ...) have somewhere to go
        // Content-Type is applied by the body itself.
        foreach (var h in r.Headers.Where(h => h.Enabled && h.Key != "" && !h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            AddHeader(req, Resolve(h.Key, env), Resolve(h.Value, env));

        ApplyAuth(req, auth, env);
        return req;
    }

    /// <summary>
    /// Adds a header exactly as typed, or throws a FormatException naming it (the executor shows it as the
    /// error), so the request never silently differs from the Headers tab and a value cannot inject headers.
    /// </summary>
    static void AddHeader(HttpRequestMessage req, string name, string value)
    {
        Check(name, value);
        if (req.Headers.TryAddWithoutValidation(name, value) || req.Content?.Headers.TryAddWithoutValidation(name, value) == true) return;
        throw new FormatException(name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c))
            ? $"Header \"{name}\" can only be sent with a body."
            : $"\"{name}\" is not a valid header name. Remove spaces and characters like ( ) , / : ; = from it.");
    }

    static string Check(string name, string value)
    {
        if (value.Any(c => c is '\r' or '\n'))
            throw new FormatException($"Header \"{name}\" has a line break in its value. Remove it and send again.");
        // ponytail: ASCII only, as the default handler sends; UTF-8 would need a RequestHeaderEncodingSelector on the handler.
        if (value.Any(c => c > '\x7f'))
            throw new FormatException($"Header \"{name}\" has non-ASCII characters in its value. Percent-encode them (é is %C3%A9) and send again.");
        return value;
    }

    static void ApplyAuth(HttpRequestMessage req, AuthDef a, EnvironmentSet? env)
    {
        switch (a.Type)
        {
            case AuthType.Bearer:
                var token = Resolve(a.Token, env).Trim();
                if (token.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase) && (token.Length == 6 || char.IsWhiteSpace(token[6])))
                    token = token[6..].TrimStart();   // typed prefix is not doubled
                if (token == "") break;   // no token, no header (like Postman)
                req.Headers.Remove("Authorization");
                AddHeader(req, "Authorization", "Bearer " + token); break;
            case AuthType.Basic:
                req.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Resolve(a.User, env)}:{Resolve(a.Pass, env)}"))); break;
            case AuthType.ApiKey when !a.InQuery && a.KeyName != "":
                AddHeader(req, Resolve(a.KeyName, env), Resolve(a.KeyValue, env)); break;
        }
    }

    static void ApplyBody(HttpRequestMessage req, RequestDef r, EnvironmentSet? env)
    {
        if (r.Method is "GET" or "HEAD") return;
        req.Content = r.BodyType switch
        {
            BodyType.UrlEncoded => UrlEncoded(r, env),
            BodyType.FormData => FormData(r, env),
            _ => Raw(r, env),
        };
    }

    static HttpContent? Raw(RequestDef r, EnvironmentSet? env)
    {
        if (r.Body == "") return null;
        var explicitType = r.Headers.FirstOrDefault(h => h.Enabled && h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
        var content = new StringContent(Resolve(r.Body, env), Encoding.UTF8);
        // Sent exactly as typed, like Postman: an invalid media type must not stop the request.
        content.Headers.ContentType = null;
        content.Headers.TryAddWithoutValidation("Content-Type", explicitType is null ? r.RawLanguage.ContentType(r.Body) : Check("Content-Type", Resolve(explicitType, env)));
        return content;
    }

    static HttpContent? UrlEncoded(RequestDef r, EnvironmentSet? env)
    {
        var fields = r.UrlEncodedFields.Where(f => f.Enabled && f.Key != "")
            .Select(f => new KeyValuePair<string, string>(Resolve(f.Key, env), Resolve(f.Value, env))).ToList();
        return fields.Count == 0 ? null : new FormUrlEncodedContent(fields);
    }

    /// <summary>
    /// Multipart body. A file field streams from disk; the stream is owned by the returned content and
    /// released when the request message is disposed. A missing or unreadable file throws an IOException,
    /// which the executor reports as an error result.
    /// </summary>
    static HttpContent? FormData(RequestDef r, EnvironmentSet? env)
    {
        var fields = r.FormDataFields.Where(f => f.Enabled && f.Key != "").ToList();
        if (fields.Count == 0) return null;

        var form = new MultipartFormDataContent();
        try
        {
            foreach (var f in fields)
            {
                var name = Resolve(f.Key, env);
                var value = Resolve(f.Value, env);
                if (!f.IsFile) { form.Add(new StringContent(value, Encoding.UTF8), name); continue; }
                if (string.IsNullOrWhiteSpace(value)) throw new IOException($"Form-data field '{name}' is marked File but no file is chosen.");

                var file = new StreamContent(File.OpenRead(value));
                file.Headers.ContentType = MediaTypeHeaderValue.Parse(MimeTypes.For(Path.GetExtension(value)));
                form.Add(file, name, Path.GetFileName(value));
            }
        }
        catch
        {
            form.Dispose();   // releases the files already opened
            throw;
        }
        return form;
    }
}
