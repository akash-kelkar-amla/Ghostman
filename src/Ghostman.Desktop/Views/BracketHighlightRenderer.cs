using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Renders subtle highlight rectangles behind matching bracket pairs (), {}, [] around the caret in AvaloniaEdit.
/// </summary>
public class BracketHighlightRenderer : IBackgroundRenderer
{
    readonly TextEditor editor;
    TextSegment? openBracket;
    TextSegment? closeBracket;

    public BracketHighlightRenderer(TextEditor editor)
    {
        this.editor = editor;
        editor.TextArea.Caret.PositionChanged += (_, _) => Update();
        editor.TextChanged += (_, _) => Update();
    }

    public KnownLayer Layer => KnownLayer.Selection;

    public (TextSegment? Open, TextSegment? Close) MatchedBrackets => (openBracket, closeBracket);

    public void Update()
    {
        openBracket = null;
        closeBracket = null;

        var doc = editor.Document;
        if (doc != null && doc.TextLength > 0)
        {
            var offset = editor.CaretOffset;
            if (offset > 0 && IsBracket(doc.GetCharAt(offset - 1)))
            {
                FindMatching(doc, offset - 1);
            }
            else if (offset < doc.TextLength && IsBracket(doc.GetCharAt(offset)))
            {
                FindMatching(doc, offset);
            }
        }

        editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    static bool IsBracket(char c) => c is '(' or ')' or '{' or '}' or '[' or ']';

    void FindMatching(TextDocument doc, int offset)
    {
        var ch = doc.GetCharAt(offset);
        char open, close;
        int dir;
        if (ch is '(' or '{' or '[')
        {
            open = ch;
            close = ch == '(' ? ')' : ch == '{' ? '}' : ']';
            dir = 1;
        }
        else
        {
            close = ch;
            open = ch == ')' ? '(' : ch == '}' ? '{' : '[';
            dir = -1;
        }

        int depth = 0;
        int maxScan = Math.Min(50000, dir > 0 ? doc.TextLength - offset : offset);
        for (int i = offset + dir, count = 0; count < maxScan && i >= 0 && i < doc.TextLength; i += dir, count++)
        {
            var c = doc.GetCharAt(i);
            if (c == open)
            {
                if (dir > 0) depth++;
                else if (depth == 0)
                {
                    openBracket = new TextSegment { StartOffset = i, Length = 1 };
                    closeBracket = new TextSegment { StartOffset = offset, Length = 1 };
                    return;
                }
                else depth--;
            }
            else if (c == close)
            {
                if (dir < 0) depth++;
                else if (depth == 0)
                {
                    openBracket = new TextSegment { StartOffset = offset, Length = 1 };
                    closeBracket = new TextSegment { StartOffset = i, Length = 1 };
                    return;
                }
                else depth--;
            }
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (openBracket == null || closeBracket == null || !textView.VisualLinesValid) return;

        var theme = editor.ActualThemeVariant ?? Application.Current?.ActualThemeVariant ?? ThemeVariant.Default;
        IBrush? brush = null;
        if (editor.TryFindResource("MatchBrush", theme, out var res) && res is IBrush b)
            brush = b;
        else if (Application.Current != null && Application.Current.TryFindResource("MatchBrush", theme, out var appRes) && appRes is IBrush ab)
            brush = ab;
        brush ??= Brushes.Yellow;

        IBrush? borderBrush = null;
        if (editor.TryFindResource("BorderBrushX", theme, out var bRes) && bRes is IBrush bb)
            borderBrush = bb;
        else if (Application.Current != null && Application.Current.TryFindResource("BorderBrushX", theme, out var appBRes) && appBRes is IBrush abb)
            borderBrush = abb;
        borderBrush ??= Brushes.Gray;

        var pen = new Pen(borderBrush, 1.0);

        foreach (var seg in new[] { openBracket, closeBracket })
        {
            var builder = new BackgroundGeometryBuilder
            {
                CornerRadius = 1,
                AlignToWholePixels = true,
                BorderThickness = 1
            };
            try
            {
                builder.AddSegment(textView, seg);
                var geometry = builder.CreateGeometry();
                if (geometry != null)
                {
                    drawingContext.DrawGeometry(brush, pen, geometry);
                }
            }
            catch (VisualLinesInvalidException)
            {
                // Visual lines were invalidated during layout
            }
        }
    }
}
