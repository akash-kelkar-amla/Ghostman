using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>
/// Writes a request as code in another tool or language. URL, headers, auth and body come from <see cref="RequestBuilder"/>,
/// so the code sends what Send sends (variables filled in). Form-data files are named, not read: the code reads them.
/// </summary>
public static class CodeGenerator
{
    public static readonly string[] Languages = ["cURL", "PowerShell", "C# HttpClient", "JavaScript fetch"];

    record Header(string Name, string Value, bool IsContent);
    record Field(string Name, string Value, bool IsFile);
    record Plan(string Method, string Url, List<Header> Headers, string? Body, List<Field>? Form, string? BinaryFile);

    /// <summary>Throws what <see cref="RequestBuilder.Build"/> throws for a request that cannot be sent (bad URL, header).</summary>
    public static string Generate(string language, RequestDef r, EnvironmentSet? env)
    {
        var p = PlanFor(r, env);
        return language switch
        {
            "cURL" => Curl(p),
            "PowerShell" => PowerShell(p),
            "C# HttpClient" => CSharp(p),
            "JavaScript fetch" => Fetch(p),
            _ => throw new ArgumentOutOfRangeException(nameof(language), language, null),
        };
    }

    static Plan PlanFor(RequestDef r, EnvironmentSet? env)
    {
        var copy = r.Clone();
        var multipart = r.BodyType == BodyType.FormData;
        var binaryPath = r.BodyType == BodyType.Binary ? Resolve(r.BinaryFilePath ?? "", env) : null;
        var hasBinary = !string.IsNullOrWhiteSpace(binaryPath);
        if (multipart || r.BodyType == BodyType.Binary) { copy.BodyType = BodyType.Raw; copy.Body = ""; }   // no content: files stay unopened, the tool sets the boundary
        using var m = RequestBuilder.Build(copy, env);

        var headers = m.Headers.NonValidated.SelectMany(h => h.Value.Select(v => new Header(h.Key, v, false))).ToList();
        if (m.Content != null)
            headers.AddRange(m.Content.Headers.NonValidated.Where(h => h.Key != "Content-Length")
                .SelectMany(h => h.Value.Select(v => new Header(h.Key, v, true))));
        if (hasBinary && !headers.Any(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            headers.Add(new Header("Content-Type", MimeTypes.For(Path.GetExtension(binaryPath!)), true));
        var form = multipart
            ? r.FormDataFields.Where(f => f.Enabled && f.Key != "").Select(f => new Field(Resolve(f.Key, env), Resolve(f.Value, env), f.IsFile)).ToList()
            : null;
        // The content is a string or url-encoded pairs already in memory (multipart/binary were left out above), so this read is synchronous.
        // AbsoluteUri is the escaped URL HttpClient sends (a b -> a%20b); OriginalString kept spaces, which curl rejects.
        return new(m.Method.Method, m.RequestUri!.AbsoluteUri, headers, m.Content?.ReadAsStringAsync().GetAwaiter().GetResult(), form, hasBinary ? binaryPath : null);
    }

    static string Lines(IEnumerable<string> lines) => string.Join("\n", lines);

    // ---- cURL (bash) ----

    static string Sh(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static string Curl(Plan p)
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
        return string.Join(" \\\n  ", parts);
    }

    // ---- PowerShell ----

    static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

    static string PowerShell(Plan p)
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
            string Value(Field f) => f.IsFile ? $"(Get-Item -LiteralPath {Ps(f.Value)})" : Ps(f.Value);
            lines.Add("# -Form needs PowerShell 7 or later");
            lines.Add("$form = @{");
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

    static string CSharp(Plan p)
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
        lines.Add("using var response = await client.SendAsync(request);");
        lines.Add("Console.WriteLine(await response.Content.ReadAsStringAsync());");
        return Lines(lines);
    }

    static string Fetch(Plan p)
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
        lines.Add("  .then(response => response.text())");
        lines.Add("  .then(console.log)");
        lines.Add("  .catch(console.error);");
        return Lines(lines);
    }
}
