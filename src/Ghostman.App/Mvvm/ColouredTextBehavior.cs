using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Ghostman.Core.Http;
using Ghostman.ViewModels;

namespace Ghostman.Mvvm;

/// <summary>
/// Paints a <see cref="ColouredText"/> into a read-only RichTextBox and marks one span of it (the current search
/// match) with a background and scrolls to it. A TextBox cannot colour or mark parts of its text; a RichTextBox can.
/// The document is one paragraph of runs, a segment per token and per gap between tokens, so character offsets in
/// the text map straight onto segments. Moving the mark re-splits only the segments it touches, never the document.
/// </summary>
public static class ColouredTextBehavior
{
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.RegisterAttached("Source", typeof(ColouredText), typeof(ColouredTextBehavior), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty SpanProperty =
        DependencyProperty.RegisterAttached("Span", typeof(TextSpan?), typeof(ColouredTextBehavior), new PropertyMetadata(null, OnSpanChanged));

    static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(State), typeof(ColouredTextBehavior));

    public static ColouredText? GetSource(DependencyObject d) => (ColouredText?)d.GetValue(SourceProperty);
    public static void SetSource(DependencyObject d, ColouredText? value) => d.SetValue(SourceProperty, value);
    public static TextSpan? GetSpan(DependencyObject d) => (TextSpan?)d.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject d, TextSpan? value) => d.SetValue(SpanProperty, value);

    // Keys are the blue of property names, strings green, numbers orange, true/false/null purple, punctuation grey.
    static readonly Dictionary<JsonTokenKind, Brush> Brushes = new()
    {
        [JsonTokenKind.Key] = Frozen(0x1F, 0x5F, 0xBF),
        [JsonTokenKind.String] = Frozen(0x2A, 0x7F, 0x2A),
        [JsonTokenKind.Number] = Frozen(0xC2, 0x5E, 0x00),
        [JsonTokenKind.Literal] = Frozen(0x8A, 0x3F, 0xA8),
        [JsonTokenKind.Punctuation] = Frozen(0x6B, 0x6B, 0x6B),
    };

    static readonly Brush MatchBrush = Frozen(0xFF, 0xE0, 0x8A);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    // A stretch of the text with one colour, and the single Run that shows it (until a mark splits it).
    sealed class Segment(int start, string text, Brush? brush, Run run)
    {
        public int Start { get; } = start;
        public string Text { get; } = text;
        public Brush? Brush { get; } = brush;
        public Run Run { get; } = run;
        public int End => Start + Text.Length;
    }

    sealed class State(Paragraph paragraph, List<Segment> segments)
    {
        public Paragraph Paragraph { get; } = paragraph;
        public List<Segment> Segments { get; } = segments;
        public List<(Segment Segment, List<Run> Parts)> Marked { get; } = new();
    }

    static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox box) return;
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var segments = new List<Segment>();

        if (e.NewValue is ColouredText source)
        {
            void Add(int start, int end, Brush? brush)
            {
                if (end <= start) return;
                var text = source.Text[start..end];
                var run = new Run(text);
                if (brush != null) run.Foreground = brush;
                paragraph.Inlines.Add(run);
                segments.Add(new Segment(start, text, brush, run));
            }
            var at = 0;
            foreach (var token in source.Tokens)
            {
                Add(at, token.Start, null);                                        // whitespace between tokens
                Add(token.Start, token.Start + token.Length, Brushes[token.Kind]);
                at = token.Start + token.Length;
            }
            Add(at, source.Text.Length, null);
        }

        box.Document = new FlowDocument(paragraph) { PagePadding = new Thickness(2) };
        box.SetValue(StateProperty, new State(paragraph, segments));
        Reapply(box);                                                              // the text changed under any current span
    }

    static void OnSpanChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RichTextBox box) Reapply(box);
    }

    // The text binding and the span binding may update in either order; mark once both have settled.
    static void Reapply(RichTextBox box) =>
        box.Dispatcher.BeginInvoke(() => Apply(box, GetSpan(box)), DispatcherPriority.Loaded);

    static void Apply(RichTextBox box, TextSpan? span)
    {
        if (box.GetValue(StateProperty) is not State state) return;
        Unmark(state);
        if (span is not { Length: > 0 } s || state.Segments.Count == 0 || s.Start + s.Length > state.Segments[^1].End) return;

        Run? first = null;
        foreach (var segment in state.Segments)
        {
            if (segment.End <= s.Start) continue;
            if (segment.Start >= s.Start + s.Length) break;
            var parts = Mark(state, segment, s.Start, s.Start + s.Length, out var marked);
            first ??= marked;
            state.Marked.Add((segment, parts));
        }

        if (first == null) return;
        var rect = first.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        if (!rect.IsEmpty) box.ScrollToVerticalOffset(box.VerticalOffset + rect.Top - box.ViewportHeight / 3);
    }

    // Replaces the segment's run with up to three runs so that [from, to) of it carries the match background.
    static List<Run> Mark(State state, Segment segment, int from, int to, out Run marked)
    {
        var a = Math.Max(from, segment.Start) - segment.Start;
        var b = Math.Min(to, segment.End) - segment.Start;
        var parts = new List<Run>();
        marked = null!;
        foreach (var (text, isMatch) in new[] { (segment.Text[..a], false), (segment.Text[a..b], true), (segment.Text[b..], false) })
        {
            if (text.Length == 0) continue;
            var run = new Run(text);
            if (segment.Brush != null) run.Foreground = segment.Brush;
            if (isMatch) { run.Background = MatchBrush; marked = run; }
            state.Paragraph.Inlines.InsertBefore(segment.Run, run);
            parts.Add(run);
        }
        state.Paragraph.Inlines.Remove(segment.Run);
        return parts;
    }

    // Puts the original single runs back in place of the split ones.
    static void Unmark(State state)
    {
        foreach (var (segment, parts) in state.Marked)
        {
            state.Paragraph.Inlines.InsertBefore(parts[0], segment.Run);
            foreach (var part in parts) state.Paragraph.Inlines.Remove(part);
        }
        state.Marked.Clear();
    }
}
