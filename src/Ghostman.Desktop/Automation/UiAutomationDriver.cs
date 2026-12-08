using System.IO;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Automation;

/// <summary>
/// Cross-platform UI tree inspection and interaction over Avalonia controls (ADR 0065).
/// Runs on the UI thread via Dispatcher; never accesses OS-specific accessibility APIs.
/// </summary>
public sealed class UiAutomationDriver(Func<IReadOnlyList<Window>> getWindows)
{
    public IReadOnlyList<WindowInfo> GetWindows()
    {
        var windows = getWindows();
        var list = new List<WindowInfo>(windows.Count);
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            list.Add(new WindowInfo(
                i,
                w.Title ?? "",
                w.Bounds.Width,
                w.Bounds.Height,
                w.Position.X,
                w.Position.Y,
                w.IsActive,
                w.IsVisible));
        }
        return list;
    }

    public IReadOnlyList<UiElementInfo> DumpTree(int? windowIndex = null, bool includeHidden = false)
    {
        var list = new List<UiElementInfo>();
        foreach (var (wIdx, c) in EnumerateControls(windowIndex, includeHidden))
        {
            list.Add(Describe(c, wIdx));
        }
        return list;
    }

    public UiElementInfo? Find(string? id, string? name, string? type, int? windowIndex = null, bool includeHidden = false)
    {
        foreach (var (wIdx, c) in EnumerateControls(windowIndex, includeHidden))
        {
            if (Matches(c, id, name, type))
                return Describe(c, wIdx);
        }
        return null;
    }

    public string? GetText(string? id, string? name, string? type, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: true);
        return match == null ? null : ReadText(match);
    }

    public UiElementInfo? GetState(string? id, string? name, string? type, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: true);
        return match == null ? null : Describe(match, windowIndex ?? 0);
    }

    public bool SetText(string? id, string? name, string? type, string text, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: false);
        if (match == null) return false;
        switch (match)
        {
            case TextBox tb when !tb.IsReadOnly:
                tb.Text = text;
                return true;
            case CodeEditor ce when !ce.IsReadOnly:
                ce.Text = text;
                return true;
            default:
                return false;
        }
    }

    public bool Invoke(string? id, string? name, string? type, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: false);
        if (match == null || !match.IsEffectivelyEnabled) return false;

        switch (match)
        {
            case ToggleButton tb:
                tb.IsChecked = !(tb.IsChecked ?? false);
                if (tb.Command != null)
                {
                    if (tb.Command.CanExecute(tb.CommandParameter))
                        tb.Command.Execute(tb.CommandParameter);
                }
                else
                {
                    tb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return true;

            case Button btn:
                if (btn.Command != null)
                {
                    if (btn.Command.CanExecute(btn.CommandParameter))
                        btn.Command.Execute(btn.CommandParameter);
                }
                else
                {
                    btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return true;

            case TabItem ti:
                if (ti.FindAncestorOfType<TabControl>() is { } tc)
                    tc.SelectedItem = ti;
                else
                    ti.IsSelected = true;
                return true;

            case ListBoxItem lbi:
                if (lbi.FindAncestorOfType<ListBox>() is { } lb)
                    lb.SelectedItem = lbi.DataContext ?? lbi;
                else
                    lbi.IsSelected = true;
                return true;

            case TreeViewItem tvi:
                if (tvi.FindAncestorOfType<TreeView>() is { } tv)
                    tv.SelectedItem = tvi.DataContext ?? tvi;
                else
                    tvi.IsSelected = true;
                return true;

            case MenuItem mi:
                if (mi.Command != null)
                {
                    if (mi.Command.CanExecute(mi.CommandParameter))
                        mi.Command.Execute(mi.CommandParameter);
                }
                else
                {
                    mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                return true;

            default:
                return false;
        }
    }

    public bool SelectCombo(string? id, string? name, string? itemText, int? index, int? windowIndex = null)
    {
        var match = FindControl(id, name, "ComboBox", windowIndex, includeHidden: false);
        if (match is not ComboBox cb || !cb.IsEffectivelyEnabled) return false;

        if (index.HasValue)
        {
            if (index.Value < 0 || index.Value >= cb.ItemCount) return false;
            cb.SelectedIndex = index.Value;
            return true;
        }

        if (string.IsNullOrEmpty(itemText)) return false;

        var items = cb.Items;
        for (var i = 0; i < items.Count; i++)
        {
            var text = ComboItemText(cb, items[i]);
            if (string.Equals(text, itemText, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedIndex = i;
                return true;
            }
        }
        for (var i = 0; i < items.Count; i++)
        {
            var text = ComboItemText(cb, items[i]);
            if (text.Contains(itemText, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedIndex = i;
                return true;
            }
        }
        return false;
    }

    public bool ExpandCollapse(string? id, string? name, string? type, bool expand, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: false);
        switch (match)
        {
            case TreeViewItem tvi:
                tvi.IsExpanded = expand;
                return true;
            case JsonTreeRow { DataContext: Ghostman.Core.Http.JsonTreeNode node }:
                node.IsExpanded = expand;
                return true;
            case Expander exp:
                exp.IsExpanded = expand;
                return true;
            case ComboBox cb:
                cb.IsDropDownOpen = expand;
                return true;
            default:
                return false;
        }
    }

    public bool Focus(string? id, string? name, string? type, int? windowIndex = null)
    {
        var match = FindControl(id, name, type, windowIndex, includeHidden: false);
        if (match == null) return false;
        if (match.Focusable) return match.Focus();
        var child = match.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(d => d.IsEffectivelyVisible && d.Focusable);
        return child != null && child.Focus();
    }

    public bool SendKeys(string keys, int? windowIndex = null)
    {
        var window = GetTargetWindow(windowIndex);
        if (window == null) return false;
        var target = window.FocusManager?.GetFocusedElement() ?? window;

        foreach (var step in ParseSendKeys(keys))
        {
            if (step.Text != null)
            {
                target.RaiseEvent(new TextInputEventArgs
                {
                    RoutedEvent = InputElement.TextInputEvent,
                    Text = step.Text,
                    Source = target,
                });
                continue;
            }

            target.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = step.Key,
                KeyModifiers = step.Modifiers,
                Source = target,
            });
            if (step.Char is { } ch && (step.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            {
                target.RaiseEvent(new TextInputEventArgs
                {
                    RoutedEvent = InputElement.TextInputEvent,
                    Text = ch.ToString(),
                    Source = target,
                });
            }
            target.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyUpEvent,
                Key = step.Key,
                KeyModifiers = step.Modifiers,
                Source = target,
            });
        }
        return true;
    }

    public bool Resize(int width, int height, int? x = null, int? y = null, int? windowIndex = null)
    {
        var window = GetTargetWindow(windowIndex);
        if (window == null) return false;
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        if (x.HasValue && y.HasValue)
            window.Position = new PixelPoint(x.Value, y.Value);
        window.UpdateLayout();
        return true;
    }

    public byte[]? CaptureScreenshot(int? windowIndex = null)
    {
        var window = GetTargetWindow(windowIndex);
        if (window == null) return null;
        window.UpdateLayout();
        var w = Math.Max(1, (int)Math.Ceiling(window.Bounds.Width));
        var h = Math.Max(1, (int)Math.Ceiling(window.Bounds.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        rtb.Render(window);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        return ms.ToArray();
    }

    public bool CloseWindow(int? windowIndex = null)
    {
        var window = GetTargetWindow(windowIndex);
        if (window == null) return false;
        window.Close();
        return true;
    }

    Window? GetTargetWindow(int? windowIndex)
    {
        var windows = getWindows();
        if (windows.Count == 0) return null;
        if (windowIndex is { } idx && idx >= 0 && idx < windows.Count)
            return windows[idx];
        foreach (var w in windows)
            if (w.IsActive) return w;
        return windows[0];
    }

    Control? FindControl(string? id, string? name, string? type, int? windowIndex, bool includeHidden)
    {
        foreach (var (_, c) in EnumerateControls(windowIndex, includeHidden))
        {
            if (Matches(c, id, name, type))
                return c;
        }
        return null;
    }

    IEnumerable<(int WindowIndex, Control Control)> EnumerateControls(int? windowIndex, bool includeHidden)
    {
        var windows = getWindows();
        var visited = new HashSet<Control>();
        for (var i = 0; i < windows.Count; i++)
        {
            if (windowIndex.HasValue && windowIndex.Value != i) continue;
            var w = windows[i];
            foreach (var c in WalkControl(w, includeHidden, visited))
                yield return (i, c);
        }
    }

    static IEnumerable<Control> WalkControl(Control root, bool includeHidden, HashSet<Control> visited)
    {
        foreach (var d in root.GetVisualDescendants().OfType<Control>())
        {
            if (!visited.Add(d)) continue;
            if (!includeHidden && !d.IsEffectivelyVisible) continue;
            yield return d;

            if (d is Popup { IsOpen: true, Child: { } popupChild })
            {
                if (visited.Add(popupChild) && (includeHidden || popupChild.IsEffectivelyVisible))
                    yield return popupChild;
                foreach (var pc in WalkControl(popupChild, includeHidden, visited))
                    yield return pc;
            }
        }
    }

    static bool Matches(Control c, string? id, string? name, string? type)
    {
        if (!string.IsNullOrEmpty(id) && !string.Equals(IdOf(c), id, StringComparison.Ordinal))
            return false;
        if (!string.IsNullOrEmpty(name) && !string.Equals(NameOf(c), name, StringComparison.Ordinal))
            return false;
        if (!string.IsNullOrEmpty(type) && !MatchesType(c, type))
            return false;
        return !string.IsNullOrEmpty(id) || !string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(type);
    }

    static bool MatchesType(Control c, string type) =>
        string.Equals(TypeOf(c), type, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(c.GetType().Name, type, StringComparison.OrdinalIgnoreCase);

    static string? IdOf(Control c)
    {
        var aid = AutomationProperties.GetAutomationId(c);
        if (!string.IsNullOrEmpty(aid)) return aid;
        return string.IsNullOrEmpty(c.Name) ? null : c.Name;
    }

    static string TypeOf(Control c) => c switch
    {
        CodeEditor => "Document",
        TextBox => "Edit",
        ToggleButton and not CheckBox and not RadioButton => "ToggleButton",
        CheckBox => "CheckBox",
        RadioButton => "RadioButton",
        Button => "Button",
        ComboBox => "ComboBox",
        TabControl => "TabControl",
        TabItem => "TabItem",
        TreeView or JsonTreeList => "Tree",
        TreeViewItem or JsonTreeRow => "TreeItem",
        ListBox => "List",
        ListBoxItem => "ListItem",
        MenuItem => "MenuItem",
        TextBlock => "Text",
        _ => c.GetType().Name,
    };

    static string NameOf(Control c)
    {
        var aname = AutomationProperties.GetName(c);
        if (!string.IsNullOrEmpty(aname)) return aname;
        return c switch
        {
            AccessibleTreeViewItem tvi => AccessibleTreeViewItem.NameOf(tvi.DataContext),
            JsonTreeRow row => AccessibleTreeViewItem.NameOf(row.DataContext),
            HeaderedContentControl hcc => hcc.Header?.ToString() ?? ExtractText(hcc.Header as Control),
            ContentControl cc when cc is not Window => ItemText(cc.Content),
            TextBlock tb => tb.Text ?? "",
            _ => "",
        };
    }

    static string ComboItemText(ComboBox cb, object? item)
    {
        if (item == null) return "";
        if (item is string s) return s;
        if (item is Control c) return ExtractText(c);
        if (cb.ItemTemplate?.Build(item) is { } built)
        {
            built.DataContext = item;
            var text = ExtractText(built);
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return item.ToString() ?? "";
    }

    static string ItemText(object? item) => item switch
    {
        null => "",
        string s => s,
        Control c => ExtractText(c),
        _ => item.ToString() ?? "",
    };

    static string ExtractText(Control? root)
    {
        if (root == null) return "";
        if (root is TextBlock tb) return tb.Text ?? "";
        var parts = root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))
            .Select(t => t.Text!.Trim());
        return string.Join(" ", parts);
    }

    static string ReadText(Control c) => c switch
    {
        PasswordTextBox => "", // ADR 0065 invariant: never expose secret text
        TextBox tb => tb.Text ?? "",
        CodeEditor ce => ce.Text ?? "",
        TextBlock tb => tb.Text ?? "",
        ComboBox cb => ComboItemText(cb, cb.SelectedItem),
        _ => NameOf(c),
    };

    static UiElementInfo Describe(Control c, int windowIndex)
    {
        var topLevel = TopLevel.GetTopLevel(c);
        var origin = topLevel != null ? c.TranslatePoint(new Point(0, 0), topLevel) : null;
        return new UiElementInfo(
            IdOf(c) ?? "",
            TypeOf(c),
            NameOf(c),
            ReadText(c),
            c.IsEffectivelyEnabled,
            c.IsEffectivelyVisible,
            (c as ToggleButton)?.IsChecked,
            (c as SelectingItemsControl)?.SelectedIndex,
            (c as TreeViewItem)?.IsExpanded ?? ((c as JsonTreeRow)?.DataContext as Ghostman.Core.Http.JsonTreeNode)?.IsExpanded ?? (c as Expander)?.IsExpanded ?? (c as ComboBox)?.IsDropDownOpen,
            (c as ListBoxItem)?.IsSelected ?? (c as TabItem)?.IsSelected ?? (c as TreeViewItem)?.IsSelected,
            windowIndex,
            new UiBounds(origin?.X ?? 0, origin?.Y ?? 0, c.Bounds.Width, c.Bounds.Height));
    }

    record struct KeyStep(Key Key, KeyModifiers Modifiers, char? Char, string? Text);

    static List<KeyStep> ParseSendKeys(string input)
    {
        var steps = new List<KeyStep>();
        var mods = KeyModifiers.None;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '^') { mods |= KeyModifiers.Control; continue; }
            if (ch == '+') { mods |= KeyModifiers.Shift; continue; }
            if (ch == '%') { mods |= KeyModifiers.Alt; continue; }

            if (ch == '{')
            {
                var close = input.IndexOf('}', i + 1);
                if (close > i + 1)
                {
                    var token = input[(i + 1)..close];
                    i = close;
                    if (token == "{") { steps.Add(new KeyStep(Key.OemOpenBrackets, mods, '{', null)); mods = KeyModifiers.None; continue; }
                    if (token == "}") { steps.Add(new KeyStep(Key.OemCloseBrackets, mods, '}', null)); mods = KeyModifiers.None; continue; }
                    var key = MapSpecialKey(token);
                    steps.Add(new KeyStep(key, mods, null, null));
                    mods = KeyModifiers.None;
                    continue;
                }
            }

            if (mods == KeyModifiers.None)
            {
                steps.Add(new KeyStep(CharToKey(ch), KeyModifiers.None, ch, null));
            }
            else
            {
                steps.Add(new KeyStep(CharToKey(ch), mods, null, null));
                mods = KeyModifiers.None;
            }
        }
        return steps;
    }

    static Key MapSpecialKey(string token) => token.ToUpperInvariant() switch
    {
        "ENTER" or "RETURN" => Key.Enter,
        "TAB" => Key.Tab,
        "ESC" or "ESCAPE" => Key.Escape,
        "BACKSPACE" or "BS" => Key.Back,
        "DELETE" or "DEL" => Key.Delete,
        "UP" => Key.Up,
        "DOWN" => Key.Down,
        "LEFT" => Key.Left,
        "RIGHT" => Key.Right,
        "HOME" => Key.Home,
        "END" => Key.End,
        "PGUP" => Key.PageUp,
        "PGDN" => Key.PageDown,
        "SPACE" => Key.Space,
        "F1" => Key.F1,
        "F2" => Key.F2,
        "F3" => Key.F3,
        "F4" => Key.F4,
        "F5" => Key.F5,
        "F6" => Key.F6,
        "F7" => Key.F7,
        "F8" => Key.F8,
        "F9" => Key.F9,
        "F10" => Key.F10,
        "F11" => Key.F11,
        "F12" => Key.F12,
        _ => Enum.TryParse<Key>(token, true, out var k) ? k : Key.None,
    };

    static Key CharToKey(char ch)
    {
        if (ch is >= 'a' and <= 'z') return Key.A + (ch - 'a');
        if (ch is >= 'A' and <= 'Z') return Key.A + (ch - 'A');
        if (ch is >= '0' and <= '9') return Key.D0 + (ch - '0');
        return ch switch
        {
            ' ' => Key.Space,
            '\r' or '\n' => Key.Enter,
            '\t' => Key.Tab,
            '.' => Key.OemPeriod,
            ',' => Key.OemComma,
            '-' => Key.OemMinus,
            '=' => Key.OemPlus,
            '/' => Key.OemQuestion,
            ';' => Key.OemSemicolon,
            '\'' => Key.OemQuotes,
            '[' => Key.OemOpenBrackets,
            ']' => Key.OemCloseBrackets,
            '\\' => Key.OemPipe,
            _ => Key.None,
        };
    }
}

public sealed record WindowInfo(
    int Index,
    string Title,
    double Width,
    double Height,
    int X,
    int Y,
    bool IsActive,
    bool IsVisible);

public sealed record UiBounds(double X, double Y, double Width, double Height);

public sealed record UiElementInfo(
    string Id,
    string Type,
    string Name,
    string Value,
    bool Enabled,
    bool Visible,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Checked,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SelectedIndex,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Expanded,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Selected,
    int WindowIndex,
    UiBounds Bounds);
