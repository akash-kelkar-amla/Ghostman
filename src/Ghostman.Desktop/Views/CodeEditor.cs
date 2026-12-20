using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Ghostman.Core.Scripting;
using Ghostman.Core.Variables;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A full-featured AvaloniaEdit code editor configured for Ghostman.
/// Provides line numbers, code folding (JSON/XML), bracket highlighting, Ctrl+F search panel,
/// dynamic theme brush colorizing via SpanColorizer, two-way text binding, and optional {{variable}} autocomplete.
/// </summary>
public class CodeEditor : TextEditor
{
    readonly SpanColorizer colorizer;
    readonly BracketHighlightRenderer bracketRenderer;
    readonly FoldingManager foldingManager;
    readonly JsonXmlFoldingStrategy foldingStrategy;
    readonly SearchPanel searchPanel;
    CompletionWindow? variableCompletionWindow;
    CompletionWindow? scriptCompletionWindow;

    /// <summary>The variable names offered now; empty when no list is open (for tests).</summary>
    internal string[] OfferedVariables => variableCompletionWindow?.CompletionList.CompletionData.Select(d => d.Text).ToArray() ?? [];
    /// <summary>The script suggestions offered now; empty when no list is open (for tests).</summary>
    internal string[] OfferedScriptSuggestions => scriptCompletionWindow?.CompletionList.CompletionData.Select(d => d.Text).ToArray() ?? [];
    string? hovered;
    bool updatingText;
    object? textContext; // the DataContext the text last came from

    public static readonly StyledProperty<bool> EnableVariableCompletionProperty =
        AvaloniaProperty.Register<CodeEditor, bool>(nameof(EnableVariableCompletion), false);

    public bool EnableVariableCompletion
    {
        get => GetValue(EnableVariableCompletionProperty);
        set => SetValue(EnableVariableCompletionProperty, value);
    }

    public static readonly StyledProperty<bool> EnableScriptCompletionProperty =
        AvaloniaProperty.Register<CodeEditor, bool>(nameof(EnableScriptCompletion), false);

    public bool EnableScriptCompletion
    {
        get => GetValue(EnableScriptCompletionProperty);
        set => SetValue(EnableScriptCompletionProperty, value);
    }

    public static readonly StyledProperty<string?> TextBindingProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(TextBinding), defaultBindingMode: BindingMode.TwoWay);

    public string? TextBinding
    {
        get => GetValue(TextBindingProperty);
        set => SetValue(TextBindingProperty, value);
    }

    public static readonly StyledProperty<ColouredText?> ColouredTextProperty =
        AvaloniaProperty.Register<CodeEditor, ColouredText?>(nameof(ColouredText));

    public ColouredText? ColouredText
    {
        get => GetValue(ColouredTextProperty);
        set => SetValue(ColouredTextProperty, value);
    }

    public static readonly StyledProperty<TextSpan?> HighlightSpanProperty =
        AvaloniaProperty.Register<CodeEditor, TextSpan?>(nameof(HighlightSpan));

    public TextSpan? HighlightSpan
    {
        get => GetValue(HighlightSpanProperty);
        set => SetValue(HighlightSpanProperty, value);
    }

    public SpanColorizer Colorizer => colorizer;

    public int CaretIndex
    {
        get => CaretOffset;
        set => CaretOffset = Math.Clamp(value, 0, Document?.TextLength ?? 0);
    }

    public CodeEditor()
    {
        ShowLineNumbers = true;

        colorizer = new SpanColorizer(this);
        TextArea.TextView.LineTransformers.Add(colorizer);

        bracketRenderer = new BracketHighlightRenderer(this);
        TextArea.TextView.BackgroundRenderers.Add(bracketRenderer);

        foldingManager = FoldingManager.Install(TextArea);
        foldingStrategy = new JsonXmlFoldingStrategy();

        searchPanel = SearchPanel.Install(this);

        AttachedToVisualTree += (_, _) =>
        {
            ApplyThemeResources();
            TextArea.TextView.Redraw();
            UpdateFoldings();
        };

        TextChanged += (_, _) =>
        {
            if (!updatingText)
            {
                updatingText = true;
                try
                {
                    SetCurrentValue(TextBindingProperty, Text);
                }
                finally
                {
                    updatingText = false;
                }
            }
            UpdateFoldings();
        };

        TextArea.TextEntered += OnTextEntered;
        TextArea.KeyDown += (_, e) =>
        {
            if (EnableScriptCompletion && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
            {
                SuggestScripts(invoked: true);
                e.Handled = true;
            }
        };

        TextArea.PointerMoved += (_, e) =>
        {
            if (EnableVariableCompletion)
                UpdateHover(e.GetPosition(TextArea.TextView));
        };

        TextArea.PointerExited += (_, _) =>
        {
            if (EnableVariableCompletion)
                ResetHover();
        };

        LostFocus += (_, _) =>
        {
            variableCompletionWindow?.Close();
            scriptCompletionWindow?.Close();
            ResetHover();
        };
    }

    // Without this a subclass finds no TextEditor style, so it has no template and draws nothing.
    protected override Type StyleKeyOverride => typeof(TextEditor);

    // AvaloniaEdit has no automation peer: without this the editor is invisible to screen readers (#185).
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer()
    {
        var peer = new CodeEditorAutomationPeer(this);
        TextChanged += (_, _) => peer.RaiseTextChanged(null, Text);
        return peer;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            ApplyThemeResources();
            TextArea.TextView.Redraw(); // the colorizer resolves brushes per theme while drawing
        }
        else if (change.Property == TextBindingProperty)
        {
            // A change from the same request (Beautify) is one undoable edit (#52); text from another request (tab), or
            // in a read-only view, starts a fresh history, so Ctrl+Z never brings back another tab's text.
            var sameRequest = ReferenceEquals(textContext, DataContext);
            textContext = DataContext;
            if (!updatingText)
            {
                updatingText = true;
                try
                {
                    var newText = change.GetNewValue<string?>() ?? string.Empty;
                    if (IsReadOnly) (newText, lineBreaks) = BreakLongLines(newText);
                    if (Text != newText)
                    {
                        var caret = CaretOffset;
                        if (sameRequest && !IsReadOnly && Document != null)
                            Document.Replace(0, Document.TextLength, newText);
                        else
                            Text = newText;
                        if (caret <= (Document?.TextLength ?? 0))
                            CaretOffset = caret;
                        colorizer.ColouredText = lineBreaks.Length == 0 ? ColouredText : null;
                    }
                }
                finally
                {
                    updatingText = false;
                }
            }
        }
        else if (change.Property == ColouredTextProperty)
        {
            colorizer.ColouredText = lineBreaks.Length == 0 ? ColouredText : null; // its offsets are the unbroken text's
            TextArea.TextView.Redraw();
            UpdateFoldings();
        }
        else if (change.Property == HighlightSpanProperty)
        {
            var span = HighlightSpan is { } h && lineBreaks.Length > 0
                ? new TextSpan(ToShown(h.Start), h.Length == 0 ? 0 : ToShown(h.Start + h.Length - 1) + 1 - ToShown(h.Start))
                : HighlightSpan;
            colorizer.HighlightSpan = span;
            TextArea.TextView.Redraw();
            if (span is { Length: > 0 } s && Document != null && s.Start >= 0 && s.Start + s.Length <= Document.TextLength)
            {
                var loc = Document.GetLocation(s.Start);
                ScrollTo(loc.Line, loc.Column);
            }
        }
    }

    // AvaloniaEdit lays out a whole line at once, so one 5 MB line (minified JSON in Raw view) froze the window for
    // seconds (#213). A read-only view shows such lines in rows of LongLine characters; the bound text stays whole.
    const int LongLine = 10_000;
    int[] lineBreaks = [];   // offsets in the bound text before which a display-only line break was inserted

    static (string Shown, int[] Breaks) BreakLongLines(string text)
    {
        if (text.Length <= LongLine) return (text, []);
        List<int>? breaks = null;
        var lineStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\n') continue;
            for (var at = lineStart + LongLine; at < i; at += LongLine) (breaks ??= []).Add(at);
            lineStart = i + 1;
        }
        if (breaks == null) return (text, []);
        var sb = new System.Text.StringBuilder(text.Length + breaks.Count);
        var from = 0;
        foreach (var at in breaks) { sb.Append(text, from, at - from).Append('\n'); from = at; }
        sb.Append(text, from, text.Length - from);
        return (sb.ToString(), breaks.ToArray());
    }

    // An offset in the bound text as an offset in the shown text.
    int ToShown(int offset)
    {
        var i = Array.BinarySearch(lineBreaks, offset);
        return offset + (i >= 0 ? i + 1 : ~i);
    }

    void ApplyThemeResources()
    {
        // Theme-aware lookup: the brushes live in the app's Light / Dark theme dictionaries.
        var bg = colorizer.ResolveBrush("InputBackground");
        var muted = colorizer.ResolveBrush("MutedBrush");
        if (bg != null) Background = bg;
        if (colorizer.ResolveBrush("TextBrush") is { } fg) Foreground = fg;
        if (muted != null) LineNumbersForeground = muted;
        // Fold markers default to a white box with a grey outline whatever the theme, glaring on dark palettes.
        // They are inherited properties, so setting them on the text area reaches its folding margin.
        if (colorizer.ResolveBrush("DisabledTextBrush") is { } marker) TextArea.SetValue(FoldingMargin.FoldingMarkerBrushProperty, marker);
        if (bg != null) TextArea.SetValue(FoldingMargin.FoldingMarkerBackgroundBrushProperty, bg);
        if (muted != null) TextArea.SetValue(FoldingMargin.SelectedFoldingMarkerBrushProperty, muted);
        if (colorizer.ResolveBrush("HoverBrush") is { } hover) TextArea.SetValue(FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty, hover);
    }

    public void UpdateFoldings()
    {
        if (Document != null && Document.TextLength > 0 && Document.TextLength <= 200_000)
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

    void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        // Every character: "{{" may offer nothing yet (no environment) and "{{$" the dynamic names (QA-069).
        if (EnableVariableCompletion) SuggestVariables();
        if (EnableScriptCompletion && variableCompletionWindow == null) SuggestScripts(invoked: false);
    }

    public void SuggestScripts(bool invoked = false)
    {
        var result = ScriptCompletion.Suggest(
            Text ?? "",
            CaretOffset,
            _ => VariableTextBox.GetSource(this)?.Names("") ?? [],
            invoked);

        if (result == null || result.Items.Count == 0)
        {
            scriptCompletionWindow?.Close();
            return;
        }

        if (scriptCompletionWindow == null)
        {
            scriptCompletionWindow = new CompletionWindow(TextArea);
            scriptCompletionWindow.Closed += (_, _) => scriptCompletionWindow = null;
        }
        scriptCompletionWindow.StartOffset = result.Start;

        var data = scriptCompletionWindow.CompletionList.CompletionData;
        data.Clear();
        foreach (var item in result.Items)
            data.Add(new ScriptCompletionData(item, result.Start));

        scriptCompletionWindow.Show();
    }

    public void SuggestVariables()
    {
        // A name never spans lines: only the caret's line up to the caret is read, so a large body costs nothing.
        (int Start, string Prefix)? completing = null;
        if (Document != null)
        {
            var lineStart = Document.GetLineByOffset(CaretOffset).Offset;
            if (VariableScanner.Completing(Document.GetText(lineStart, CaretOffset - lineStart), CaretOffset - lineStart) is var (start, prefix))
                completing = (lineStart + start, prefix);
        }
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
        variableCompletionWindow.StartOffset = completing.Value.Start;   // its filter reads the name typed so far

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
        if (VariableTextBox.GetSource(this) is not { } source) return null;
        if (source.Lookup(name) is not var (value, scope)) return source.MissingMessage(name);
        var valueText = new TextBlock
        {
            Text = value,
            MaxWidth = 420,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        var scopeText = new TextBlock
        {
            Text = scope,
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0)
        };
        if (colorizer.ResolveBrush("MutedBrush") is { } muted)
            scopeText.Foreground = muted;

        return new StackPanel { Children = { valueText, scopeText } };
    }

    public void UpdateHover(Point pos)
    {
        var name = VariableAtPoint(pos);
        if (name == hovered && name != null) return;
        hovered = name;
        if (name == null)
        {
            ResetHover();
            return;
        }

        var card = TipFor(name);
        ToolTip.SetTip(this, card);
        ToolTip.SetIsOpen(this, card != null);
    }

    public void ResetHover()
    {
        hovered = null;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
    }

    public Rect GetRectFromCharacterIndex(int index)
    {
        if (Document == null || index < 0 || index > Document.TextLength) return default;
        var loc = Document.GetLocation(index);
        var pos = new TextViewPosition(loc);
        var pTop = TextArea.TextView.GetVisualPosition(pos, VisualYPosition.LineTop);
        var pBottom = TextArea.TextView.GetVisualPosition(pos, VisualYPosition.LineBottom);
        return new Rect(pTop, new Size(8, Math.Max(16, pBottom.Y - pTop.Y)));
    }

    internal sealed class VariableCompletionData(string name) : ICompletionData
    {
        public IImage? Image => null;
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

    internal sealed class ScriptCompletionData(ScriptSuggestion suggestion, int startOffset) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => suggestion.Text;
        public object Content => suggestion.Text;
        public object Description => suggestion.Detail;
        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var length = Math.Max(0, textArea.Caret.Offset - startOffset);
            textArea.Document.Replace(startOffset, length, suggestion.Text);
            textArea.Caret.Offset = startOffset + suggestion.Text.Length;
        }
    }
}
