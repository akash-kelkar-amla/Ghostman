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

    /// <summary>True for the coloured copy under an editable box: its lines must not wrap, so they stay level with the box's.</summary>
    public static readonly DependencyProperty NoWrapProperty =
        DependencyProperty.RegisterAttached("NoWrap", typeof(bool), typeof(ColouredTextBehavior), new PropertyMetadata(false));

    public static readonly DependencyProperty AssociatedTextBoxProperty =
        DependencyProperty.RegisterAttached("AssociatedTextBox", typeof(TextBox), typeof(ColouredTextBehavior));

    public static TextBox? GetAssociatedTextBox(DependencyObject d) => (TextBox?)d.GetValue(AssociatedTextBoxProperty);
    public static void SetAssociatedTextBox(DependencyObject d, TextBox? value) => d.SetValue(AssociatedTextBoxProperty, value);

    static readonly DependencyProperty BaseBottomPaddingProperty =
        DependencyProperty.RegisterAttached("BaseBottomPadding", typeof(double?), typeof(ColouredTextBehavior), new PropertyMetadata(null));

    static double GetBaseBottom(RichTextBox copy)
    {
        if (copy.GetValue(BaseBottomPaddingProperty) is double baseBottom)
            return baseBottom;

        var initial = copy.Padding.Bottom > 0 ? copy.Padding.Bottom : 4.0;
        copy.SetValue(BaseBottomPaddingProperty, initial);
        return initial;
    }

    /// <summary>Keeps the coloured copy under an editable box scrolled in step with it and compensates for horizontal scrollbars.</summary>
    public static void Follow(TextBox box, RichTextBox copy)
    {
        SetAssociatedTextBox(copy, box);

        void SyncOffsetsAndPadding()
        {
            if (copy.Document != null)
            {
                copy.Document.PagePadding = new Thickness(0);
                if (GetNoWrap(copy)) copy.Document.PageWidth = 100_000;
            }

            var hasHorizontalScroll = box.ViewportWidth > 0 && box.ExtentWidth > box.ViewportWidth;
            var baseBottom = GetBaseBottom(copy);
            var targetBottom = baseBottom + (hasHorizontalScroll ? SystemParameters.HorizontalScrollBarHeight : 0);
            if (Math.Abs(copy.Padding.Bottom - targetBottom) > 0.1)
            {
                copy.Padding = new Thickness(copy.Padding.Left, copy.Padding.Top, copy.Padding.Right, targetBottom);
            }

            copy.ScrollToHorizontalOffset(box.HorizontalOffset);
            copy.ScrollToVerticalOffset(box.VerticalOffset);
        }

        copy.Loaded += (_, _) => SyncOffsetsAndPadding();
        copy.IsVisibleChanged += (_, _) =>
        {
            if (copy.IsVisible)
            {
                SyncOffsetsAndPadding();
                copy.UpdateLayout();
                if (copy.Document != null) copy.Document.PagePadding = new Thickness(0);
            }
        };

        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            var hasHorizontalScroll = (e.OriginalSource is ScrollViewer sv && sv.ComputedHorizontalScrollBarVisibility == Visibility.Visible)
                || (e.ViewportWidth > 0 && e.ExtentWidth > e.ViewportWidth);

            var baseBottom = GetBaseBottom(copy);
            var targetBottom = baseBottom + (hasHorizontalScroll ? SystemParameters.HorizontalScrollBarHeight : 0);
            if (Math.Abs(copy.Padding.Bottom - targetBottom) > 0.1)
            {
                copy.Padding = new Thickness(copy.Padding.Left, copy.Padding.Top, copy.Padding.Right, targetBottom);
            }

            copy.ScrollToHorizontalOffset(e.HorizontalOffset);
            copy.ScrollToVerticalOffset(e.VerticalOffset);
        }));
    }

    public static bool GetNoWrap(DependencyObject d) => (bool)d.GetValue(NoWrapProperty);
    public static void SetNoWrap(DependencyObject d, bool value) => d.SetValue(NoWrapProperty, value);

    static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(State), typeof(ColouredTextBehavior));

    public static ColouredText? GetSource(DependencyObject d) => (ColouredText?)d.GetValue(SourceProperty);
    public static void SetSource(DependencyObject d, ColouredText? value) => d.SetValue(SourceProperty, value);
    public static TextSpan? GetSpan(DependencyObject d) => (TextSpan?)d.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject d, TextSpan? value) => d.SetValue(SpanProperty, value);

    // Colours come from the theme palette by resource key, so runs restyle when the theme changes.
    static readonly Dictionary<JsonTokenKind, string> Brushes = new()
    {
        [JsonTokenKind.Key] = "JsonKeyBrush",
        [JsonTokenKind.String] = "JsonStringBrush",
        [JsonTokenKind.Number] = "JsonNumberBrush",
        [JsonTokenKind.Literal] = "JsonLiteralBrush",
        [JsonTokenKind.Punctuation] = "JsonPunctuationBrush",
        [JsonTokenKind.Variable] = "VariableBrush",
        [JsonTokenKind.MissingVariable] = "MissingVariableBrush",
    };

    static void Colour(Run run, string? brushKey)
    {
        if (brushKey != null) run.SetResourceReference(TextElement.ForegroundProperty, brushKey);
    }

    // A stretch of the text with one colour, and the single Run that shows it (until a mark splits it).
    sealed class Segment(int start, string text, string? brush, Run run)
    {
        public int Start { get; } = start;
        public string Text { get; } = text;
        public string? Brush { get; } = brush;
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
        if (d is not RichTextBox copy) return;

        var associated = GetAssociatedTextBox(copy);
        var hOffset = associated?.HorizontalOffset ?? copy.HorizontalOffset;
        var vOffset = associated?.VerticalOffset ?? copy.VerticalOffset;

        if (associated != null)
        {
            var hasHorizontalScroll = associated.ViewportWidth > 0 && associated.ExtentWidth > associated.ViewportWidth;
            var baseBottom = GetBaseBottom(copy);
            var targetBottom = baseBottom + (hasHorizontalScroll ? SystemParameters.HorizontalScrollBarHeight : 0);
            if (Math.Abs(copy.Padding.Bottom - targetBottom) > 0.1)
            {
                copy.Padding = new Thickness(copy.Padding.Left, copy.Padding.Top, copy.Padding.Right, targetBottom);
            }
        }

        var paragraph = new Paragraph
        {
            Margin = new Thickness(0),
            LineHeight = 18,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        var segments = new List<Segment>();

        if (e.NewValue is ColouredText source)
        {
            void Add(int start, int end, string? brush)
            {
                if (end <= start) return;
                var text = source.Text[start..end];
                var run = new Run(text);
                Colour(run, brush);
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

        copy.Document = new FlowDocument(paragraph);
        copy.Document.PagePadding = new Thickness(0);
        if (GetNoWrap(copy)) copy.Document.PageWidth = 100_000;
        copy.SetValue(StateProperty, new State(paragraph, segments));

        copy.ScrollToHorizontalOffset(hOffset);
        copy.ScrollToVerticalOffset(vOffset);
        copy.UpdateLayout();
        copy.Document.PagePadding = new Thickness(0);
        copy.ScrollToHorizontalOffset(hOffset);
        copy.ScrollToVerticalOffset(vOffset);

        Reapply(copy);                                                              // the text changed under any current span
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
            Colour(run, segment.Brush);
            if (isMatch) { run.SetResourceReference(TextElement.BackgroundProperty, "MatchBrush"); marked = run; }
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
