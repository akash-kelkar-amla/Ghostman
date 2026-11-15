using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ghostman.Core.Http;

namespace Ghostman.Mvvm;

/// <summary>
/// Scrolls the active search match in a TreeView into view.
/// </summary>
public static class TreeHighlight
{
    public static readonly DependencyProperty CurrentNodeProperty =
        DependencyProperty.RegisterAttached("CurrentNode", typeof(JsonTreeNode), typeof(TreeHighlight), new PropertyMetadata(null, OnCurrentNodeChanged));

    static readonly DependencyProperty IsSubscribedProperty =
        DependencyProperty.RegisterAttached("IsSubscribed", typeof(bool), typeof(TreeHighlight), new PropertyMetadata(false));

    public static JsonTreeNode? GetCurrentNode(DependencyObject d) => (JsonTreeNode?)d.GetValue(CurrentNodeProperty);
    public static void SetCurrentNode(DependencyObject d, JsonTreeNode? value) => d.SetValue(CurrentNodeProperty, value);

    static void OnCurrentNodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TreeView tree) return;
        if (!(bool)tree.GetValue(IsSubscribedProperty))
        {
            tree.SetValue(IsSubscribedProperty, true);
            tree.IsVisibleChanged += (_, _) =>
            {
                if (tree.IsVisible)
                    tree.Dispatcher.BeginInvoke(() => Apply(tree, GetCurrentNode(tree)), DispatcherPriority.Loaded);
            };
        }
        tree.Dispatcher.BeginInvoke(() => Apply(tree, GetCurrentNode(tree)), DispatcherPriority.Loaded);
    }

    static void Apply(TreeView tree, JsonTreeNode? node)
    {
        if (node == null || !tree.IsVisible) return;

        var path = new List<JsonTreeNode>();
        for (var curr = node; curr != null; curr = curr.Parent)
            path.Add(curr);
        path.Reverse();

        ItemsControl current = tree;
        TreeViewItem? targetItem = null;

        foreach (var item in path)
        {
            current.UpdateLayout();
            if (current.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem tvi)
            {
                current.ApplyTemplate();
                current.UpdateLayout();
                tvi = current.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
                if (tvi == null) return;
            }
            targetItem = tvi;
            current = tvi;
        }

        targetItem?.BringIntoView();
    }
}
