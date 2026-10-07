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
        if (r.Body == "" || r.Method is "GET" or "HEAD") return;
        var explicitType = r.Headers.FirstOrDefault(h => h.Enabled && h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
        var trimmed = r.Body.TrimStart();
        var looksJson = trimmed.StartsWith('{') || trimmed.StartsWith('[');
        req.Content = new StringContent(Resolve(r.Body, env), Encoding.UTF8);
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(explicitType ?? (looksJson ? "application/json" : "text/plain"));
    }
}
