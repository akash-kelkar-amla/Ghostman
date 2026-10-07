using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ghostman;

public record Response(int Status, string Reason, long Ms, long Size, string Headers, string Body, string? Error);

public static class Sender
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    // Unknown vars are left as-is so the mistake is visible in the URL.
    public static string Resolve(string s, Env? env) =>
        env == null ? s : Regex.Replace(s, @"\{\{\s*([^}\s]+)\s*\}\}", m =>
            env.Vars.FirstOrDefault(v => v.Enabled && v.Key == m.Groups[1].Value)?.Value ?? m.Value);

    public static HttpRequestMessage Build(RequestDef r, Env? env)
    {
        var url = Resolve(r.Url, env);
        var query = r.Params.Where(p => p.Enabled && p.Key != "").Select(p => (Resolve(p.Key, env), Resolve(p.Value, env))).ToList();
        var a = r.Auth;
        if (a.Type == "ApiKey" && a.InQuery) query.Add((Resolve(a.KeyName, env), Resolve(a.KeyValue, env)));
        if (query.Count > 0)
            url += (url.Contains('?') ? "&" : "?") + string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Item1)}={Uri.EscapeDataString(q.Item2)}"));

        var req = new HttpRequestMessage(new HttpMethod(r.Method), url);
        foreach (var h in r.Headers.Where(h => h.Enabled && h.Key != ""))
            req.Headers.TryAddWithoutValidation(Resolve(h.Key, env), Resolve(h.Value, env));

        switch (a.Type)
        {
            case "Bearer": req.Headers.Authorization = new("Bearer", Resolve(a.Token, env)); break;
            case "Basic": req.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Resolve(a.User, env)}:{Resolve(a.Pass, env)}"))); break;
            case "ApiKey" when !a.InQuery: req.Headers.TryAddWithoutValidation(Resolve(a.KeyName, env), Resolve(a.KeyValue, env)); break;
        }

        if (r.Body != "" && r.Method is not ("GET" or "HEAD"))
        {
            var ct = r.Headers.FirstOrDefault(h => h.Enabled && h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
            req.Content = new StringContent(Resolve(r.Body, env), Encoding.UTF8, "text/plain");
            req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(ct ?? (r.Body.TrimStart().StartsWith('{') || r.Body.TrimStart().StartsWith('[') ? "application/json" : "text/plain"));
        }
        return req;
    }

    public static async Task<Response> SendAsync(RequestDef r, Env? env)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var res = await Http.SendAsync(Build(r, env));
            var bytes = await res.Content.ReadAsByteArrayAsync();
            var hdrs = string.Join("\n", res.Headers.Concat(res.Content.Headers).Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
            return new((int)res.StatusCode, res.ReasonPhrase ?? "", sw.ElapsedMilliseconds, bytes.Length, hdrs, Pretty(Encoding.UTF8.GetString(bytes)), null);
        }
        catch (Exception e) { return new(0, "", sw.ElapsedMilliseconds, 0, "", "", e.InnerException?.Message ?? e.Message); }
    }

    static string Pretty(string s)
    {
        try { return JsonSerializer.Serialize(JsonDocument.Parse(s).RootElement, new JsonSerializerOptions { WriteIndented = true }); }
        catch { return s; }
    }

    static void Check(bool ok) { if (!ok) throw new Exception("selftest failed"); }

    public static void SelfTest()
    {
        var env = new Env { Vars = { new() { Key = "base", Value = "http://x.test" } } };
        var r = new RequestDef { Url = "{{base}}/a?z=1", Params = { new() { Key = "q", Value = "a b" } }, Auth = new() { Type = "Basic", User = "u", Pass = "p" } };
        var m = Build(r, env);
        Check(m.RequestUri!.AbsoluteUri == "http://x.test/a?z=1&q=a%20b");
        Check(m.Headers.Authorization!.Parameter == "dTpw");
        Check(Resolve("{{nope}}", env) == "{{nope}}");
        r.Auth = new() { Type = "ApiKey", InQuery = true, KeyName = "k", KeyValue = "v" };
        Check(Build(r, env).RequestUri!.Query.EndsWith("&k=v"));
    }
}
