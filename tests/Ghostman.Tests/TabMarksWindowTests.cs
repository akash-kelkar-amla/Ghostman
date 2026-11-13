using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>Window side of the dots: unsaved changes on the request tab, content on Params, Headers, Authorization and Body.</summary>
public class TabMarksWindowTests
{
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    static Visibility Dot(Window w, string name) => ((FrameworkElement)w.FindName(name)).Visibility;

    [Fact]
    public void Content_dots_follow_what_each_tab_holds() => UiHarness.InWindow((w, vm) =>
    {
        Assert.All(new[] { "ParamsDot", "HeadersDot", "AuthDot", "BodyDot" }, n => Assert.Equal(Visibility.Collapsed, Dot(w, n)));

        vm.Editor.Params.Add(new KeyValue { Key = "q" });
        vm.Editor.Headers.Add(new KeyValue { Key = "Accept" });
        vm.Editor.Auth.Type = AuthType.Bearer;
        vm.Editor.Body = "{}";
        UiHarness.Pump(w);

        Assert.All(new[] { "ParamsDot", "HeadersDot", "AuthDot", "BodyDot" }, n => Assert.Equal(Visibility.Visible, Dot(w, n)));
    });

    [Fact]
    public void Request_tab_shows_a_dot_while_it_has_unsaved_changes() => UiHarness.InWindow((w, vm) =>
    {
        Visibility Unsaved() => Descendants<Ellipse>(w).Single(e => e.Name == "UnsavedDot" && e.DataContext == vm.Tabs.Selected).Visibility;
        Assert.Equal(Visibility.Collapsed, Unsaved());

        vm.Editor.Headers.Add(new KeyValue { Key = "Accept" });
        UiHarness.Pump(w);

        Assert.Equal(Visibility.Visible, Unsaved());
    });
}
