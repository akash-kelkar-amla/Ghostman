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

namespace Ghostman.Tests;

/// <summary>Drives the real main window off-screen to check that the mouse wheel scrolls the response body in every view.</summary>
public class ResponseScrollTests
{
    class MemoryStore : IAppDataStore
    {
        public AppData Load() => new();
        public void Save(AppData d) { }
    }

    static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    static void Pump(Window w) => w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });

    static string BigJson(int users) =>
        "{\"users\":[" + string.Join(",", Enumerable.Range(1, users).Select(i => $"{{\"id\":{i},\"name\":\"user number {i}\",\"email\":\"user{i}@example.com\"}}")) + "]}";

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
        element is TextBox box ? (ScrollViewer)box.Template.FindName("PART_ContentHost", box) : Descendant<ScrollViewer>(element)!;

    // Real input raises PreviewMouseWheel (tunnelling) and then MouseWheel (bubbling) on the element under the mouse.
    static void Wheel(Window w, UIElement target, int notches)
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

    static void InWindow(Action<Window, MainViewModel> test) => OnSta(() =>
    {
        var vm = new MainViewModel(new MemoryStore(), new RequestExecutor(new HttpClient()));
        var window = new MainWindow(vm)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, Width = 1200, Height = 760, ShowInTaskbar = false,
        };
        window.Show();
        try
        {
            var body = BigJson(300);
            vm.Response.Show(new ResponseResult(200, "OK", 1, body.Length, "", body, null));
            Pump(window);
            test(window, vm);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(ResponseView.Pretty)]
    [InlineData(ResponseView.Raw)]
    public void Wheel_scrolls_the_text_view(ResponseView mode) => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = mode;
        Pump(window);
        var box = (TextBox)window.FindName("ResponseBody");
        var scroller = ScrollerOf(box);

        Assert.True(scroller.ScrollableHeight > 0, $"{mode}: there must be something to scroll vertically");
        Wheel(window, box, 3);

        Assert.True(scroller.VerticalOffset > 0, $"{mode}: the wheel should scroll the body");
    });

    // Under the mouse can be an item's text, the empty space beside or below the items, or the tree's border.
    // Only the first is inside the tree's scroll viewer, so the others used to ignore the wheel.
    [Theory]
    [InlineData("item text")]
    [InlineData("tree border")]
    public void Wheel_scrolls_the_tree_view_wherever_the_mouse_is(string under) => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = ResponseView.Tree;
        Pump(window);
        vm.Response.ExpandAllCommand.Execute(null);
        Pump(window);
        var tree = (TreeView)window.FindName("ResponseTree");
        var scroller = ScrollerOf(tree);
        UIElement target = under == "item text" ? Descendant<TextBlock>(tree)! : (UIElement)VisualTreeHelper.GetChild(tree, 0);

        Assert.True(scroller.ScrollableHeight > 0, "there must be something to scroll");
        Wheel(window, target, 3);

        Assert.True(scroller.VerticalOffset > 0, $"the wheel over the {under} should scroll the tree");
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
