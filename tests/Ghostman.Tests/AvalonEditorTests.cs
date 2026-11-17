using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.Mvvm;
using Ghostman.ViewModels;
using Ghostman.Views;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

/// <summary>
/// Verifies AvalonEdit integration (ADR 0042):
/// - SpanColorizer maps Core/Presentation spans to active theme brushes in both Light and Dark themes.
/// - Two-way Text binding on AvalonEditBehavior.Text synchronizes VM and editor without clobbering caret.
/// - Variable completion opens on "{{" and inserts the selected variable.
/// - JSON folding and bracket highlighting work on CodeEditor.
/// - Every migrated editor is present in MainWindow with AutomationProperties.Name set.
/// </summary>
public class AvalonEditorTests
{
    static string Hex(Brush? b) => b is SolidColorBrush sb ? sb.Color.ToString() : "";

    [Fact]
    public void SpanColorizer_maps_tokens_to_theme_brushes_in_light_and_dark_themes() => InWindow((w, vm) =>
    {
        var box = (CodeEditor)w.FindName("RawBodyBox");
        var colorizer = box.Colorizer;

        // In Light theme
        vm.Theme = ThemeChoice.Light;
        Pump(w);

        var lightKey = Hex(colorizer.GetBrushForKind(JsonTokenKind.Key));
        var lightString = Hex(colorizer.GetBrushForKind(JsonTokenKind.String));
        var lightNumber = Hex(colorizer.GetBrushForKind(JsonTokenKind.Number));
        var lightLiteral = Hex(colorizer.GetBrushForKind(JsonTokenKind.Literal));
        var lightVariable = Hex(colorizer.GetBrushForKind(JsonTokenKind.Variable));
        var lightMissing = Hex(colorizer.GetBrushForKind(JsonTokenKind.MissingVariable));
        var lightMatch = Hex(colorizer.GetMatchBrush());

        Assert.NotEmpty(lightKey);
        Assert.NotEmpty(lightString);
        Assert.NotEmpty(lightNumber);
        Assert.NotEmpty(lightLiteral);
        Assert.NotEmpty(lightVariable);
        Assert.NotEmpty(lightMissing);
        Assert.NotEmpty(lightMatch);

        // In Dark theme
        vm.Theme = ThemeChoice.Dark;
        Pump(w);

        var darkKey = Hex(colorizer.GetBrushForKind(JsonTokenKind.Key));
        var darkString = Hex(colorizer.GetBrushForKind(JsonTokenKind.String));
        var darkNumber = Hex(colorizer.GetBrushForKind(JsonTokenKind.Number));
        var darkLiteral = Hex(colorizer.GetBrushForKind(JsonTokenKind.Literal));
        var darkVariable = Hex(colorizer.GetBrushForKind(JsonTokenKind.Variable));
        var darkMissing = Hex(colorizer.GetBrushForKind(JsonTokenKind.MissingVariable));
        var darkMatch = Hex(colorizer.GetMatchBrush());

        Assert.NotEmpty(darkKey);
        Assert.NotEmpty(darkString);
        Assert.NotEmpty(darkNumber);
        Assert.NotEmpty(darkLiteral);
        Assert.NotEmpty(darkVariable);
        Assert.NotEmpty(darkMissing);
        Assert.NotEmpty(darkMatch);

        // Brushes change across themes
        Assert.NotEqual(lightKey, darkKey);
        Assert.NotEqual(lightString, darkString);
        Assert.NotEqual(lightVariable, darkVariable);
    });

    [Fact]
    public void Two_way_text_binding_propagates_edits_both_ways_and_preserves_caret() => InWindow((w, vm) =>
    {
        for (DependencyObject d = (DependencyObject)w.FindName("RawBodyBox"); d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
        Pump(w);

        var box = (CodeEditor)w.FindName("RawBodyBox");

        // Typing / text edit in box updates VM
        box.Text = "{\"title\": \"hello\"}";
        Pump(w);
        Assert.Equal("{\"title\": \"hello\"}", vm.Editor.Body);

        // Caret placement preserved when VM updates
        box.CaretOffset = 5;
        vm.Editor.Body = "{\"title\": \"world!\"}";
        Pump(w);
        Assert.Equal("{\"title\": \"world!\"}", box.Text);
        Assert.Equal(5, box.CaretOffset);
    });

    [Fact]
    public void Variable_completion_opens_and_inserts_variable() => InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "apiHost", Value = "example.com" });

        for (DependencyObject d = (DependencyObject)w.FindName("RawBodyBox"); d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
        Pump(w);

        var box = (CodeEditor)w.FindName("RawBodyBox");
        box.Focus();
        box.Text = "{\"host\": \"{{";
        box.CaretOffset = box.Text.Length;
        box.SuggestVariables();
        Pump(w);

        var names = VariableTextBox.GetSource(box)?.Names("") ?? [];
        Assert.Contains("apiHost", names);

        // Inserting the variable
        var completing = VariableScanner.Completing(box.Text, box.CaretOffset);
        Assert.NotNull(completing);
        var item = new CodeEditor.VariableCompletionData("apiHost");
        item.Complete(box.TextArea, new TextSegment { StartOffset = completing.Value.Start, Length = box.CaretOffset - completing.Value.Start }, EventArgs.Empty);
        Pump(w);

        Assert.Equal("{\"host\": \"{{apiHost}}", box.Text);
    });

    [Fact]
    public void Json_folding_strategy_creates_foldings_for_nested_blocks() => OnSta(() =>
    {
        var doc = new TextDocument("{\n  \"nested\": {\n    \"a\": 1\n  }\n}");
        var strategy = new JsonXmlFoldingStrategy();
        var foldings = strategy.CreateBraceFoldings(doc).ToList();

        Assert.True(foldings.Count >= 2, "Expected outer object and inner object to produce foldings");
        Assert.Equal(doc.Text.IndexOf('{'), foldings[0].StartOffset);
        Assert.Equal(doc.Text.LastIndexOf('}') + 1, foldings[0].EndOffset);
    });

    [Fact]
    public void Bracket_highlight_matches_paired_braces() => OnSta(() =>
    {
        var editor = new CodeEditor { Text = "{ \"a\": [ 1, 2 ] }" };
        var renderer = new BracketHighlightRenderer(editor);

        // Caret right after outer '{'
        editor.CaretOffset = 1;
        renderer.Update();
        var (open1, close1) = renderer.MatchedBrackets;
        Assert.NotNull(open1);
        Assert.NotNull(close1);
        Assert.Equal(0, open1.StartOffset);
        Assert.Equal(editor.Text.Length - 1, close1.StartOffset);

        // Caret right after '['
        editor.CaretOffset = editor.Text.IndexOf('[') + 1;
        renderer.Update();
        var (open2, close2) = renderer.MatchedBrackets;
        Assert.NotNull(open2);
        Assert.NotNull(close2);
        Assert.Equal(editor.Text.IndexOf('['), open2.StartOffset);
        Assert.Equal(editor.Text.IndexOf(']'), close2.StartOffset);
    });

    [Fact]
    public void All_migrated_editors_are_present_with_automation_names() => InWindow((w, vm) =>
    {
        var rawBody = w.FindName("RawBodyBox");
        Assert.IsType<CodeEditor>(rawBody);
        Assert.Equal("Raw body", AutomationProperties.GetName((UIElement)rawBody));

        var preScript = w.FindName("PreRequestScriptBox");
        Assert.IsType<ScriptTextBox>(preScript);
        Assert.Equal("Pre-request script", AutomationProperties.GetName((UIElement)preScript));

        var postScript = w.FindName("PostResponseScriptBox");
        Assert.IsType<ScriptTextBox>(postScript);
        Assert.Equal("Post-response script", AutomationProperties.GetName((UIElement)postScript));

        var responseBody = w.FindName("ResponseBody");
        Assert.IsType<CodeEditor>(responseBody);
        Assert.Equal("Response body", AutomationProperties.GetName((UIElement)responseBody));
    });
}
