using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A TextBox that knows {{variables}}: it offers the active environment's variable names while one is being typed
/// (a popup under the caret; Up/Down, Enter or Tab, Esc, or a click), and paints the text in an overlay TextBlock
/// in colour, known variables in the theme's variable colour and unknown ones in red, while the box's own text is transparent.
/// </summary>
public class VariableTextBox : TextBox
{
    public static readonly AttachedProperty<VariablesViewModel?> SourceProperty =
        AvaloniaProperty.RegisterAttached<VariableTextBox, Control, VariablesViewModel?>("Source", null, inherits: true);

    public static VariablesViewModel? GetSource(Control control) => control.GetValue(SourceProperty);
    public static void SetSource(Control control, VariablesViewModel? value) => control.SetValue(SourceProperty, value);

    public static readonly AttachedProperty<Func<string, IReadOnlyList<string>>?> HeaderNamesProperty =
        AvaloniaProperty.RegisterAttached<VariableTextBox, Control, Func<string, IReadOnlyList<string>>?>("HeaderNames", null, inherits: true);

    public static Func<string, IReadOnlyList<string>>? GetHeaderNames(Control control) => control.GetValue(HeaderNamesProperty);
    public static void SetHeaderNames(Control control, Func<string, IReadOnlyList<string>>? value) => control.SetValue(HeaderNamesProperty, value);

    public static readonly StyledProperty<IEnumerable<KeyValue>?> PathVariablesProperty =
        AvaloniaProperty.Register<VariableTextBox, IEnumerable<KeyValue>?>(nameof(PathVariables));

    public IEnumerable<KeyValue>? PathVariables
    {
        get => GetValue(PathVariablesProperty);
        set => SetValue(PathVariablesProperty, value);
    }

    public bool OffersHeaderNames { get; set; }

    /// <summary>Optional handler to import a pasted curl command into the request (ADR 0060).</summary>
    public Func<string, bool>? ImportCurl { get; set; }

    bool offeringHeaders;
    bool committing;
    readonly Popup popup = new();
    readonly ListBox list = new();
    TextBlock? overlay;
    TextPresenter? presenter;
    VariablesViewModel? watched;
    string? hovered;

    public TextBlock? Overlay => overlay;
    internal ListBox Suggestions => list;
    internal bool SuggestionsOpen => popup.IsOpen;

    // Without this a subclass finds no TextBox style, so it has no template and draws nothing.
    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            ApplyThemeBrushes();
            Paint(); // runs carry brushes resolved for one theme
        }
    }

    static VariableTextBox()
    {
        SourceProperty.Changed.AddClassHandler<VariableTextBox>((box, _) => box.Watch());
        PathVariablesProperty.Changed.AddClassHandler<VariableTextBox>((box, _) => box.Paint());
        TextProperty.Changed.AddClassHandler<VariableTextBox>((box, _) =>
        {
            if (box.ImportCurl != null && box.Text is { Length: > 5 } txt &&
                (txt.StartsWith("curl ", StringComparison.OrdinalIgnoreCase) || txt.StartsWith("curl.exe ", StringComparison.OrdinalIgnoreCase)))
            {
                if (box.ImportCurl(txt)) return;
            }
            box.Paint();
            // The text changes before the caret moves past what was typed: suggest from where the caret ends up (QA-069).
            Avalonia.Threading.Dispatcher.UIThread.Post(box.Suggest);
        });
    }

    public VariableTextBox()
    {
        var frame = new Border
        {
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Child = list
        };
        list.MaxHeight = 160;
        list.MinWidth = 140;
        list.Focusable = false;

        popup.Child = frame;
        // A popup outside the logical tree gets no styles (an empty, unthemed list) and no theme resources.
        LogicalChildren.Add(popup);
        popup.PlacementTarget = this;
        popup.Placement = PlacementMode.BottomEdgeAlignedLeft; // under the box, from its left edge
        popup.IsLightDismissEnabled = true;

        list.PointerPressed += (_, e) =>
        {
            if (list.SelectedItem is string name)
            {
                Commit(name);
                e.Handled = true;
            }
        };

        AttachedToVisualTree += (_, _) =>
        {
            ApplyThemeBrushes();
            Watch();
        };

        DetachedFromVisualTree += (_, _) =>
        {
            popup.IsOpen = false;
            Watch();
        };

        PointerMoved += (_, e) => UpdateHover(e.GetPosition(this));
        PointerExited += (_, _) => ResetHover();
        LostFocus += (_, _) =>
        {
            popup.IsOpen = false;
            ResetHover();
        };
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        presenter = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
        if (presenter != null)
        {
            presenter.Foreground = Brushes.Transparent;
            if (presenter.Parent is Panel panel)
            {
                if (overlay != null && panel.Children.Contains(overlay))
                    panel.Children.Remove(overlay);

                overlay = new TextBlock
                {
                    IsHitTestVisible = false,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    FontWeight = FontWeight,
                    FontStyle = FontStyle,
                };

                panel.Children.Insert(0, overlay);
            }
        }

        Paint();
    }

    void ApplyThemeBrushes()
    {
        // The box's own text is transparent (the overlay paints it), so selected text needs a brush of its own.
        if (ResolveBrush("SelectionBrush") is { } selection) SelectionBrush = selection;
        if (ResolveBrush("SelectionTextBrush") is { } selectedText) SelectionForegroundBrush = selectedText;

        if (popup.Child is Border frame)
        {
            if (ResolveBrush("InputBackground") is { } bg) frame.Background = bg;
            if (ResolveBrush("BorderBrushX") is { } border) frame.BorderBrush = border;
        }
    }

    void Watch()
    {
        if (watched != null) watched.VariablesChanged -= Paint;
        watched = VisualRoot != null ? GetSource(this) : null;
        if (watched != null) watched.VariablesChanged += Paint;
        Paint();
    }

    public void Paint()
    {
        hovered = null;
        if (overlay == null || Text == null) return;

        overlay.Inlines?.Clear();
        if (overlay.Inlines == null)
            overlay.Inlines = new InlineCollection();

        var text = Text;
        var source = GetSource(this);
        var at = 0;

        void Add(int to, string? brushKey)
        {
            if (to <= at || to > text.Length) return;
            var run = new Run(text[at..to]);
            if (brushKey != null && ResolveBrush(brushKey) is { } brush)
                run.Foreground = brush;
            else if (ResolveBrush("TextBrush") is { } defaultBrush)
                run.Foreground = defaultBrush;

            overlay.Inlines.Add(run);
            at = to;
        }

        var tokens = VariableScanner.Flag(VariableScanner.Find(text), text, name => source?.IsKnown(name) ?? true)
            .Concat(PathVariables is { } rows ? Core.Http.PathVariables.Tokens(text, rows) : [])
            .OrderBy(t => t.Start);

        foreach (var token in tokens)
        {
            if (token.Start < at) continue;
            Add(token.Start, null);
            Add(token.Start + token.Length, token.Kind == JsonTokenKind.MissingVariable ? "MissingVariableBrush" : "VariableBrush");
        }

        Add(text.Length, null);
    }

    public IBrush? ResolveBrush(string key)
    {
        var theme = ActualThemeVariant ?? Application.Current?.ActualThemeVariant ?? ThemeVariant.Default;
        if (this.TryFindResource(key, theme, out var res) && res is IBrush b)
            return b;
        if (Application.Current != null && Application.Current.TryFindResource(key, theme, out var appRes) && appRes is IBrush ab)
            return ab;
        return null;
    }

    public string? VariableAt(int index)
    {
        if (string.IsNullOrEmpty(Text) || index < 0 || index >= Text.Length) return null;
        foreach (var t in VariableScanner.Find(Text))
        {
            if (index >= t.Start && index < t.Start + t.Length)
                return VariableScanner.NameOf(Text.Substring(t.Start, t.Length));
        }
        return null;
    }

    public string? VariableAtPoint(Point pos)
    {
        if (presenter?.TextLayout == null || string.IsNullOrEmpty(Text)) return null;
        var presenterPos = this.TranslatePoint(pos, presenter) ?? pos;
        var hit = presenter.TextLayout.HitTestPoint(presenterPos);
        return VariableAt(hit.TextPosition);
    }

    public string? MissingAt(int index) =>
        GetSource(this) is { } source && VariableAt(index) is { } name && !source.IsKnown(name) ? source.MissingMessage(name) : null;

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

    public object? TipFor(string name)
    {
        if (GetSource(this) is not { } source) return null;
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
        if (ResolveBrush("MutedBrush") is { } muted)
            scopeText.Foreground = muted;

        return new StackPanel { Children = { valueText, scopeText } };
    }

    public Rect GetRectFromCharacterIndex(int index)
    {
        if (presenter?.TextLayout == null || string.IsNullOrEmpty(Text) || index < 0)
            return new Rect(0, Bounds.Height, 0, 0);

        var rect = presenter.TextLayout.HitTestTextPosition(Math.Clamp(index, 0, Text.Length));
        var p = presenter.TranslatePoint(rect.Position, this) ?? rect.Position;
        return new Rect(p, rect.Size);
    }

    public void Suggest()
    {
        if (committing || !IsFocused || string.IsNullOrEmpty(Text))
        {
            popup.IsOpen = false;
            return;
        }

        var variable = VariableScanner.Completing(Text, CaretIndex);
        offeringHeaders = variable == null && OffersHeaderNames && GetHeaderNames(this) != null;
        var names = offeringHeaders ? GetHeaderNames(this)!(Text)
            : GetSource(this) is { } source && variable is var (_, prefix) ? source.Names(prefix) : [];

        if (names.Count == 0)
        {
            popup.IsOpen = false;
            return;
        }

        list.ItemsSource = names;
        list.SelectedIndex = 0;
        popup.HorizontalOffset = GetRectFromCharacterIndex(CaretIndex).X; // then moved right to the caret
        popup.IsOpen = true;
    }

    public void Commit(string name)
    {
        popup.IsOpen = false;
        var text = Text ?? string.Empty;
        var (start, replacement, caret) = offeringHeaders
            ? (0, name, name.Length)
            : VariableScanner.Complete(text, CaretIndex, name);

        var before = text[..start];
        var after = text[CaretIndex..];
        committing = true; // the text changes before the caret moves: no suggestion from the stale caret
        try { Text = before + replacement + after; }
        finally { committing = false; }
        CaretIndex = caret;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        if (popup.IsOpen)
        {
            var count = (list.ItemsSource as IReadOnlyList<string>)?.Count ?? list.ItemCount;
            switch (e.Key)
            {
                case Key.Down:
                    list.SelectedIndex = Math.Min(list.SelectedIndex + 1, count - 1);
                    e.Handled = true;
                    return;
                case Key.Up:
                    list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0);
                    e.Handled = true;
                    return;
                case Key.Enter or Key.Tab:
                    if (list.SelectedItem is string selected)
                    {
                        Commit(selected);
                        e.Handled = true;
                        return;
                    }
                    break;
                case Key.Escape:
                    popup.IsOpen = false;
                    e.Handled = true;
                    return;
            }
        }

        var isPaste = (e.Key == Key.V && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
                   || (e.Key == Key.Insert && e.KeyModifiers.HasFlag(KeyModifiers.Shift));

        if (isPaste && ImportCurl != null)
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
            {
                try
                {
                    var text = await top.Clipboard.TryGetTextAsync();
                    if (!string.IsNullOrWhiteSpace(text) && ImportCurl(text))
                    {
                        e.Handled = true;
                        return;
                    }
                }
                catch (Exception)
                {
                    // Never allow an async void KeyDown handler to crash the desktop process on clipboard/UI errors.
                }
            }
        }

        base.OnKeyDown(e);
    }
}
