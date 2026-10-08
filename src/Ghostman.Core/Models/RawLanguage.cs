using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>
/// The language of a raw body, which decides its Content-Type. Auto is first (the default) so requests saved before
/// the picker existed keep the old behaviour: JSON when the body starts with { or [, plain text otherwise.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RawLanguage { Auto, Text, Json, Xml, Html, JavaScript }

public static class RawLanguages
{
    /// <summary>The Content-Type sent for <paramref name="body"/> in this language.</summary>
    public static string ContentType(this RawLanguage language, string body) => language.Resolve(body) switch
    {
        RawLanguage.Json => "application/json",
        RawLanguage.Xml => "application/xml",
        RawLanguage.Html => "text/html",
        RawLanguage.JavaScript => "application/javascript",
        _ => "text/plain",
    };

    /// <summary>The language name Postman uses in <c>options.raw.language</c>.</summary>
    public static string PostmanName(this RawLanguage language, string body) => language.Resolve(body).ToString().ToLowerInvariant();

    /// <summary>Reads a Postman language name; anything unknown or missing is Auto.</summary>
    public static RawLanguage FromPostman(string name) =>
        Enum.TryParse<RawLanguage>(name, ignoreCase: true, out var language) && language != RawLanguage.Auto ? language : RawLanguage.Auto;

    // Auto becomes JSON or Text from the content; an explicit language is kept.
    static RawLanguage Resolve(this RawLanguage language, string body)
    {
        if (language != RawLanguage.Auto) return language;
        var trimmed = body.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[') ? RawLanguage.Json : RawLanguage.Text;
    }
}
