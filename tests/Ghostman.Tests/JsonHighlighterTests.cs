using Ghostman.Core.Http;

namespace Ghostman.Tests;

public class JsonHighlighterTests
{
    // "kind:text" for every token, in order.
    static string[] Tokens(string json) =>
        JsonHighlighter.Tokenize(json).Select(t => $"{t.Kind}:{json.Substring(t.Start, t.Length)}").ToArray();

    [Fact]
    public void Classifies_keys_strings_numbers_literals_and_punctuation()
    {
        var json = "{\"a\": [1, -2.5e+3, \"s\", true, false, null]}";

        Assert.Equal(
        [
            "Punctuation:{", "Key:\"a\"", "Punctuation::", "Punctuation:[",
            "Number:1", "Punctuation:,", "Number:-2.5e+3", "Punctuation:,", "String:\"s\"", "Punctuation:,",
            "Literal:true", "Punctuation:,", "Literal:false", "Punctuation:,", "Literal:null",
            "Punctuation:]", "Punctuation:}",
        ], Tokens(json));
    }

    [Fact]
    public void A_key_is_told_from_a_string_by_the_colon_after_it_even_across_whitespace()
    {
        var json = "{\"k\"   \n  : \"v\"}";

        var kinds = JsonHighlighter.Tokenize(json).Where(t => t.Kind is JsonTokenKind.Key or JsonTokenKind.String).Select(t => t.Kind);

        Assert.Equal([JsonTokenKind.Key, JsonTokenKind.String], kinds);
    }

    [Fact]
    public void Colons_commas_braces_and_digits_inside_strings_stay_part_of_the_string()
    {
        var json = "{\"note\":\"a: b, {c} [1] true 42\"}";

        Assert.Equal(["Punctuation:{", "Key:\"note\"", "Punctuation::", "String:\"a: b, {c} [1] true 42\"", "Punctuation:}"], Tokens(json));
    }

    [Fact]
    public void Escaped_quotes_and_backslashes_do_not_end_a_string_early()
    {
        var json = "{\"s\":\"say \\\"hi\\\" \\\\ done\",\"t\":1}";   // "say \"hi\" \\ done"

        var tokens = Tokens(json);

        Assert.Contains("String:\"say \\\"hi\\\" \\\\ done\"", tokens);
        Assert.Contains("Number:1", tokens);
    }

    [Fact]
    public void Offsets_are_character_offsets_even_with_non_ascii_text()
    {
        var json = "{\"nom\":\"é à ü 日本\",\"n\":7}";

        var tokens = JsonHighlighter.Tokenize(json);

        Assert.All(tokens, t => Assert.True(t.Start + t.Length <= json.Length));
        Assert.Equal("\"é à ü 日本\"", json.Substring(tokens.Single(t => t.Kind == JsonTokenKind.String).Start, tokens.Single(t => t.Kind == JsonTokenKind.String).Length));
        Assert.Equal("7", json.Substring(tokens.Single(t => t.Kind == JsonTokenKind.Number).Start, 1));
    }

    [Fact]
    public void Whitespace_has_no_token_and_tokens_never_overlap_or_run_backwards()
    {
        var json = BodyFormatter.Pretty("{\"users\":[{\"id\":1,\"name\":\"ann\",\"ok\":true,\"x\":null}],\"total\":1}");

        var tokens = JsonHighlighter.Tokenize(json);

        var end = 0;
        foreach (var t in tokens)
        {
            Assert.True(t.Start >= end, "tokens must be ordered and non-overlapping");
            Assert.False(string.IsNullOrWhiteSpace(json.Substring(t.Start, t.Length)));
            end = t.Start + t.Length;
        }
    }

    [Theory]
    [InlineData("1")]
    [InlineData("-0.5")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("\"just a string\"")]
    public void A_json_primitive_is_a_single_token(string json) => Assert.Single(JsonHighlighter.Tokenize(json));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("plain text")]
    [InlineData("<html><body>hi</body></html>")]
    [InlineData("{ broken")]
    [InlineData("{\"a\":1,}")]
    public void Text_that_is_not_json_gets_no_tokens_so_it_is_never_coloured_by_accident(string text) =>
        Assert.Empty(JsonHighlighter.Tokenize(text));

    [Fact]
    public void Numbers_followed_by_punctuation_stop_at_the_punctuation()
    {
        Assert.Equal(["Punctuation:[", "Number:1", "Punctuation:,", "Number:22", "Punctuation:]"], Tokens("[1,22]"));
    }
}
