using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Ghostman.Core.GraphQL;

namespace Ghostman.Desktop.Views;

/// <summary>Draws a wavy line under each problem in the editor's text (ADR 0094).</summary>
sealed class ProblemRenderer(CodeEditor editor) : IBackgroundRenderer
{
    public IReadOnlyList<GqlProblem> Problems { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Problems.Count == 0 || !textView.VisualLinesValid || editor.Document is not { } document) return;
        var pen = new Pen(editor.Colorizer.ResolveBrush("MissingVariableBrush") ?? Brushes.Red, 1);
        foreach (var p in Problems)
        {
            var start = Math.Clamp(p.Start, 0, document.TextLength);
            var end = Math.Clamp(p.Start + Math.Max(1, p.Length), start, document.TextLength);
            if (end == start && start > 0) start--;   // at the very end, such as a missing brace: under the last character
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, EndOffset = end }))
            {
                var wave = new StreamGeometry();
                using (var g = wave.Open())
                {
                    g.BeginFigure(new Point(r.Left, r.Bottom - 1), false);
                    var up = true;
                    for (var x = r.Left + 2; x < Math.Max(r.Right, r.Left + 5); x += 2, up = !up) g.LineTo(new Point(x, r.Bottom - (up ? 3 : 1)));
                }
                drawingContext.DrawGeometry(null, pen, wave);
            }
        }
    }
}
