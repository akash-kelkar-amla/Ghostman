using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Variables;
using Ghostman.Mvvm;
using Ghostman.ViewModels;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace Ghostman.Views;

/// <summary>
/// A full-featured AvalonEdit code editor configured for Ghostman.
/// Provides line numbers, code folding (JSON/XML), bracket highlighting, Ctrl+F search panel,
/// dynamic theme brush colorizing via SpanColorizer, and optional {{variable}} autocomplete.
/// </summary>
public class CodeEditor : TextEditor
{
    readonly SpanColorizer colorizer;
    readonly BracketHighlightRenderer bracketRenderer;
    readonly FoldingManager foldingManager;
    readonly JsonXmlFoldingStrategy foldingStrategy;
    readonly SearchPanel searchPanel;
    readonly ToolTip hoverTip = new() { Placement = PlacementMode.Mouse };
    CompletionWindow? variableCompletionWindow;
    string? hovered;
    object? normalTip;

    public static readonly DependencyProperty EnableVariableCompletionProperty =
        DependencyProperty.Register(
            nameof(EnableVariableCompletion),
            typeof(bool),
            typeof(CodeEditor),
            new PropertyMetadata(false));

    public bool EnableVariableCompletion
    {
        get => (bool)GetValue(EnableVariableCompletionProperty);
        set => SetValue(EnableVariableCompletionProperty, value);
    }

    public ToolTip HoverTip => hoverTip;

    // WPF's text formatter cuts a line every 9,600 characters; without wrapping AvalonEdit then stacks the pieces as
    // clipped rows (#57). A document with such a line is wrapped whatever the Word wrap setting says.
    const int FormatterLineLimit = 9600;
    bool hasLongLine;

    static CodeEditor() =>
        WordWrapProperty.OverrideMetadata(typeof(CodeEditor), new FrameworkPropertyMetadata(false, null,
            (d, value) => ((CodeEditor)d).hasLongLine || (bool)value));

    void CheckLongLines()
    {
        var longLine = Document.TextLength > FormatterLineLimit && Document.Lines.Any(l => l.Length > FormatterLineLimit);
        if (longLine == hasLongLine) return;
        hasLongLine = longLine;
        CoerceValue(WordWrapProperty);
    }

    public CodeEditor()
    {
        AvalonEditBehavior.EnsureSubscribed(this);
        ShowLineNumbers = true; // font, size and word wrap come from the style (Settings > Appearance > Editor)

        SetResourceReference(BackgroundProperty, "InputBackground");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(LineNumbersForegroundProperty, "MutedBrush");

        colorizer = new SpanColorizer(this);
        TextArea.TextView.LineTransformers.Add(colorizer);

        bracketRenderer = new BracketHighlightRenderer(this);
        TextArea.TextView.BackgroundRenderers.Add(bracketRenderer);

        foldingManager = FoldingManager.Install(TextArea);
        foldingStrategy = new JsonXmlFoldingStrategy();

        searchPanel = SearchPanel.Install(this);

        hoverTip.SetResourceReference(Control.BackgroundProperty, "InputBackground");
        hoverTip.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        hoverTip.SetResourceReference(Control.BorderBrushProperty, "BorderBrushX");
        hoverTip.BorderThickness = new Thickness(1);
        hoverTip.Padding = new Thickness(8, 5, 8, 5);

        Loaded += (_, _) =>
        {
            normalTip ??= ToolTip;
            TextArea.TextView.Redraw();
            UpdateFoldings();
        };

        TextChanged += (_, _) =>
        {
            hoverTip.IsOpen = false;
            CheckLongLines();
            UpdateFoldings();
        };

        TextArea.TextEntered += OnTextEntered;

        MouseMove += (_, e) =>
        {
            if (EnableVariableCompletion) UpdateHover(e.GetPosition(this));
        };

        MouseLeave += (_, _) =>
        {
            if (EnableVariableCompletion) ResetHover();
        };

        PreviewMouseDown += (_, _) => hoverTip.IsOpen = false;

        LostKeyboardFocus += (_, _) =>
        {
            variableCompletionWindow?.Close();
            hoverTip.IsOpen = false;
        };
    }

    public SpanColorizer Colorizer => colorizer;

    public ColouredText? ColouredText
    {
        get => colorizer.ColouredText;
        set
        {
            colorizer.ColouredText = value;
            TextArea.TextView.Redraw();
            UpdateFoldings();
        }
    }

    public TextSpan? HighlightSpan
    {
        get => colorizer.HighlightSpan;
        set
        {
            colorizer.HighlightSpan = value;
            TextArea.TextView.Redraw();
            if (value is { Length: > 0 } s && Document != null && s.Start >= 0 && s.Start + s.Length <= Document.TextLength)
            {
                var loc = Document.GetLocation(s.Start);
                ScrollTo(loc.Line, loc.Column);
            }
        }
    }

    public int CaretIndex
    {
        get => CaretOffset;
        set => CaretOffset = Math.Clamp(value, 0, Document?.TextLength ?? 0);
    }

    public void UpdateFoldings()
    {
        if (Document != null && Document.TextLength > 0)
        {
            try
            {
                foldingStrategy.UpdateFoldings(foldingManager, Document);
            }
            catch
            {
                // Ignore folding parse errors
            }
        }
    }

    void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (!EnableVariableCompletion) return;

        if (e.Text == "{" && CaretOffset >= 2 && Document.GetCharAt(CaretOffset - 2) == '{')
        {
            SuggestVariables();
        }
        else if (variableCompletionWindow != null)
        {
            SuggestVariables();
        }
    }

    public void SuggestVariables()
    {
        var completing = VariableScanner.Completing(Text, CaretOffset);
        if (completing == null)
        {
            variableCompletionWindow?.Close();
            return;
        }

        var source = VariableTextBox.GetSource(this);
        var names = source?.Names(completing.Value.Prefix) ?? [];
        if (names.Count == 0)
        {
            variableCompletionWindow?.Close();
            return;
        }

        if (variableCompletionWindow == null)
        {
            variableCompletionWindow = new CompletionWindow(TextArea);
            variableCompletionWindow.Closed += (_, _) => variableCompletionWindow = null;
        }

        var data = variableCompletionWindow.CompletionList.CompletionData;
        data.Clear();
        foreach (var name in names)
        {
            data.Add(new VariableCompletionData(name));
        }

        variableCompletionWindow.Show();
    }

    public string? VariableAt(int index)
    {
        if (index < 0 || Document == null || index >= Document.TextLength) return null;
        var text = Text;
        foreach (var t in VariableScanner.Find(text))
        {
            if (index >= t.Start && index < t.Start + t.Length)
                return VariableScanner.NameOf(text.Substring(t.Start, t.Length));
        }
        return null;
    }

    public string? VariableAtPoint(Point pos)
    {
        var textPos = TextArea.TextView.GetPosition(pos);
        if (textPos == null || Document == null) return null;
        int offset = Document.GetOffset(textPos.Value.Location);
        return VariableAt(offset);
    }

    public object? TipFor(string name)
    {
        if (VariableTextBox.GetSource(this) is not { } source) return normalTip;
        if (source.Lookup(name) is not var (value, scope)) return source.MissingMessage(name);
        var valueText = new TextBlock { Text = value, MaxWidth = 420, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        var scopeText = new TextBlock { Text = scope, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
        scopeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return new StackPanel { Children = { valueText, scopeText } };
    }

    public void UpdateHover(Point pos, FrameworkElement? tooltipTarget = null)
    {
        var target = tooltipTarget ?? this;
        var name = VariableAtPoint(pos);
        if (name == hovered && name != null) return;
        hovered = name;
        if (name == null)
        {
            ResetHover(target);
            return;
        }

        var card = TipFor(name);
        target.ToolTip = card;
        if (card != null)
        {
            hoverTip.PlacementTarget = target;
            hoverTip.Placement = PlacementMode.Mouse;
            hoverTip.Content = card;
            hoverTip.IsOpen = true;
        }
        else
        {
            hoverTip.IsOpen = false;
        }
    }

    public void ResetHover(FrameworkElement? tooltipTarget = null)
    {
        hovered = null;
        var target = tooltipTarget ?? this;
        target.ToolTip = target == this ? normalTip : null;
        hoverTip.IsOpen = false;
    }

    public Rect GetRectFromCharacterIndex(int index, bool trailing = false)
    {
        if (Document == null || index < 0 || index > Document.TextLength) return Rect.Empty;
        var loc = Document.GetLocation(index);
        var pos = new TextViewPosition(loc);
        var pTop = TextArea.TextView.GetVisualPosition(pos, VisualYPosition.LineTop);
        var pBottom = TextArea.TextView.GetVisualPosition(pos, VisualYPosition.LineBottom);
        return new Rect(pTop, new Size(8, Math.Max(16, pBottom.Y - pTop.Y)));
    }

    internal sealed class VariableCompletionData(string name) : ICompletionData
    {
        public ImageSource? Image => null;
        public string Text => name;
        public object Content => name;
        public object Description => "variable";
        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var (start, replacement, caret) = VariableScanner.Complete(textArea.Document.Text, textArea.Caret.Offset, name);
            textArea.Document.Replace(start, textArea.Caret.Offset - start, replacement);
            textArea.Caret.Offset = caret;
        }
    }
}
