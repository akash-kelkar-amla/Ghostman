using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;
using Ghostman.Views;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

/// <summary>
/// Drives the real main window off-screen to check that the mouse reaches the response body and the wheel
/// scrolls it in every view. Events are raised on what the pointer really hits (InputHitTest), never on a
/// hand-picked element, because a control overlaid on the body is exactly what a hand-picked target hides.
/// </summary>
public class ResponseScrollTests
{
    static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    static ScrollViewer ScrollerOf(FrameworkElement element) =>
        element is System.Windows.Controls.Primitives.TextBoxBase box ? (ScrollViewer)box.Template.FindName("PART_ContentHost", box) : Descendant<ScrollViewer>(element)!;

    static bool IsInside(DependencyObject? node, DependencyObject ancestor)
    {
        for (; node != null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == ancestor) return true;
        return false;
    }

    static string Describe(DependencyObject? node, DependencyObject stop)
    {
        var parts = new List<string>();
        for (; node != null && node != stop; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            parts.Add(node.GetType().Name + (node is FrameworkElement { Name: { Length: > 0 } n } ? $"#{n}" : ""));
        return string.Join(" < ", parts.Take(7));
    }

    // What the mouse hits at a fraction of the way across and down an element. InputHitTest honours Visibility,
    // IsHitTestVisible and IsEnabled like real input does; VisualTreeHelper.HitTest does not.
    static DependencyObject? HitAt(Window w, FrameworkElement element, double fx, double fy)
    {
        var origin = element.TranslatePoint(new Point(0, 0), w);
        var point = new Point(origin.X + element.ActualWidth * fx, origin.Y + element.ActualHeight * fy);
        return w.InputHitTest(point) as DependencyObject;
    }

    static IEnumerable<(double fx, double fy)> Grid() =>
        from fy in new[] { 0.05, 0.3, 0.55, 0.8, 0.95 } from fx in new[] { 0.05, 0.3, 0.55, 0.8, 0.95 } select (fx, fy);

    // Real input raises PreviewMouseWheel (tunnelling) and then MouseWheel (bubbling) on the element under the mouse.
    static void Wheel(Window w, IInputElement target, int notches)
    {
        for (var i = 0; i < notches; i++)
        {
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = Mouse.PreviewMouseWheelEvent,
                Source = target,
            });
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = target,
            });
            Pump(w);
        }
    }

    // A message TextBlock overlaid on the tree used to catch every click and wheel notch, so nothing reached
    // the tree. Hit-test the whole area of each view to prove nothing sits on top of the body.
    [Theory]
    [InlineData(ResponseView.Tree, "ResponseTree")]
    [InlineData(ResponseView.Pretty, "ResponseBodyColoured")]
    [InlineData(ResponseView.Raw, "ResponseBodyColoured")]
    public void Nothing_overlays_the_response_body_so_the_mouse_always_reaches_it(ResponseView mode, string name) => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = mode;
        Pump(window);
        var element = (FrameworkElement)window.FindName(name);

        foreach (var (fx, fy) in Grid())
        {
            var hit = HitAt(window, element, fx, fy);
            Assert.True(IsInside(hit, element), $"{mode}: at ({fx:0.##},{fy:0.##}) the mouse hits {Describe(hit, window)} instead of the {name}");
        }
    });

    [Theory]
    [InlineData(ResponseView.Pretty)]
    [InlineData(ResponseView.Raw)]
    public void Wheel_scrolls_the_text_view_wherever_the_mouse_is_over_it(ResponseView mode) => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = mode;
        Pump(window);
        var box = (RichTextBox)window.FindName("ResponseBodyColoured");
        var scroller = ScrollerOf(box);
        Assert.True(scroller.ScrollableHeight > 0, $"{mode}: there must be something to scroll vertically");

        foreach (var (fx, fy) in Grid())
        {
            scroller.ScrollToVerticalOffset(0);
            Pump(window);
            Wheel(window, (IInputElement)HitAt(window, box, fx, fy)!, 3);
            Assert.True(scroller.VerticalOffset > 0, $"{mode}: wheel at ({fx:0.##},{fy:0.##}) did not scroll the body");
        }
    });

    // Bodies over the rich-view limit use the plain text box; it must be reachable and scroll too.
    [Fact]
    public void A_body_too_large_for_the_rich_view_uses_the_plain_box_which_scrolls_and_is_not_overlaid() => InWindow((window, vm) =>
    {
        var huge = "{\"text\":\"" + new string('x', ResponseViewModel.MaxRichChars) + "\",\"n\":[" + string.Join(",", Enumerable.Range(0, 2000)) + "]}";
        vm.Response.Show(new ResponseResult(200, "OK", 1, huge.Length, "", huge, null));
        vm.Response.ViewMode = ResponseView.Raw;
        Pump(window);
        var plain = (TextBox)window.FindName("ResponseBody");
        var rich = (RichTextBox)window.FindName("ResponseBodyColoured");
        var scroller = ScrollerOf(plain);

        Assert.True(plain.IsVisible);
        Assert.False(rich.IsVisible);
        Assert.True(scroller.ScrollableHeight > 0);
        foreach (var (fx, fy) in Grid())
        {
            var hit = HitAt(window, plain, fx, fy);
            Assert.True(IsInside(hit, plain), $"at ({fx:0.##},{fy:0.##}) the mouse hits {Describe(hit, window)}");
            scroller.ScrollToVerticalOffset(0);
            Pump(window);
            Wheel(window, (IInputElement)hit!, 3);
            Assert.True(scroller.VerticalOffset > 0, $"wheel at ({fx:0.##},{fy:0.##}) did not scroll the plain box");
        }
    });

    [Fact]
    public void Wheel_scrolls_the_tree_wherever_the_mouse_is_over_it() => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = ResponseView.Tree;
        Pump(window);
        vm.Response.ExpandAllCommand.Execute(null);
        Pump(window);
        var tree = (TreeView)window.FindName("ResponseTree");
        var scroller = ScrollerOf(tree);
        Assert.True(scroller.ScrollableHeight > 0, "there must be something to scroll");

        foreach (var (fx, fy) in Grid())
        {
            scroller.ScrollToVerticalOffset(0);
            Pump(window);
            Wheel(window, (IInputElement)HitAt(window, tree, fx, fy)!, 3);
            Assert.True(scroller.VerticalOffset > 0, $"wheel at ({fx:0.##},{fy:0.##}) did not scroll the tree");
        }
    });

    // Over the tree's own border or the blank space beside the items the event starts outside the tree's scroll
    // viewer; ScrollBehavior makes the wheel work there too.
    [Fact]
    public void Wheel_over_the_trees_border_scrolls_it_too() => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = ResponseView.Tree;
        Pump(window);
        vm.Response.ExpandAllCommand.Execute(null);
        Pump(window);
        var tree = (TreeView)window.FindName("ResponseTree");
        var scroller = ScrollerOf(tree);

        Wheel(window, (UIElement)VisualTreeHelper.GetChild(tree, 0), 3);

        Assert.True(scroller.VerticalOffset > 0);
    });

    [Fact]
    public void Wheel_over_a_tree_that_fits_does_not_swallow_the_event() => InWindow((window, vm) =>
    {
        vm.Response.Show(new ResponseResult(200, "OK", 1, 7, "", "{\"a\":1}", null));
        vm.Response.ViewMode = ResponseView.Tree;
        Pump(window);
        var tree = (TreeView)window.FindName("ResponseTree");
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = tree };

        tree.RaiseEvent(args);

        Assert.False(args.Handled, "nothing to scroll, so a parent may use the wheel");
    });
}
