using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Mvvm;
using Ghostman.ViewModels;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

public class TreeHighlightTests
{
    [Fact]
    public void Setting_CurrentNode_when_tree_is_collapsed_does_not_throw() => OnSta(() =>
    {
        var root = JsonTreeBuilder.Build("{\"a\":{\"b\":1}}")!;
        var tree = new TreeView
        {
            ItemsSource = new[] { root },
            Visibility = Visibility.Collapsed,
        };
        var window = new Window { Content = tree, Width = 300, Height = 200, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
        window.Show();
        try
        {
            Pump(window);
            var target = root.Children[0].Children[0];
            TreeHighlight.SetCurrentNode(tree, target);
            Pump(window);

            Assert.Same(target, TreeHighlight.GetCurrentNode(tree));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Setting_null_CurrentNode_does_not_throw() => OnSta(() =>
    {
        var tree = new TreeView();
        TreeHighlight.SetCurrentNode(tree, null);
        Assert.Null(TreeHighlight.GetCurrentNode(tree));
    });

    [Fact]
    public void Window_keeps_search_controls_enabled_and_visible_in_tree_mode() => InWindow((window, vm) =>
    {
        var searchBox = (TextBox)window.FindName("SearchBox");
        var searchSummary = (TextBlock)window.FindName("SearchSummary");
        var prevButton = (Button)window.FindName("PreviousMatchButton");
        var nextButton = (Button)window.FindName("NextMatchButton");

        vm.Response.Show(new ResponseResult(200, "OK", 10, 30, "", "{\"users\":[{\"name\":\"Alice\"}]}", null));
        vm.Response.ViewMode = ResponseView.Tree;
        Pump(window);

        Assert.True(searchBox.IsEnabled);
        Assert.Equal(Visibility.Visible, searchSummary.Visibility);
        Assert.Equal(Visibility.Visible, prevButton.Visibility);
        Assert.Equal(Visibility.Visible, nextButton.Visibility);

        vm.Response.SearchText = "Alice";
        Pump(window);

        Assert.Equal("1 of 1", searchSummary.Text);
        Assert.NotNull(vm.Response.CurrentTreeMatch);
        Assert.Equal("name", vm.Response.CurrentTreeMatch!.Label);
    });
}
