using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.Http;

public sealed record ResolvedHeader(string Name, string Value, bool IsContent);
public sealed record ResolvedFormField(string Name, string Value, bool IsFile);
public sealed record ResolvedRequest(
    string Method,
    string Url,
    IReadOnlyList<ResolvedHeader> Headers,
    string? Body,
    IReadOnlyList<ResolvedFormField>? Form,
    string? BinaryFile);

/// <summary>Turns a RequestDef into an HttpRequestMessage or an in-memory ResolvedRequest plan: variables, params, headers, auth, body.</summary>
public static partial class RequestBuilder
{
    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*://")]
    private static partial Regex SchemeRegex();

    /// <param name="step">How much of a persisted GraphQL query is sent (ADR 0094); other requests ignore it.</param>
    public static HttpRequestMessage Build(RequestDef r, EnvironmentSet? env, GraphQLPersistStep step = GraphQLPersistStep.HashAndQuery) =>
        BuildCore(r, env, step, openFiles: true, out _, out _, out _);

    /// <summary>Resolves URL, headers, auth, and body into an in-memory plan without opening files on disk.</summary>
    public static ResolvedRequest Resolve(RequestDef r, EnvironmentSet? env)
    {
        using var m = BuildCore(r, env, GraphQLPersistStep.HashAndQuery, openFiles: false, out var textBody, out var form, out var binaryFile);
        var headers = m.Headers.NonValidated.SelectMany(h => h.Value.Select(v => new ResolvedHeader(h.Key, v, false))).ToList();
        if (m.Content != null)
            headers.AddRange(m.Content.Headers.NonValidated.Where(h => h.Key != "Content-Length")
                .SelectMany(h => h.Value.Select(v => new ResolvedHeader(h.Key, v, true))));
        return new ResolvedRequest(m.Method.Method, m.RequestUri!.AbsoluteUri, headers, textBody, form, binaryFile);
    }

    static HttpRequestMessage BuildCore(
        RequestDef r,
        EnvironmentSet? env,
        GraphQLPersistStep step,
        bool openFiles,
        out string? textBody,
        out List<ResolvedFormField>? formFields,
        out string? binaryFile)
    {
        var auth = r.Auth;
        var rawUrl = r.Url;
        var (basePart, rawQuery, fragment) = QueryParams.SplitUrl(rawUrl);
        if (QueryParams.Mirrors(rawQuery, r.Params))
            rawUrl = basePart + fragment;
        var url = PathVariables.Apply(Var(rawUrl, env), r.PathVariables, v => Var(v, env));
        // An empty string would leave RequestUri null, which callers (CodeGenerator) do not expect.
        if (string.IsNullOrWhiteSpace(url)) throw new FormatException("Enter a request URL.");
        url = url.Trim();
        // A GraphQL endpoint is often given by its WebSocket URL; everything but the handshake goes over HTTP there.
        if (r.IsGraphQL && url.StartsWith("ws", StringComparison.OrdinalIgnoreCase) && SchemeRegex().Match(url).Value.ToLowerInvariant() is "ws://" or "wss://")
            url = "http" + url[2..];
        // Like Postman, a URL without a protocol (localhost:3000/api) is sent over http.
        if (!SchemeRegex().IsMatch(url)) url = "http://" + url;
        else if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Only http:// and https:// URLs can be sent: {url}");

        var query = new List<string>();
        foreach (var p in r.Params)
            if (p.Enabled && p.Key.Length > 0)
                query.Add(QueryPart(Var(p.Key, env)) + "=" + QueryPart(Var(p.Value, env)));
        if (auth.Type == AuthType.ApiKey && auth.InQuery)
            query.Add(QueryPart(Var(auth.KeyName, env)) + "=" + QueryPart(Var(auth.KeyValue, env)));
        var graphQL = r.IsGraphQL ? GraphQLPayload.Of(r, env, step) : null;
        if (graphQL != null && r.Method == "GET") query.Add(graphQL.ToQueryString());   // a GET has no body: the query goes in the URL
        url = AppendQuery(url, string.Join('&', query));

        var req = new HttpRequestMessage(new HttpMethod(r.Method), url);
        ApplyBody(req, r, env, graphQL, openFiles, out textBody, out formFields, out binaryFile);   // first, so content headers (Content-Language, ...) have somewhere to go
        // Content-Type is applied by the body itself.
        foreach (var h in r.Headers)
        {
            if (!h.Enabled || h.Key.Length == 0 || h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                continue;
            AddHeader(req, Var(h.Key, env), Var(h.Value, env));
        }

        ApplyAuth(req, r, auth, env);
        return req;
    }

    /// <summary>
    /// A param key or value as it goes into the query string (#121): encoded once, like Postman and like the URL box.
    /// A valid %XX escape is kept (an imported "name%20eq%20x" is not sent as %2520), and so is +; spaces, non-ASCII and
    /// the characters that would change the query's structure (&amp; = # %) or are not allowed in it are percent-encoded.
    /// </summary>
    public static string QueryPart(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '%' && i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
            {
                sb.Append(text, i, 3);   // already encoded: kept
                i += 3;
            }
            else if (char.IsAsciiLetterOrDigit(c) || "-._~!$'()*+,;:@/?".Contains(c))
            {
                sb.Append(c);            // allowed in a query as it is
                i++;
            }
            else
            {
                var length = char.IsHighSurrogate(c) && i + 1 < text.Length ? 2 : 1;   // an emoji is two chars, one character
                foreach (var b in System.Text.Encoding.UTF8.GetBytes(text.Substring(i, length))) sb.Append('%').Append(b.ToString("X2"));
                i += length;
            }
        }
        return sb.ToString();
    }

    /// <summary>Appends <paramref name="query"/> to the URL's query string, before any #fragment (#116).</summary>
    public static string AppendQuery(string url, string query)
    {
        if (query.Length == 0) return url;
        var hash = url.IndexOf('#');
        var (head, fragment) = hash < 0 ? (url, "") : (url[..hash], url[hash..]);
        return head + (head.Contains('?') ? "&" : "?") + query + fragment;
    }

    /// <summary>
    /// Adds a header exactly as typed, or throws a FormatException naming it (the executor shows it as the
    /// error), so the request never silently differs from the Headers tab and a value cannot inject headers.
    /// </summary>
    static void AddHeader(HttpRequestMessage req, string name, string value)
    {
        Check(name, value);
        if (req.Headers.TryAddWithoutValidation(name, value) || req.Content?.Headers.TryAddWithoutValidation(name, value) == true) return;
        throw new FormatException(IsValidHeaderName(name)
            ? $"Header \"{name}\" can only be sent with a body."
            : $"\"{name}\" is not a valid header name. Remove spaces and characters like ( ) , / : ; = from it.");
    }

    static bool IsValidHeaderName(string name)
    {
        for (int i = 0; i < name.Length; i++)
            if (!IsValidHeaderTokenChar(name[i])) return false;
        return true;
    }

    static bool IsValidHeaderTokenChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';

    static string Check(string name, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\r' or '\n')
                throw new FormatException($"Header \"{name}\" has a line break in its value. Remove it and send again.");
            if (c > '\x7f')
                throw new FormatException($"Header \"{name}\" has non-ASCII characters in its value. Percent-encode them (é is %C3%A9) and send again.");
        }
        return value;
    }

    static void ApplyAuth(HttpRequestMessage req, RequestDef r, AuthDef a, EnvironmentSet? env)
    {
        switch (a.Type)
        {
            case AuthType.Bearer:
                var token = Var(a.Token, env).Trim();
                if (token.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase) && (token.Length == 6 || char.IsWhiteSpace(token[6])))
                    token = token[6..].TrimStart();   // typed prefix is not doubled
                if (token == "") break;   // no token, no header (like Postman)
                req.Headers.Remove("Authorization");
                AddHeader(req, "Authorization", "Bearer " + token); break;
            case AuthType.Basic:
                req.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Var(a.User, env)}:{Var(a.Pass, env)}"))); break;
            case AuthType.ApiKey when !a.InQuery && a.KeyName != "":
                AddHeader(req, Var(a.KeyName, env), Var(a.KeyValue, env)); break;
            case AuthType.OAuth1:
                AuthSigner.ApplyOAuth1(req, r, a, env); break;
            case AuthType.OAuth2:
                AuthSigner.ApplyOAuth2(req, a, env); break;
            case AuthType.Digest:
                AuthSigner.TryApplyDigest(req, a, env); break;
            case AuthType.Aws:
                AuthSigner.ApplyAwsSigV4(req, a, env); break;
            case AuthType.Hawk:
                AuthSigner.ApplyHawk(req, a, env); break;
        }
    }

    static void ApplyBody(
        HttpRequestMessage req,
        RequestDef r,
        EnvironmentSet? env,
        GraphQLPayload? graphQL,
        bool openFiles,
        out string? textBody,
        out List<ResolvedFormField>? formFields,
        out string? binaryFile)
    {
        textBody = null;
        formFields = null;
        binaryFile = null;
        var content = r.BodyType switch
        {
            BodyType.UrlEncoded => UrlEncoded(r, env, out textBody),
            BodyType.FormData => FormData(r, env, openFiles, out formFields),
            BodyType.GraphQL => GraphQL(r, graphQL, openFiles, out textBody, out formFields),
            BodyType.Binary => Binary(r, env, openFiles, out binaryFile),
            _ => Raw(r, env, out textBody),
        };

        // A typed Content-Type wins over the automatic one for every body type, and is sent even with no body (#117).
        if (r.Headers.FirstOrDefault(h => h.Enabled && h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) is { } typed)
        {
            var value = Check("Content-Type", Var(typed.Value, env));
            content ??= new ByteArrayContent([]);
            // Multipart cannot be parsed without the boundary the body was written with.
            if (content is MultipartContent && !value.Contains("boundary=", StringComparison.OrdinalIgnoreCase))
                value += "; boundary=" + content.Headers.ContentType!.Parameters.First(p => p.Name == "boundary").Value;
            SetContentType(content, value);
        }
        req.Content = content;
    }

    // Sent exactly as given, like Postman: an invalid media type must not stop the request.
    static void SetContentType(HttpContent content, string value)
    {
        content.Headers.ContentType = null;
        content.Headers.TryAddWithoutValidation("Content-Type", value);
    }

    static string Var(string text, EnvironmentSet? env) => VariableResolver.Resolve(text, env);

    static HttpContent? Raw(RequestDef r, EnvironmentSet? env, out string? textBody)
    {
        if (r.Body == "") { textBody = null; return null; }
        textBody = Var(r.Body, env);
        var content = new StringContent(textBody, Encoding.UTF8);
        SetContentType(content, r.RawLanguage.ContentType(r.Body));
        return content;
    }

    static HttpContent? GraphQL(RequestDef r, GraphQLPayload? payload, bool openFiles, out string? textBody, out List<ResolvedFormField>? formFields)
    {
        textBody = null;
        formFields = null;
        if (payload == null) return null;
        if (payload.Files.Count > 0)
        {
            if (r.Method == "GET") throw new InvalidOperationException("Files cannot be uploaded with GET. Change the method to POST.");
            if (openFiles && payload.Files.FirstOrDefault(f => string.IsNullOrWhiteSpace(f.File)) is { Path: { } empty })
                throw new IOException($"No file is chosen for {empty}.");
            // GraphQL multipart request spec: the parts must come in this order.
            formFields = [new("operations", payload.Json, false), new("map", payload.FileMap, false), .. payload.Files.Select((f, i) => new ResolvedFormField(i.ToString(), f.File, true))];
            return openFiles ? Multipart(formFields) : null;
        }
        if (r.Method == "GET") return null;
        textBody = payload.Json;
        var content = new StringContent(textBody, Encoding.UTF8);
        SetContentType(content, "application/json");
        return content;
    }

    static HttpContent? UrlEncoded(RequestDef r, EnvironmentSet? env, out string? textBody)
    {
        var fields = r.UrlEncodedFields.Where(f => f.Enabled && f.Key != "")
            .Select(f => new KeyValuePair<string, string>(Var(f.Key, env), Var(f.Value, env))).ToList();
        if (fields.Count == 0) { textBody = null; return null; }
        var form = new FormUrlEncodedContent(fields);
        using var ms = new MemoryStream();
        form.CopyTo(ms, null, default);
        textBody = Encoding.UTF8.GetString(ms.ToArray());
        return form;
    }

    /// <summary>
    /// Multipart body. A file field streams from disk when <paramref name="openFiles"/> is true; the stream is owned
    /// by the returned content and released when the request message is disposed.
    /// </summary>
    static HttpContent? FormData(RequestDef r, EnvironmentSet? env, bool openFiles, out List<ResolvedFormField>? formFields)
    {
        var fields = r.FormDataFields.Where(f => f.Enabled && f.Key != "").ToList();
        if (fields.Count == 0) { formFields = null; return null; }

        formFields = fields.Select(f => new ResolvedFormField(Var(f.Key, env), Var(f.Value, env), f.IsFile)).ToList();
        return openFiles ? Multipart(formFields) : null;
    }

    static MultipartFormDataContent Multipart(List<ResolvedFormField> fields)
    {
        var boundary = "--------------------------" + Guid.NewGuid().ToString("N")[..24];
        var form = new MultipartFormDataContent(boundary);
        form.Headers.ContentType!.Parameters.First(p => p.Name == "boundary").Value = boundary;   // .NET quotes it; Postman does not (#53)
        try
        {
            foreach (var f in fields)
            {
                if (!f.IsFile) { form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(f.Value)), f.Name); continue; }   // no per-part Content-Type, like Postman (#53)
                if (string.IsNullOrWhiteSpace(f.Value)) throw new IOException($"Form-data field '{f.Name}' is marked File but no file is chosen.");

                var file = new StreamContent(File.OpenRead(f.Value));
                file.Headers.ContentType = MediaTypeHeaderValue.Parse(MimeTypes.For(Path.GetExtension(f.Value)));
                form.Add(file, f.Name, Path.GetFileName(f.Value));
            }
        }
        catch
        {
            form.Dispose();   // releases the files already opened
            throw;
        }
        return form;
    }

    /// <summary>
    /// Raw binary file body without multipart wrapping. Streams from disk when <paramref name="openFiles"/> is true;
    /// when false, carries only the resolved path and Content-Type header for code generation.
    /// </summary>
    static HttpContent? Binary(RequestDef r, EnvironmentSet? env, bool openFiles, out string? binaryFile)
    {
        var path = Var(r.BinaryFilePath ?? "", env);
        if (string.IsNullOrWhiteSpace(path)) { binaryFile = null; return null; }

        binaryFile = path;
        HttpContent content = openFiles ? new StreamContent(File.OpenRead(path)) : new ByteArrayContent([]);
        SetContentType(content, MimeTypes.For(Path.GetExtension(path)));
        return content;
    }
}
