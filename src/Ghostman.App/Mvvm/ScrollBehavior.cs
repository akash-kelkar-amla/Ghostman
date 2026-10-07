using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ghostman.Mvvm;

/// <summary>
/// Makes the mouse wheel scroll a control's inner ScrollViewer wherever the pointer is over the control.
/// A TreeView's scroll viewer only sees wheel events that start on an item; over the empty space beside
/// or below the items the event starts on the tree's border, outside the scroll viewer, and is ignored.
/// </summary>
public static class ScrollBehavior
{
    // Pixels per wheel notch line; matches the default ScrollViewer line size.
    const double LinePixels = 16;

    public static readonly DependencyProperty WheelScrollsProperty =
        DependencyProperty.RegisterAttached("WheelScrolls", typeof(bool), typeof(ScrollBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetWheelScrolls(DependencyObject d) => (bool)d.GetValue(WheelScrollsProperty);
    public static void SetWheelScrolls(DependencyObject d, bool value) => d.SetValue(WheelScrollsProperty, value);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue) element.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Scroller((DependencyObject)sender) is not { ScrollableHeight: > 0 } scroller) return;   // nothing to scroll: let a parent have it
        var lines = e.Delta / 120.0 * SystemParameters.WheelScrollLines;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - lines * LinePixels);
        e.Handled = true;
    }

    static ScrollViewer? Scroller(DependencyObject root)
    {
        if (root is ScrollViewer own) return own;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Scroller(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
