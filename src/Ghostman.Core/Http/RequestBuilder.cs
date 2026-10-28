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

        var url = Resolve(r.Url, env);
        if (query.Count > 0)
            url += (url.Contains('?') ? "&" : "?") + string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Item1)}={Uri.EscapeDataString(q.Item2)}"));

        var req = new HttpRequestMessage(new HttpMethod(r.Method), url);
        foreach (var h in r.Headers.Where(h => h.Enabled && h.Key != ""))
            req.Headers.TryAddWithoutValidation(Resolve(h.Key, env), Resolve(h.Value, env));

        ApplyAuth(req, auth, env);
        ApplyBody(req, r, env);
        return req;
    }

    static void ApplyAuth(HttpRequestMessage req, AuthDef a, EnvironmentSet? env)
    {
        switch (a.Type)
        {
            case AuthType.Bearer:
                req.Headers.Authorization = new("Bearer", Resolve(a.Token, env)); break;
            case AuthType.Basic:
                req.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Resolve(a.User, env)}:{Resolve(a.Pass, env)}"))); break;
            case AuthType.ApiKey when !a.InQuery:
                req.Headers.TryAddWithoutValidation(Resolve(a.KeyName, env), Resolve(a.KeyValue, env)); break;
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
        content.Headers.TryAddWithoutValidation("Content-Type", explicitType is null ? r.RawLanguage.ContentType(r.Body) : Resolve(explicitType, env));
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
