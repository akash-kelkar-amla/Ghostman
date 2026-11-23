using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using Ghostman.Core.Http;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

public class SpanColorizerTests
{
    static Color BrushColor(IBrush? b) => b is ISolidColorBrush sb ? sb.Color : default;

    [AvaloniaFact]
    public void SpanColorizer_resolves_all_token_kind_brushes_in_light_and_dark_themes()
    {
        var colorizer = new SpanColorizer();

        // Test Light Theme
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;

        var lightKey = colorizer.GetBrushForKind(JsonTokenKind.Key);
        var lightString = colorizer.GetBrushForKind(JsonTokenKind.String);
        var lightNumber = colorizer.GetBrushForKind(JsonTokenKind.Number);
        var lightLiteral = colorizer.GetBrushForKind(JsonTokenKind.Literal);
        var lightPunctuation = colorizer.GetBrushForKind(JsonTokenKind.Punctuation);
        var lightVariable = colorizer.GetBrushForKind(JsonTokenKind.Variable);
        var lightMissing = colorizer.GetBrushForKind(JsonTokenKind.MissingVariable);
        var lightMatch = colorizer.GetMatchBrush();

        Assert.NotNull(lightKey);
        Assert.NotNull(lightString);
        Assert.NotNull(lightNumber);
        Assert.NotNull(lightLiteral);
        Assert.NotNull(lightPunctuation);
        Assert.NotNull(lightVariable);
        Assert.NotNull(lightMissing);
        Assert.NotNull(lightMatch);

        // Test Dark Theme
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;

        var darkKey = colorizer.GetBrushForKind(JsonTokenKind.Key);
        var darkString = colorizer.GetBrushForKind(JsonTokenKind.String);
        var darkNumber = colorizer.GetBrushForKind(JsonTokenKind.Number);
        var darkLiteral = colorizer.GetBrushForKind(JsonTokenKind.Literal);
        var darkPunctuation = colorizer.GetBrushForKind(JsonTokenKind.Punctuation);
        var darkVariable = colorizer.GetBrushForKind(JsonTokenKind.Variable);
        var darkMissing = colorizer.GetBrushForKind(JsonTokenKind.MissingVariable);
        var darkMatch = colorizer.GetMatchBrush();

        Assert.NotNull(darkKey);
        Assert.NotNull(darkString);
        Assert.NotNull(darkNumber);
        Assert.NotNull(darkLiteral);
        Assert.NotNull(darkPunctuation);
        Assert.NotNull(darkVariable);
        Assert.NotNull(darkMissing);
        Assert.NotNull(darkMatch);

        // Colors change across themes
        var lightKeyColor = ((ISolidColorBrush)lightKey!).Color;
        var darkKeyColor = ((ISolidColorBrush)darkKey!).Color;
        Assert.NotEqual(lightKeyColor, darkKeyColor);

        var lightVarColor = ((ISolidColorBrush)lightVariable!).Color;
        var darkVarColor = ((ISolidColorBrush)darkVariable!).Color;
        Assert.NotEqual(lightVarColor, darkVarColor);
    }

    [AvaloniaFact]
    public void SpanColorizer_sets_and_reads_coloured_text_and_highlight_span()
    {
        var colorizer = new SpanColorizer();
        var coloured = new ColouredText("{\"key\": 123}", [new JsonToken(1, 5, JsonTokenKind.Key)]);
        var span = new TextSpan(1, 5);

        colorizer.ColouredText = coloured;
        colorizer.HighlightSpan = span;

        Assert.Same(coloured, colorizer.ColouredText);
        Assert.Equal(span, colorizer.HighlightSpan);
    }

    [AvaloniaFact]
    public void SpanColorizer_accurately_transforms_document_lines_based_on_ColouredText_spans()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;

        var window = new Window { Width = 800, Height = 600 };
        var editor = new CodeEditor();
        window.Content = editor;
        window.Show();

        var text = "{\n  \"key\": \"value\",\n  \"count\": 123,\n  \"host\": \"{{apiHost}}\"\n}";
        editor.Text = text;

        var keySpan = new JsonToken(text.IndexOf("\"key\""), 5, JsonTokenKind.Key);
        var valSpan = new JsonToken(text.IndexOf("\"value\""), 7, JsonTokenKind.String);
        var countKeySpan = new JsonToken(text.IndexOf("\"count\""), 7, JsonTokenKind.Key);
        var numSpan = new JsonToken(text.IndexOf("123"), 3, JsonTokenKind.Number);
        var hostKeySpan = new JsonToken(text.IndexOf("\"host\""), 6, JsonTokenKind.Key);
        var varSpan = new JsonToken(text.IndexOf("{{apiHost}}"), 11, JsonTokenKind.Variable);

        var coloured = new ColouredText(text, [keySpan, valSpan, countKeySpan, numSpan, hostKeySpan, varSpan]);
        editor.ColouredText = coloured;

        var matchSpan = new TextSpan(text.IndexOf("value"), 5);
        editor.HighlightSpan = matchSpan;

        var keyBrush = editor.Colorizer.GetBrushForKind(JsonTokenKind.Key);
        var stringBrush = editor.Colorizer.GetBrushForKind(JsonTokenKind.String);
        var numberBrush = editor.Colorizer.GetBrushForKind(JsonTokenKind.Number);
        var variableBrush = editor.Colorizer.GetBrushForKind(JsonTokenKind.Variable);
        var matchBrush = editor.Colorizer.GetMatchBrush();

        Assert.NotNull(keyBrush);
        Assert.NotNull(stringBrush);
        Assert.NotNull(numberBrush);
        Assert.NotNull(variableBrush);
        Assert.NotNull(matchBrush);

        // Line 2: "  \"key\": \"value\","
        var line2Doc = editor.Document.GetLineByNumber(2);
        var line2 = editor.TextArea.TextView.GetOrConstructVisualLine(line2Doc);
        Assert.NotNull(line2);
        Assert.NotEmpty(line2.Elements);
        Assert.Contains(line2.Elements, el => BrushColor(el.TextRunProperties.ForegroundBrush) == BrushColor(keyBrush));
        Assert.Contains(line2.Elements, el => BrushColor(el.BackgroundBrush) == BrushColor(matchBrush));

        // Line 3: "  \"count\": 123,"
        var line3Doc = editor.Document.GetLineByNumber(3);
        var line3 = editor.TextArea.TextView.GetOrConstructVisualLine(line3Doc);
        Assert.NotNull(line3);
        Assert.Contains(line3.Elements, el => BrushColor(el.TextRunProperties.ForegroundBrush) == BrushColor(numberBrush));

        // Line 4: "  \"host\": \"{{apiHost}}\""
        var line4Doc = editor.Document.GetLineByNumber(4);
        var line4 = editor.TextArea.TextView.GetOrConstructVisualLine(line4Doc);
        Assert.NotNull(line4);
        Assert.Contains(line4.Elements, el => BrushColor(el.TextRunProperties.ForegroundBrush) == BrushColor(variableBrush));

        window.Close();
    }

    [AvaloniaFact]
    public void SpanColorizer_handles_empty_tokens_and_out_of_bounds_gracefully()
    {
        var window = new Window { Width = 600, Height = 400 };
        var editor = new CodeEditor { Text = "line 1\nline 2" };
        window.Content = editor;
        window.Show();

        // Null coloured text
        editor.ColouredText = null;
        editor.HighlightSpan = null;
        var line1 = editor.TextArea.TextView.GetOrConstructVisualLine(editor.Document.GetLineByNumber(1));
        Assert.NotNull(line1);

        // Out-of-bounds spans
        editor.ColouredText = new ColouredText(editor.Text, [new JsonToken(999, 10, JsonTokenKind.Key)]);
        editor.HighlightSpan = new TextSpan(999, 50);
        var line2 = editor.TextArea.TextView.GetOrConstructVisualLine(editor.Document.GetLineByNumber(2));
        Assert.NotNull(line2);

        window.Close();
    }
}
