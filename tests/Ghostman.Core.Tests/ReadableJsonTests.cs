using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>#181: JSON shown to people keeps every character as typed, emoji (outside the BMP) included.</summary>
public class ReadableJsonTests
{
    const string Body = "{\"name\":\"José Müller\",\"city\":\"東京\",\"emoji\":\"😀\",\"quote\":\"say \\\"hi\\\"\",\"tag\":\"<b>&amp;\"}";

    [Fact]
    public void Pretty_keeps_emoji_and_other_characters_as_typed()
    {
        var pretty = BodyFormatter.Pretty(Body);

        Assert.Contains("\"emoji\": \"😀\"", pretty);
        Assert.Contains("\"city\": \"東京\"", pretty);
        Assert.Contains("\"name\": \"José Müller\"", pretty);
        Assert.Contains("\"quote\": \"say \\\"hi\\\"\"", pretty);
        Assert.Contains("\"tag\": \"<b>&amp;\"", pretty);
        Assert.DoesNotContain("\\uD83D", pretty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Beautify_does_not_rewrite_a_typed_emoji()
    {
        var result = BodyBeautifier.Beautify("{\"e\":\"😀\",\"j\":\"日本\"}", RawLanguage.Json);

        Assert.Contains("\"e\": \"😀\"", result.Text);
        Assert.Contains("\"j\": \"日本\"", result.Text);
    }

    [Fact]
    public void A_typed_backslash_u_sequence_is_text_and_stays_escaped()
    {
        // The value is a backslash followed by the letters "uD83D\uDE00", not an emoji: it must stay that way.
        var pretty = BodyFormatter.Pretty("{\"s\":\"\\\\uD83D\\\\uDE00\"}");

        Assert.Contains("\"s\": \"\\\\uD83D\\\\uDE00\"", pretty);
        Assert.DoesNotContain("😀", pretty);
    }

    [Fact]
    public void Emoji_round_trips_and_the_result_is_still_valid_json()
    {
        var pretty = BodyFormatter.Pretty(Body);

        using var doc = System.Text.Json.JsonDocument.Parse(pretty);
        Assert.Equal("😀", doc.RootElement.GetProperty("emoji").GetString());
    }

    [Fact]
    public void Tree_and_code_dialog_show_the_emoji_too()
    {
        var tree = JsonTreeBuilder.Build(Body)!;
        Assert.Contains(tree.Children, n => n.Display.Contains("😀"));

        var request = new RequestDef { Method = "POST", Url = "https://api.test/x", Body = "{\"e\":\"😀\"}" };
        var fetch = CodeGenerator.Generate("JavaScript fetch", request, null);
        Assert.Contains("😀", fetch);
        Assert.DoesNotContain("\\uD83D", fetch, StringComparison.OrdinalIgnoreCase);
    }
}
