using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class BracketHighlightRendererTests
{
    [AvaloniaFact]
    public void Bracket_highlight_matches_paired_braces()
    {
        var editor = new TextEditor { Text = "{ \"a\": [ 1, 2 ] }" };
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
    }

    [AvaloniaFact]
    public void Bracket_highlight_matches_paired_parentheses()
    {
        var editor = new TextEditor { Text = "function test(a, b) { return (a + b); }" };
        var renderer = new BracketHighlightRenderer(editor);

        // Caret right after '('
        editor.CaretOffset = editor.Text.IndexOf('(') + 1;
        renderer.Update();
        var (open, close) = renderer.MatchedBrackets;
        Assert.NotNull(open);
        Assert.NotNull(close);
        Assert.Equal(editor.Text.IndexOf('('), open.StartOffset);
        Assert.Equal(editor.Text.IndexOf(')'), close.StartOffset);
    }

    [AvaloniaFact]
    public void Bracket_highlight_clears_when_not_at_bracket()
    {
        var editor = new TextEditor { Text = "{ \"a\": 1 }" };
        var renderer = new BracketHighlightRenderer(editor);

        // Caret inside quotes, not at bracket
        editor.CaretOffset = 4;
        renderer.Update();
        var (open, close) = renderer.MatchedBrackets;
        Assert.Null(open);
        Assert.Null(close);
    }
}
