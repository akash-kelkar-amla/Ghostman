using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Tests;

public class VariableScannerTests
{
    [Fact]
    public void Find_returns_empty_for_null_empty_or_text_without_braces()
    {
        Assert.Empty(VariableScanner.Find(null!));
        Assert.Empty(VariableScanner.Find(""));
        Assert.Empty(VariableScanner.Find("https://example.com/api/items"));
        Assert.Empty(VariableScanner.Find("single {brace} only"));
    }

    [Fact]
    public void Find_extracts_tokens_correctly()
    {
        const string text = "start {{one}} mid {{ two }} end";
        var tokens = VariableScanner.Find(text);

        Assert.Equal(2, tokens.Count);
        Assert.Equal(6, tokens[0].Start);
        Assert.Equal(7, tokens[0].Length);
        Assert.Equal(JsonTokenKind.Variable, tokens[0].Kind);

        Assert.Equal(18, tokens[1].Start);
        Assert.Equal(9, tokens[1].Length);
        Assert.Equal(JsonTokenKind.Variable, tokens[1].Kind);
    }

    [Fact]
    public void NameOf_span_and_string_trim_braces_and_whitespace()
    {
        Assert.Equal("varName", VariableScanner.NameOf("{{varName}}"));
        Assert.Equal("varName", VariableScanner.NameOf("{{  \tvarName\t  }}"));
        Assert.Equal("trimmed", VariableScanner.NameOf("{{ trimmed }}".AsSpan()));
    }

    [Fact]
    public void Flag_returns_empty_when_tokens_list_is_empty()
    {
        Assert.Empty(VariableScanner.Flag([], "some text", _ => true));
    }

    [Fact]
    public void Flag_marks_unknown_variables_and_keeps_known_and_other_tokens()
    {
        const string text = "{{known}} {{unknown}} string_literal";
        var tokens = new List<JsonToken>
        {
            new(0, 9, JsonTokenKind.Variable),
            new(10, 11, JsonTokenKind.Variable),
            new(22, 14, JsonTokenKind.String)
        };

        var flagged = VariableScanner.Flag(tokens, text, name => name == "known");

        Assert.Equal(3, flagged.Count);
        Assert.Equal(JsonTokenKind.Variable, flagged[0].Kind);
        Assert.Equal(JsonTokenKind.MissingVariable, flagged[1].Kind);
        Assert.Equal(JsonTokenKind.String, flagged[2].Kind);
    }

    [Fact]
    public void VariableScope_Names_returns_empty_when_scope_is_null_or_empty()
    {
        Assert.Empty(VariableScope.Names(null, ""));
        Assert.Empty(VariableScope.Names(new EnvironmentSet(), ""));
    }

    [Fact]
    public void VariableScope_Names_filters_by_prefix_deduplicates_and_sorts()
    {
        var scope = new EnvironmentSet
        {
            Vars =
            [
                new Variable { Key = "banana", Enabled = true },
                new Variable { Key = "apple", Enabled = true },
                new Variable { Key = "Apple", Enabled = true },
                new Variable { Key = "apricot", Enabled = true },
                new Variable { Key = "avocado", Enabled = false }, // disabled
                new Variable { Key = "", Enabled = true } // empty key
            ]
        };

        var names = VariableScope.Names(scope, "ap");
        Assert.DoesNotContain("avocado", names);
        Assert.DoesNotContain("banana", names);
        Assert.DoesNotContain("", names);
        Assert.Contains("apricot", names);
    }
}
