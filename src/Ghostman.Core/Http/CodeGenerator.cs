using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Writes a request as code in another tool or language. URL, headers, auth and body come from <see cref="RequestBuilder.Resolve"/>,
/// so the code sends what Send sends (variables filled in). Form-data and binary files are named, not read: the code reads them.
/// </summary>
public static class CodeGenerator
{
    public static readonly string[] Languages = ["cURL", "PowerShell", "C# HttpClient", "JavaScript fetch"];

    /// <summary>Throws what <see cref="RequestBuilder.Build"/> throws for a request that cannot be sent (bad URL, header).</summary>
    /// <param name="settings">Proxy, client certificate and CA settings (ADR 0076): cURL gets the matching options,
    /// the other languages a comment that they are not applied.</param>
    public static string Generate(string language, RequestDef r, EnvironmentSet? env, RequestSettings? settings = null)
    {
        var events = GraphQLPayload.IsSubscription(r, env);
        if (events)
        {
            var comment = language is "cURL" or "PowerShell" ? "#" : "//";
            if (r.GraphQLTransport != GraphQLTransport.ServerSentEvents)
                return $"{comment} A GraphQL subscription over a WebSocket has no HTTP request to write as code.\n"
                     + $"{comment} If the server supports server-sent events, choose that transport in the Settings tab.";
            r = GraphQLSubscription.ToSend(r);
            r.GraphQLPersisted = false;   // as sent: a subscription goes with its whole query
        }
        var p = RequestBuilder.Resolve(r, env);
        if (events && !p.Headers.Any(h => h.Name.Equals("Accept", StringComparison.OrdinalIgnoreCase)))
            p = p with { Headers = [new("Accept", "text/event-stream", false), .. p.Headers] };
        var network = settings == null ? [] : CurlNetworkOptions(settings, p.Url);
        return language switch
        {
            "cURL" => Curl(p, events ? ["--no-buffer", .. network] : network),
            "PowerShell" => Note("#", network) + (events ? "# Invoke-RestMethod shows the events once the stream ends.\n" : "") + PowerShell(p, r.IsGraphQL),
            "C# HttpClient" => Note("//", network) + CSharp(p, events),
            "JavaScript fetch" => Note("//", network) + Fetch(p, events),
            _ => throw new ArgumentOutOfRangeException(nameof(language), language, null),
        };
    }

    static string Note(string comment, List<string> network) =>
        network.Count == 0 ? "" : $"{comment} Ghostman's proxy / certificate settings apply to this request but are not written here.\n";

    // Secrets (proxy password, passphrases) are left out: curl asks for them.
    static List<string> CurlNetworkOptions(RequestSettings s, string url)
    {
        var options = new List<string>();
        var proxy = s.Proxy;
        if (proxy.Mode == ProxyMode.None) options.Add("--noproxy " + Sh("*"));
        if (proxy.Mode == ProxyMode.Manual && proxy.Url.Trim() != "")
        {
            options.Add("--proxy " + Sh(proxy.Url.Trim()));
            if (proxy.User.Trim() != "") options.Add("--proxy-user " + Sh(proxy.User));
            var bypass = proxy.Bypass.Where(b => b.Trim() != "").Select(b => b.Trim().TrimStart('*')).ToList();
            if (bypass.Count > 0) options.Add("--noproxy " + Sh(string.Join(",", bypass)));
        }
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "";
        if (uri?.Scheme == Uri.UriSchemeHttps && s.CertificateFor(host) is { } cert)
        {
            if (cert.PfxPath.Trim() != "") options.Add("--cert-type P12 --cert " + Sh(cert.PfxPath.Trim()));
            else if (cert.CrtPath.Trim() != "")
            {
                options.Add("--cert " + Sh(cert.CrtPath.Trim()));
                if (cert.KeyPath.Trim() != "") options.Add("--key " + Sh(cert.KeyPath.Trim()));
            }
        }
        // ponytail: curl takes one --cacert, so only the first CA file; a bundle file holds several CAs.
        if (uri?.Scheme == Uri.UriSchemeHttps && s.VerifyTls && s.CaCertificatePaths.FirstOrDefault(c => c.Trim() != "") is { } ca)
            options.Add("--cacert " + Sh(ca.Trim()));
        return options;
    }

    static string Lines(IEnumerable<string> lines) => string.Join("\n", lines);

    // ---- cURL (bash) ----

    static string Sh(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static string Curl(ResolvedRequest p, List<string> network)
    {
        var parts = new List<string> { "curl --location" + p.Method switch
        {
            "HEAD" => " --head",
            "GET" when p.Body == null && p.Form is not { Count: > 0 } && p.BinaryFile == null => "",
            "POST" when p.Body != null || p.Form is { Count: > 0 } || p.BinaryFile != null => "",   // implied by the data
            var m => " --request " + m,
        } + " " + Sh(p.Url) };
        parts.AddRange(p.Headers.Select(h => "--header " + Sh($"{h.Name}: {h.Value}")));
        if (p.Body != null) parts.Add("--data-raw " + Sh(p.Body));
        if (p.BinaryFile != null) parts.Add("--data-binary " + Sh("@" + p.BinaryFile));
        // --form-string: a text value starting with @ or < must not be read as a file name
        foreach (var f in p.Form ?? []) parts.Add(f.IsFile ? "--form " + Sh($"{f.Name}=@\"{f.Value}\"") : "--form-string " + Sh($"{f.Name}={f.Value}"));
        parts.AddRange(network);
        return string.Join(" \\\n  ", parts);
    }

    // ---- PowerShell ----

    static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

    static string PowerShell(ResolvedRequest p, bool ordered)
    {
        var lines = new List<string>();
        var args = $"Invoke-RestMethod -Uri {Ps(p.Url)} -Method {p.Method}";
        // Content-Type goes to -ContentType: Windows PowerShell refuses it in -Headers.
        var contentType = p.Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
        var others = p.Headers.Where(h => h != contentType).GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (others.Count > 0)
        {
            lines.Add("$headers = @{");
            lines.AddRange(others.Select(g => $"    {Ps(g.Key)} = {Ps(string.Join(", ", g.Select(h => h.Value)))}"));
            lines.Add("}");
            args += " -Headers $headers";
        }
        if (contentType != null) args += $" -ContentType {Ps(contentType.Value)}";
        if (p.Body != null)
        {
            lines.Add($"$body = {Ps(p.Body)}");
            args += " -Body $body";
        }
        if (p.BinaryFile != null) args += $" -InFile {Ps(p.BinaryFile)}";
        if (p.Form is { Count: > 0 })
        {
            string Value(ResolvedFormField f) => f.IsFile ? $"(Get-Item -LiteralPath {Ps(f.Value)})" : Ps(f.Value);
            lines.Add("# -Form needs PowerShell 7 or later");
            lines.Add(ordered ? "$form = [ordered]@{" : "$form = @{");   // a GraphQL upload needs its parts in order
            lines.AddRange(p.Form.GroupBy(f => f.Name).Select(g => $"    {Ps(g.Key)} = " + (g.Count() == 1 ? Value(g.First()) : "@(" + string.Join(", ", g.Select(Value)) + ")")));
            lines.Add("}");
            args += " -Form $form";
        }
        lines.Add($"$response = {args}");
        lines.Add("$response | ConvertTo-Json -Depth 10");
        return Lines(lines);
    }

    // ---- C# and JavaScript: a JSON string literal is a valid literal in both ----

    static string Str(string s) => ReadableJson.Serialize(s);

    static string CSharp(ResolvedRequest p, bool events)
    {
        var lines = new List<string>
        {
            "using var client = new HttpClient();",
            $"using var request = new HttpRequestMessage(new HttpMethod({Str(p.Method)}), {Str(p.Url)});",
        };
        lines.AddRange(p.Headers.Where(h => !h.IsContent).Select(h => $"request.Headers.TryAddWithoutValidation({Str(h.Name)}, {Str(h.Value)});"));
        if (p.Body != null)
        {
            lines.Add($"request.Content = new StringContent({Str(p.Body)});");
            lines.Add("request.Content.Headers.ContentType = null;");
            lines.AddRange(p.Headers.Where(h => h.IsContent).Select(h => $"request.Content.Headers.TryAddWithoutValidation({Str(h.Name)}, {Str(h.Value)});"));
        }
        if (p.BinaryFile != null)
        {
            lines.Add($"request.Content = new StreamContent(File.OpenRead({Str(p.BinaryFile)}));");
            lines.Add("request.Content.Headers.ContentType = null;");
            lines.AddRange(p.Headers.Where(h => h.IsContent).Select(h => $"request.Content.Headers.TryAddWithoutValidation({Str(h.Name)}, {Str(h.Value)});"));
        }
        if (p.Form is { Count: > 0 })
        {
            lines.Add("var form = new MultipartFormDataContent();");
            lines.AddRange(p.Form.Select(f => f.IsFile
                ? $"form.Add(new StreamContent(File.OpenRead({Str(f.Value)})), {Str(f.Name)}, {Str(Path.GetFileName(f.Value))});"
                : $"form.Add(new StringContent({Str(f.Value)}), {Str(f.Name)});"));
            lines.Add("request.Content = form;");
        }
        lines.AddRange(events
            ? ["using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);", "await response.Content.CopyToAsync(Console.OpenStandardOutput());   // each event as it arrives"]
            : ["using var response = await client.SendAsync(request);", "Console.WriteLine(await response.Content.ReadAsStringAsync());"]);
        return Lines(lines);
    }

    static string Fetch(ResolvedRequest p, bool events)
    {
        var lines = new List<string>();
        var options = new List<string> { $"method: {Str(p.Method)}" };
        if (p.Headers.Count > 0)
        {
            lines.Add("const headers = new Headers();");
            lines.AddRange(p.Headers.Select(h => $"headers.append({Str(h.Name)}, {Str(h.Value)});"));
            options.Add("headers");
        }
        if (p.Body != null)
        {
            lines.Add($"const body = {Str(p.Body)};");
            options.Add("body");
        }
        if (p.BinaryFile != null)
        {
            lines.Add($"const body = fs.readFileSync({Str(p.BinaryFile)}); // or fileInput.files[0] in browser");
            options.Add("body");
        }
        if (p.Form is { Count: > 0 })
        {
            lines.Add("const body = new FormData();");
            lines.AddRange(p.Form.Select(f => f.IsFile
                ? $"body.append({Str(f.Name)}, fileInput.files[0], {Str(Path.GetFileName(f.Value))}); // fileInput: an <input type=\"file\">"
                : $"body.append({Str(f.Name)}, {Str(f.Value)});"));
            options.Add("body");
        }
        if (lines.Count > 0) lines.Add("");
        lines.Add($"fetch({Str(p.Url)}, {{ {string.Join(", ", options)} }})");
        lines.AddRange(events
            ? ["  .then(async response => {", "    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();",
               "    for (let part; !(part = await reader.read()).done;) console.log(part.value); // each event as it arrives", "  })"]
            : ["  .then(response => response.text())", "  .then(console.log)"]);
        lines.Add("  .catch(console.error);");
        return Lines(lines);
    }
}
