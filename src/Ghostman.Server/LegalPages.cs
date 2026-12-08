using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Ghostman.Server;

/// <summary>
/// Serves the hosted service's Terms of Service and Privacy Policy from the canonical markdown files embedded from
/// <c>docs/legal/</c> (ADR 0052, RQ-L5).
/// </summary>
public static partial class LegalPages
{
    public static string TermsHtml => RenderResource("Ghostman.Server.Legal.terms.md", "Ghostman — Terms of Service", "privacy");
    public static string PrivacyHtml => RenderResource("Ghostman.Server.Legal.privacy.md", "Ghostman — Privacy Policy", "terms");

    static string RenderResource(string resourceName, string title, string siblingSlug)
    {
        var assembly = typeof(LegalPages).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded legal resource '{resourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return MarkdownToHtml(reader.ReadToEnd(), title, siblingSlug);
    }

    public static string MarkdownToHtml(string markdown, string title, string? siblingSlug = null)
    {
        var body = new StringBuilder();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inUl = false;
        var inOl = false;

        void CloseLists()
        {
            if (inUl) { body.AppendLine("</ul>"); inUl = false; }
            if (inOl) { body.AppendLine("</ol>"); inOl = false; }
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                CloseLists();
                continue;
            }
            if (line == "---")
            {
                CloseLists();
                body.AppendLine("<hr/>");
                continue;
            }
            if (line.StartsWith("### "))
            {
                CloseLists();
                body.Append("<h3>").Append(Inline(line[4..])).AppendLine("</h3>");
                continue;
            }
            if (line.StartsWith("## "))
            {
                CloseLists();
                body.Append("<h2>").Append(Inline(line[3..])).AppendLine("</h2>");
                continue;
            }
            if (line.StartsWith("# "))
            {
                CloseLists();
                body.Append("<h1>").Append(Inline(line[2..])).AppendLine("</h1>");
                continue;
            }
            if (line.StartsWith("- "))
            {
                if (inOl) { body.AppendLine("</ol>"); inOl = false; }
                if (!inUl) { body.AppendLine("<ul>"); inUl = true; }
                body.Append("<li>").Append(Inline(line[2..])).AppendLine("</li>");
                continue;
            }
            var olMatch = OrderedListRegex().Match(line);
            if (olMatch.Success)
            {
                if (inUl) { body.AppendLine("</ul>"); inUl = false; }
                if (!inOl) { body.AppendLine("<ol>"); inOl = true; }
                body.Append("<li>").Append(Inline(olMatch.Groups[1].Value)).AppendLine("</li>");
                continue;
            }
            CloseLists();
            body.Append("<p>").Append(Inline(line)).AppendLine("</p>");
        }
        CloseLists();

        var nav = siblingSlug switch
        {
            "privacy" => "<nav><a href=\"/legal/terms\">Terms of Service</a> &middot; <a href=\"/legal/privacy\">Privacy Policy</a></nav>",
            "terms" => "<nav><a href=\"/legal/terms\">Terms of Service</a> &middot; <a href=\"/legal/privacy\">Privacy Policy</a></nav>",
            _ => ""
        };

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8"/>
              <meta name="viewport" content="width=device-width, initial-scale=1"/>
              <title>{{WebUtility.HtmlEncode(title)}}</title>
              <style>
                :root { color-scheme: light dark; --bg: #ffffff; --fg: #1b1f24; --muted: #57606a; --border: #d0d7de; --code: #f6f8fa; --link: #0969da; }
                @media (prefers-color-scheme: dark) {
                  :root { --bg: #0d1117; --fg: #e6edf3; --muted: #8b949e; --border: #30363d; --code: #161b22; --link: #58a6ff; }
                }
                body { margin: 0; padding: 2rem 1rem 4rem; background: var(--bg); color: var(--fg); font: 16px/1.6 -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; }
                main { max-width: 780px; margin: 0 auto; }
                nav { margin-bottom: 1.5rem; font-size: 0.9rem; color: var(--muted); }
                a { color: var(--link); }
                h1 { font-size: 1.9rem; margin: 0 0 0.75rem; }
                h2 { font-size: 1.35rem; margin: 2rem 0 0.5rem; border-bottom: 1px solid var(--border); padding-bottom: 0.25rem; }
                h3 { font-size: 1.1rem; margin: 1.25rem 0 0.4rem; }
                hr { border: 0; border-top: 1px solid var(--border); margin: 1.5rem 0; }
                code { background: var(--code); padding: 0.15em 0.35em; border-radius: 4px; font-size: 0.9em; }
                ul, ol { padding-left: 1.5rem; }
                li { margin: 0.3rem 0; }
              </style>
            </head>
            <body>
              <main>
                {{nav}}
                {{body}}
              </main>
            </body>
            </html>
            """;
    }

    static string Inline(string text)
    {
        var encoded = WebUtility.HtmlEncode(text);
        encoded = InlineCodeRegex().Replace(encoded, "<code>$1</code>");
        encoded = BoldRegex().Replace(encoded, "<strong>$1</strong>");
        encoded = ItalicRegex().Replace(encoded, "<em>$1</em>");
        return encoded;
    }

    [GeneratedRegex(@"^\d+\.\s+(.*)$")]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"\*([^*]+)\*")]
    private static partial Regex ItalicRegex();
}
