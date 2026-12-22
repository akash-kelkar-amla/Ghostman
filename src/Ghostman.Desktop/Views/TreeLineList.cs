using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Ghostman.Core.Http;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A tree as a virtualized list of its visible lines (the JSON response's <c>TreeRows</c>, the GraphQL schema explorer's <c>Rows</c>): only the
/// lines on screen get a container, where a TreeView made one for each of up to 5,000 nodes and froze for seconds (#214).
/// Keyboard and screen readers still get a tree: Left/Right collapse and expand, and each line is a tree item.
/// </summary>
public sealed class TreeLineList : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new TreeLineRow();
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<TreeLineRow>(item, out recycleKey);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (SelectedItem is ITreeLine node && e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Space when node is GraphQLExplorerNode { CanCheck: true } check:
                    check.IsChecked = !check.IsChecked;
                    e.Handled = true;
                    return;
                case Key.Right when node.HasChildren && !node.IsExpanded:
                case Key.Left when node.IsExpanded:
                case Key.Enter or Key.Space when node.HasChildren:
                    node.IsExpanded = !node.IsExpanded;
                    e.Handled = true;
                    return;
                case Key.Right when node.IsExpanded && node.FirstChild is { } first:
                    Select(first);
                    e.Handled = true;
                    return;
                case Key.Left when node.Parent != null:
                    Select(node.Parent);
                    e.Handled = true;
                    return;
            }
        }
        base.OnKeyDown(e);
    }

    void Select(ITreeLine node)
    {
        SelectedItem = node;
        ScrollIntoView(node);
        ContainerFromItem(node)?.Focus(NavigationMethod.Directional);
    }

    sealed class Peer(TreeLineList owner) : SelectingItemsControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;
    }
}

/// <summary>One line of <see cref="TreeLineList"/>: a tree item that expands and collapses its node.</summary>
public sealed class TreeLineRow : ListBoxItem
{
    protected override Type StyleKeyOverride => typeof(ListBoxItem);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(TreeLineRow owner) : ListItemAutomationPeer(owner), IExpandCollapseProvider
    {
        ITreeLine? Node => owner.DataContext as ITreeLine;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;
        protected override string? GetNameCore() => Node?.Display ?? base.GetNameCore();

        public ExpandCollapseState ExpandCollapseState =>
            Node is not { HasChildren: true } n ? ExpandCollapseState.LeafNode : n.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public bool ShowsMenu => false;
        public void Expand() { if (Node is { } n) n.IsExpanded = true; }
        public void Collapse() { if (Node is { } n) n.IsExpanded = false; }
    }
}

/// <summary>Indents a tree line by its node's depth.</summary>
public sealed class TreeIndentConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness(value is int depth ? depth * 16 : 0, 0, 0, 0);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
