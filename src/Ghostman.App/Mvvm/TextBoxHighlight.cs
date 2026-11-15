using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ghostman.ViewModels;

namespace Ghostman.Mvvm;

/// <summary>
/// Lets a view model select a span in a TextBox and scroll to it, e.g. the current search match.
/// TextBox.SelectionStart is not bindable, so this attached property bridges it.
/// </summary>
public static class TextBoxHighlight
{
    public static readonly DependencyProperty SpanProperty =
        DependencyProperty.RegisterAttached("Span", typeof(TextSpan?), typeof(TextBoxHighlight), new PropertyMetadata(null, OnSpanChanged));

    static readonly DependencyProperty IsSubscribedProperty =
        DependencyProperty.RegisterAttached("IsSubscribed", typeof(bool), typeof(TextBoxHighlight), new PropertyMetadata(false));

    public static TextSpan? GetSpan(DependencyObject d) => (TextSpan?)d.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject d, TextSpan? value) => d.SetValue(SpanProperty, value);

    static void OnSpanChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.IsInactiveSelectionHighlightEnabled = true;   // keep the match visible while the search box has focus
        if (!(bool)box.GetValue(IsSubscribedProperty))
        {
            box.SetValue(IsSubscribedProperty, true);
            box.IsVisibleChanged += (_, _) =>
            {
                if (box.IsVisible)
                    box.Dispatcher.BeginInvoke(() => Apply(box, GetSpan(box)), DispatcherPriority.Loaded);
            };
        }
        // The Text binding may be updated after this one; apply once it has settled so the span lands on the new text.
        box.Dispatcher.BeginInvoke(() => Apply(box, GetSpan(box)), DispatcherPriority.Loaded);
    }

    static void Apply(TextBox box, TextSpan? span)
    {
        if (span is not { } s || s.Start < 0 || s.Length < 0 || s.Start + s.Length > box.Text.Length) { box.Select(0, 0); return; }
        box.Select(s.Start, s.Length);
        if (!box.IsVisible) return;
        var line = box.GetLineIndexFromCharacterIndex(s.Start);
        if (line >= 0 && line < box.LineCount)
            box.ScrollToLine(line);
    }
}
