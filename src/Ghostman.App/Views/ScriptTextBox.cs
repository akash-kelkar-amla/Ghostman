using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ghostman.Core.Scripting;

namespace Ghostman.Views;

/// <summary>
/// A multi-line box for a pre-request or post-response script with completion (ADR 0035, point 11): while typing,
/// and on Ctrl+Space, a popup under the caret offers what <see cref="ScriptCompletion"/> finds - gm members after a
/// dot, top-level names, variable names inside <c>gm.environment.get('…')</c>. Up/Down, Enter or Tab, Esc, or a
/// click, like the {{variable}} popup of <see cref="VariableTextBox"/>, whose inherited Source gives the names.
/// </summary>
public class ScriptTextBox : TextBox
{
    readonly Popup popup = new() { Placement = PlacementMode.Bottom, AllowsTransparency = true, StaysOpen = true, Focusable = false };
    readonly ListBox list = new() { Focusable = false, MaxHeight = 200, MinWidth = 260 };
    int start;   // where the text the picked item replaces begins

    public ScriptTextBox()
    {
        AcceptsReturn = true;
        AcceptsTab = true;
        list.ItemTemplate = ItemTemplate();
        var frame = new Border { Margin = new Thickness(0, 2, 0, 0), Padding = new Thickness(2), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Child = list };
        frame.SetResourceReference(Border.BackgroundProperty, "InputBackground");
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrushX");
        popup.Child = frame;
        AddLogicalChild(popup);   // so the popup finds the window's theme resources
        popup.PlacementTarget = this;
        list.PreviewMouseLeftButtonDown += (_, e) =>   // handled here so the click never takes the focus from the box
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem { Content: ScriptSuggestion item })
            {
                Commit(item);
                e.Handled = true;
            }
        };
        TextChanged += (_, _) => Suggest(invoked: false);
        SelectionChanged += (_, _) => { if (popup.IsOpen) Suggest(invoked: false); };   // the caret moved: follow it, or close
        LostKeyboardFocus += (_, _) => popup.IsOpen = false;
    }

    /// <summary>True while the completion popup is shown (for tests and UI automation).</summary>
    public bool IsSuggesting => popup.IsOpen;

    /// <summary>The items the popup offers now.</summary>
    public IReadOnlyList<ScriptSuggestion> Suggestions => list.ItemsSource as IReadOnlyList<ScriptSuggestion> ?? [];

    protected override IEnumerator LogicalChildren
    {
        get
        {
            var all = new List<object> { popup };
            for (var b = base.LogicalChildren; b.MoveNext();) all.Add(b.Current);
            return all.GetEnumerator();
        }
    }

    // Name in the text colour, then what it is in the muted colour.
    static DataTemplate ItemTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ScriptSuggestion.Text)));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ScriptSuggestion.Detail)));
        detail.SetValue(TextBlock.MarginProperty, new Thickness(10, 0, 0, 0));
        detail.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        panel.AppendChild(name);
        panel.AppendChild(detail);
        return new DataTemplate { VisualTree = panel };
    }

    /// <summary>Opens, refreshes or closes the popup for the caret. Only while the box has the keyboard (not on load).</summary>
    public void Suggest(bool invoked)
    {
        var source = VariableTextBox.GetSource(this);
        var result = IsKeyboardFocused ? ScriptCompletion.Suggest(Text, CaretIndex, scope => source?.ScriptNames(scope) ?? [], invoked) : null;
        if (result == null) { popup.IsOpen = false; return; }
        start = result.Start;
        list.ItemsSource = result.Items;
        list.SelectedIndex = 0;
        list.ScrollIntoView(list.SelectedItem);
        popup.PlacementRectangle = GetRectFromCharacterIndex(CaretIndex);
        popup.IsOpen = true;
    }

    void Commit(ScriptSuggestion item)
    {
        popup.IsOpen = false;
        Select(start, CaretIndex - start);
        SelectedText = item.Text;   // an edit, not a new Text, so Ctrl+Z still works
        CaretIndex = start + item.Text.Length;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Suggest(invoked: true);
            e.Handled = true;
        }
        else if (popup.IsOpen)
        {
            switch (e.Key)
            {
                case Key.Down: Move(+1); e.Handled = true; break;
                case Key.Up: Move(-1); e.Handled = true; break;
                case Key.Enter or Key.Tab: Commit((ScriptSuggestion)list.SelectedItem); e.Handled = true; break;
                case Key.Escape: popup.IsOpen = false; e.Handled = true; break;
            }
        }
        if (!e.Handled) base.OnPreviewKeyDown(e);
    }

    void Move(int by)
    {
        list.SelectedIndex = Math.Clamp(list.SelectedIndex + by, 0, list.Items.Count - 1);
        list.ScrollIntoView(list.SelectedItem);
    }
}
