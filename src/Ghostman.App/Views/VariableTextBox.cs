using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>
/// A TextBox that knows {{variables}}: it offers the active environment's variable names while one is being typed
/// (a popup under the caret; Up/Down, Enter or Tab, Esc, or a click), and - when its template has a PART_Overlay
/// TextBlock - paints the text there in colour, known variables in the theme's variable colour and unknown ones in red,
/// while the box's own text is transparent. Same overlay idea as the request body (ADR 0017), for single-line boxes.
/// The variables come from the inherited <see cref="SourceProperty"/>, set once on the window.
/// </summary>
public class VariableTextBox : TextBox
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(VariablesViewModel), typeof(VariableTextBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (d, _) => (d as VariableTextBox)?.Watch()));

    public static VariablesViewModel? GetSource(DependencyObject d) => (VariablesViewModel?)d.GetValue(SourceProperty);
    public static void SetSource(DependencyObject d, VariablesViewModel? value) => d.SetValue(SourceProperty, value);

    /// <summary>Header names to offer for the typed text; inherited, set once on the window. Used only by boxes with <see cref="OffersHeaderNames"/>.</summary>
    public static readonly DependencyProperty HeaderNamesProperty = DependencyProperty.RegisterAttached(
        "HeaderNames", typeof(Func<string, IReadOnlyList<string>>), typeof(VariableTextBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static Func<string, IReadOnlyList<string>>? GetHeaderNames(DependencyObject d) => (Func<string, IReadOnlyList<string>>?)d.GetValue(HeaderNamesProperty);
    public static void SetHeaderNames(DependencyObject d, Func<string, IReadOnlyList<string>>? value) => d.SetValue(HeaderNamesProperty, value);

    /// <summary>
    /// Path Params rows (ADR 0025), set on the URL box only: its <c>/:name</c> segments are painted like variables,
    /// red while the row has no value, and repainted as the rows change.
    /// </summary>
    public static readonly DependencyProperty PathVariablesProperty = DependencyProperty.Register(
        nameof(PathVariables), typeof(IEnumerable<KeyValue>), typeof(VariableTextBox),
        new PropertyMetadata(null, (d, e) => ((VariableTextBox)d).pathWatcher.Watch((IEnumerable<KeyValue>?)e.NewValue)));

    public IEnumerable<KeyValue>? PathVariables { get => (IEnumerable<KeyValue>?)GetValue(PathVariablesProperty); set => SetValue(PathVariablesProperty, value); }

    readonly VariableListWatcher pathWatcher;

    /// <summary>True for a header key box: outside a {{variable}} it offers header names that replace the whole text.</summary>
    public bool OffersHeaderNames { get; set; }

    bool offeringHeaders;
    readonly Popup popup = new() { Placement = PlacementMode.Bottom, AllowsTransparency = true, StaysOpen = true, Focusable = false };
    readonly ListBox list = new() { Focusable = false, MaxHeight = 160, MinWidth = 140 };
    readonly ToolTip hoverTip = new() { Placement = PlacementMode.Mouse };
    public ToolTip HoverTip => hoverTip;
    TextBlock? overlay;
    VariablesViewModel? watched;
    object? normalTip;

    public VariableTextBox()
    {
        pathWatcher = new(() => Paint());
        var frame = new Border { Margin = new Thickness(0, 2, 0, 0), Padding = new Thickness(2), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Child = list };
        frame.SetResourceReference(Border.BackgroundProperty, "InputBackground");
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrushX");
        popup.Child = frame;
        AddLogicalChild(popup);                    // so the popup finds the window's theme resources
        popup.PlacementTarget = this;
        hoverTip.SetResourceReference(Control.BackgroundProperty, "InputBackground");
        hoverTip.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        hoverTip.SetResourceReference(Control.BorderBrushProperty, "BorderBrushX");
        hoverTip.BorderThickness = new Thickness(1);
        hoverTip.Padding = new Thickness(8, 5, 8, 5);
        list.PreviewMouseLeftButtonDown += (_, e) =>   // handled here so the click never takes the focus from the box
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem { Content: string name })
            {
                Commit(name);
                e.Handled = true;
            }
        };

        Loaded += (_, _) => Watch();
        Unloaded += (_, _) => { hoverTip.IsOpen = false; Watch(); };
        TextChanged += (_, _) => { hoverTip.IsOpen = false; Paint(); Suggest(); };
        SelectionChanged += (_, _) => Suggest();
        PreviewMouseDown += (_, _) => hoverTip.IsOpen = false;
        // Hovering a variable shows its value and scope, or why it is red; elsewhere the box keeps the tooltip it was given.
        // The tip is rebuilt only when the hovered variable changes, so an open tooltip does not flicker.
        Loaded += (_, _) => normalTip ??= ToolTip;
        MouseMove += (_, e) => UpdateHover(e.GetPosition(this));
        MouseLeave += (_, _) => ResetHover();
        LostKeyboardFocus += (_, _) => { popup.IsOpen = false; hoverTip.IsOpen = false; };
        // The painted copy follows the box's horizontal scrolling.
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            hoverTip.IsOpen = false;
            if (overlay != null) overlay.RenderTransform = new TranslateTransform(-e.HorizontalOffset, 0);
        }));
    }

    protected override IEnumerator LogicalChildren
    {
        get
        {
            var all = new List<object> { popup };
            for (var b = base.LogicalChildren; b.MoveNext();) all.Add(b.Current);
            return all.GetEnumerator();
        }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        overlay = GetTemplateChild("PART_Overlay") as TextBlock;
        Paint();
    }

    // Listens for variable changes while the box is on screen (cells come and go; an unloaded one must not stay subscribed).
    void Watch()
    {
        if (watched != null) watched.VariablesChanged -= Paint;
        watched = IsLoaded ? GetSource(this) : null;
        if (watched != null) watched.VariablesChanged += Paint;
        Paint();
    }

    void Paint()
    {
        hovered = null;   // text or variables changed: the next mouse move rebuilds the hover card
        if (overlay == null) return;
        overlay.Inlines.Clear();
        var source = GetSource(this);
        var at = 0;
        void Add(int to, string? brush)
        {
            if (to <= at) return;
            var run = new Run(Text[at..to]);
            if (brush != null) run.SetResourceReference(TextElement.ForegroundProperty, brush);
            overlay.Inlines.Add(run);
            at = to;
        }
        var tokens = VariableScanner.Flag(VariableScanner.Find(Text), Text, name => source?.IsKnown(name) ?? true)
            .Concat(PathVariables is { } rows ? Core.Http.PathVariables.Tokens(Text, rows) : [])
            .OrderBy(t => t.Start);
        foreach (var token in tokens)
        {
            if (token.Start < at) continue;   // overlaps the previous token
            Add(token.Start, null);
            Add(token.Start + token.Length, token.Kind == JsonTokenKind.MissingVariable ? "MissingVariableBrush" : "VariableBrush");
        }
        Add(Text.Length, null);
    }

    string? hovered;

    /// <summary>The name of the {{variable}} covering character <paramref name="index"/>; null when there is none.</summary>
    public string? VariableAt(int index)
    {
        foreach (var t in VariableScanner.Find(Text))
            if (index >= t.Start && index < t.Start + t.Length)
                return VariableScanner.NameOf(Text.Substring(t.Start, t.Length));
        return null;
    }

    /// <summary>The name of the {{variable}} under mouse position <paramref name="pos"/>; null when there is none.</summary>
    public string? VariableAtPoint(Point pos)
    {
        var index = GetCharacterIndexFromPoint(pos, false);
        if (index < 0)
        {
            index = GetCharacterIndexFromPoint(pos, true);
            if (index >= 0 && index < Text.Length)
            {
                var leading = GetRectFromCharacterIndex(index, false);
                var trailing = GetRectFromCharacterIndex(index, true);
                if (leading.IsEmpty || trailing.IsEmpty)
                {
                    index = -1;
                }
                else
                {
                    var left = Math.Min(leading.Left, trailing.Left);
                    var right = Math.Max(leading.Right, trailing.Right);
                    var top = Math.Min(leading.Top, trailing.Top);
                    var bottom = Math.Max(leading.Bottom, trailing.Bottom);
                    if (pos.X < left - 4 || pos.X > right + 4 || pos.Y < top - 4 || pos.Y > bottom + 4)
                        index = -1;
                }
            }
            else index = -1;
        }
        return index >= 0 ? VariableAt(index) : null;
    }

    /// <summary>What to say about the variable under character <paramref name="index"/> when it is not defined; null when there is none or it is.</summary>
    public string? MissingAt(int index) =>
        GetSource(this) is { } source && VariableAt(index) is { } name && !source.IsKnown(name) ? source.MissingMessage(name) : null;

    /// <summary>Updates the hover card on <paramref name="tooltipTarget"/> (or this box) for the variable at <paramref name="pos"/>.</summary>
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

    /// <summary>Resets the hover card on <paramref name="tooltipTarget"/> (or this box).</summary>
    public void ResetHover(FrameworkElement? tooltipTarget = null)
    {
        hovered = null;
        var target = tooltipTarget ?? this;
        target.ToolTip = target == this ? normalTip : null;
        hoverTip.IsOpen = false;
    }

    /// <summary>The hover card for {{name}}: its value with the scope it comes from underneath, or why it is undefined.</summary>
    public object? TipFor(string name)
    {
        if (GetSource(this) is not { } source) return normalTip;
        if (source.Lookup(name) is not var (value, scope)) return source.MissingMessage(name);
        var valueText = new TextBlock { Text = value, MaxWidth = 420, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        var scopeText = new TextBlock { Text = scope, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
        scopeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return new StackPanel { Children = { valueText, scopeText } };
    }

    void Suggest()
    {
        var variable = IsKeyboardFocused ? VariableScanner.Completing(Text, CaretIndex) : null;
        offeringHeaders = variable == null && IsKeyboardFocused && OffersHeaderNames && GetHeaderNames(this) != null;
        var names = offeringHeaders ? GetHeaderNames(this)!(Text)
            : GetSource(this) is { } source && variable is var (_, prefix) ? source.Names(prefix) : [];
        if (names.Count == 0) { popup.IsOpen = false; return; }
        list.ItemsSource = names;
        list.SelectedIndex = 0;
        popup.PlacementRectangle = GetRectFromCharacterIndex(CaretIndex);
        popup.IsOpen = true;
    }

    void Commit(string name)
    {
        popup.IsOpen = false;
        var (start, replacement, caret) = offeringHeaders ? (0, name, name.Length) : VariableScanner.Complete(Text, CaretIndex, name);
        if (offeringHeaders) CaretIndex = Text.Length;
        Select(start, CaretIndex - start);
        SelectedText = replacement;       // an edit, not a new Text, so Ctrl+Z still works
        CaretIndex = caret;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        hoverTip.IsOpen = false;
        if (popup.IsOpen)
        {
            switch (e.Key)
            {
                case Key.Down: list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1); e.Handled = true; break;
                case Key.Up: list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0); e.Handled = true; break;
                case Key.Enter or Key.Tab: Commit((string)list.SelectedItem); e.Handled = true; break;
                case Key.Escape: popup.IsOpen = false; e.Handled = true; break;
            }
        }
        if (!e.Handled) base.OnPreviewKeyDown(e);
    }
}
