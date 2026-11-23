using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using Ghostman.Desktop.Views;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Verifies code folding parity (ADR 0042, ADR 0058):
/// JsonXmlFoldingStrategy produces valid fold sections for JSON and XML payloads.
/// </summary>
public class JsonXmlFoldingStrategyTests
{
    [Fact]
    public void Json_folding_strategy_creates_foldings_for_nested_blocks()
    {
        var doc = new TextDocument("{\n  \"nested\": {\n    \"a\": 1\n  }\n}");
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        Assert.True(foldings.Count >= 2, "Expected outer object and inner object to produce foldings");
        Assert.Equal(doc.Text.IndexOf('{'), foldings[0].StartOffset);
        Assert.Equal(doc.Text.LastIndexOf('}') + 1, foldings[0].EndOffset);
        Assert.Equal("{...}", foldings[0].Name);
    }

    [Fact]
    public void Json_folding_strategy_handles_arrays_and_objects()
    {
        var doc = new TextDocument("[\n  {\n    \"id\": 1\n  }\n]");
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        Assert.True(foldings.Count >= 2);
        Assert.Equal("[...]", foldings[0].Name);
        Assert.Equal("{...}", foldings[1].Name);
    }

    [Fact]
    public void Json_folding_strategy_ignores_single_line_braces()
    {
        var doc = new TextDocument("{\"single\": [1, 2, 3]}");
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        Assert.Empty(foldings);
    }

    [Fact]
    public void Json_folding_strategy_ignores_braces_and_brackets_inside_strings()
    {
        var text = "{\n  \"msg\": \"{ not an object } and [ not an array ]\",\n  \"data\": {\n    \"x\": 1\n  }\n}";
        var doc = new TextDocument(text);
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        // Only the outer object and "data" object should fold, string contents must be ignored
        Assert.Equal(2, foldings.Count);
        Assert.Equal(doc.Text.IndexOf('{'), foldings[0].StartOffset);
        Assert.Equal(doc.Text.IndexOf("{\n    \"x\""), foldings[1].StartOffset);
    }

    [Fact]
    public void Json_folding_strategy_handles_escaped_quotes_inside_strings()
    {
        var text = "{\n  \"msg\": \"escaped \\\" quote with { brace \\\" \",\n  \"obj\": {\n    \"val\": 10\n  }\n}";
        var doc = new TextDocument(text);
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        Assert.Equal(2, foldings.Count);
    }

    [AvaloniaFact]
    public void JsonXmlFoldingStrategy_produces_valid_foldings_for_multiline_xml_payloads()
    {
        var xml = """
            <root>
              <item id="1">
                <name>Ghostman</name>
                <description>API Testing</description>
              </item>
              <item id="2">
                <name>Desktop</name>
                <description>Avalonia Port</description>
              </item>
            </root>
            """;

        var editor = new CodeEditor { Text = xml };
        var manager = FoldingManager.Install(editor.TextArea);
        var strategy = new JsonXmlFoldingStrategy();

        strategy.UpdateFoldings(manager, editor.Document);

        var foldings = manager.AllFoldings.ToList();
        Assert.NotEmpty(foldings);

        // <root> and the two <item> elements should have foldings
        Assert.True(foldings.Count >= 3, $"Expected at least 3 fold sections for root and items, got {foldings.Count}");

        // First fold should begin at the <root> element
        Assert.Equal(0, foldings[0].StartOffset);
        Assert.Equal(xml.Length, foldings[0].EndOffset);
    }

    [AvaloniaFact]
    public void JsonXmlFoldingStrategy_handles_self_closing_xml_and_invalid_xml_safely()
    {
        var xml = """
            <root>
              <item id="1" />
              <item id="2" />
            </root>
            """;

        var editor = new CodeEditor { Text = xml };
        var manager = FoldingManager.Install(editor.TextArea);
        var strategy = new JsonXmlFoldingStrategy();

        strategy.UpdateFoldings(manager, editor.Document);

        var foldings = manager.AllFoldings.ToList();
        Assert.NotEmpty(foldings);
        // Self closing items shouldn't produce multi-line foldings, only <root>
        Assert.Single(foldings);

        // Malformed XML falls through to brace folding without crashing
        var malformed = "<root>\n  <item>\n</unmatched>";
        editor.Text = malformed;
        strategy.UpdateFoldings(manager, editor.Document);
    }

    [AvaloniaFact]
    public void JsonXmlFoldingStrategy_handles_empty_and_null_documents_gracefully()
    {
        var editor = new CodeEditor { Text = "" };
        var manager = FoldingManager.Install(editor.TextArea);
        var strategy = new JsonXmlFoldingStrategy();

        strategy.UpdateFoldings(manager, editor.Document);
        Assert.Empty(manager.AllFoldings);
    }
}
