using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
            if (Realize(current, item) is not { } tvi) return;
            targetItem = tvi;
            current = tvi;
        }

        targetItem?.BringIntoView();
    }

    // The container of `item` under `parent`. The tree is virtualized (#182): a row off screen has no container
    // until its panel scrolls it into existence.
    static TreeViewItem? Realize(ItemsControl parent, object item)
    {
        parent.ApplyTemplate();
        parent.UpdateLayout();
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem found) return found;
        if (ItemsHost(parent) is VirtualizingStackPanel panel && parent.Items.IndexOf(item) is >= 0 and var index)
        {
            panel.BringIndexIntoViewPublic(index);
            parent.UpdateLayout();
        }
        return parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
    }

    static Panel? ItemsHost(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ItemsPresenter presenter)
                return VisualTreeHelper.GetChildrenCount(presenter) > 0 ? VisualTreeHelper.GetChild(presenter, 0) as Panel : null;
            if (ItemsHost(child) is { } found) return found;
        }
        return null;
    }
}
