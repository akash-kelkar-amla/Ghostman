using System.Windows;
using System.Windows.Data;
using Ghostman.ViewModels;
using Ghostman.Views;
using ICSharpCode.AvalonEdit;

namespace Ghostman.Mvvm;

/// <summary>
/// Provides attached properties for AvalonEdit TextEditor instances:
/// - Text: two-way data binding with caret preservation and change notifications.
/// - ColouredText: sets the syntax token model on the editor's SpanColorizer.
/// - HighlightSpan: marks a search span and scrolls it into view.
/// </summary>
public static class AvalonEditBehavior
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text",
            typeof(string),
            typeof(AvalonEditBehavior),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.Journal,
                OnTextChanged));

    public static readonly DependencyProperty ColouredTextProperty =
        DependencyProperty.RegisterAttached(
            "ColouredText",
            typeof(ColouredText),
            typeof(AvalonEditBehavior),
            new PropertyMetadata(null, OnColouredTextChanged));

    public static readonly DependencyProperty HighlightSpanProperty =
        DependencyProperty.RegisterAttached(
            "HighlightSpan",
            typeof(TextSpan?),
            typeof(AvalonEditBehavior),
            new PropertyMetadata(null, OnHighlightSpanChanged));

    static readonly DependencyProperty IsSubscribedProperty =
        DependencyProperty.RegisterAttached("IsSubscribed", typeof(bool), typeof(AvalonEditBehavior), new PropertyMetadata(false));

    static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(AvalonEditBehavior), new PropertyMetadata(false));

    // The object the editor's text last came from.
    static readonly DependencyProperty TextContextProperty =
        DependencyProperty.RegisterAttached("TextContext", typeof(object), typeof(AvalonEditBehavior), new PropertyMetadata(null));

    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);

    public static ColouredText? GetColouredText(DependencyObject d) => (ColouredText?)d.GetValue(ColouredTextProperty);
    public static void SetColouredText(DependencyObject d, ColouredText? value) => d.SetValue(ColouredTextProperty, value);

    public static TextSpan? GetHighlightSpan(DependencyObject d) => (TextSpan?)d.GetValue(HighlightSpanProperty);
    public static void SetHighlightSpan(DependencyObject d, TextSpan? value) => d.SetValue(HighlightSpanProperty, value);

    internal static void EnsureSubscribed(TextEditor editor)
    {
        if ((bool)editor.GetValue(IsSubscribedProperty)) return;
        editor.SetValue(IsSubscribedProperty, true);

        editor.TextChanged += (s, e) =>
        {
            if ((bool)editor.GetValue(IsUpdatingProperty)) return;
            editor.SetValue(IsUpdatingProperty, true);
            try
            {
                editor.SetCurrentValue(TextProperty, editor.Text);
            }
            finally
            {
                editor.SetValue(IsUpdatingProperty, false);
            }
        };
    }

    static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor) return;
        EnsureSubscribed(editor);

        // A change from the same request (Beautify) is one undoable edit (#52); text from another request (tab), or in a
        // read-only view, starts a fresh history, so Ctrl+Z never brings back another tab's text.
        // The binding's source is the object that owns the text (Editor.Body -> the tab's editor view model).
        var context = BindingOperations.GetBindingExpression(editor, TextProperty)?.ResolvedSource ?? editor.DataContext;
        var sameRequest = ReferenceEquals(editor.GetValue(TextContextProperty), context);
        editor.SetValue(TextContextProperty, context);

        if ((bool)editor.GetValue(IsUpdatingProperty)) return;

        var newText = (string?)e.NewValue ?? string.Empty;
        if (editor.Text == newText) return;

        editor.SetValue(IsUpdatingProperty, true);
        try
        {
            var caret = editor.CaretOffset;
            if (sameRequest && !editor.IsReadOnly)
                editor.Document.Replace(0, editor.Document.TextLength, newText);
            else
                editor.Text = newText;
            if (caret <= editor.Document.TextLength)
                editor.CaretOffset = caret;
        }
        finally
        {
            editor.SetValue(IsUpdatingProperty, false);
        }
    }

    static void OnColouredTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor) return;
        var coloured = e.NewValue as ColouredText;

        if (editor is CodeEditor codeEditor)
        {
            codeEditor.ColouredText = coloured;
        }
        else
        {
            var colorizer = editor.TextArea.TextView.LineTransformers.OfType<SpanColorizer>().FirstOrDefault();
            if (colorizer != null)
            {
                colorizer.ColouredText = coloured;
                editor.TextArea.TextView.Redraw();
            }
        }
    }

    static void OnHighlightSpanChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor) return;
        var span = e.NewValue as TextSpan?;

        if (editor is CodeEditor codeEditor)
        {
            codeEditor.HighlightSpan = span;
        }
        else
        {
            var colorizer = editor.TextArea.TextView.LineTransformers.OfType<SpanColorizer>().FirstOrDefault();
            if (colorizer != null)
            {
                colorizer.HighlightSpan = span;
                editor.TextArea.TextView.Redraw();
            }
        }

        if (span is { Length: > 0 } s && s.Start >= 0 && s.Start + s.Length <= editor.Document.TextLength)
        {
            var loc = editor.Document.GetLocation(s.Start);
            editor.ScrollTo(loc.Line, loc.Column);
        }
    }
}
