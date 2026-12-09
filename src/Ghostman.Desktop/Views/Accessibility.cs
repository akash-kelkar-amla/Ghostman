using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Views;

// What screen readers and UI Automation see where Avalonia's own peers fall short (#185, ADR 0061 decision 6).

/// <summary>
/// A code editor as a Document with its text: AvaloniaEdit's editor has no automation peer, so the request body, the
/// scripts and the response were invisible to screen readers. A change of text is announced, so a new response is read.
/// </summary>
sealed class CodeEditorAutomationPeer(CodeEditor owner) : ControlAutomationPeer(owner), IValueProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;

    public string? Value => owner.IsReadOnly ? owner.TextBinding ?? owner.Text : owner.Text; // read-only: without display line breaks
    public bool IsReadOnly => owner.IsReadOnly;
    public void SetValue(string? value) { if (!owner.IsReadOnly) owner.Text = value ?? ""; }

    public void RaiseTextChanged(string? before, string? after) => RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, before, after);
}

/// <summary>A masked text box (the Basic password) that never gives its text to UI Automation, as WPF's PasswordBox.</summary>
public sealed class PasswordTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox); // keep the TextBox look (ADR 0058, lessons)
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(PasswordTextBox owner) : TextBoxAutomationPeer(owner), IValueProvider
    {
        string? IValueProvider.Value => ""; // typing still works: SetValue goes to the box
    }
}

/// <summary>
/// A tree whose items can be read, expanded and selected through UI Automation. Avalonia's tree item peer offers only
/// scrolling, and its name came from the child text blocks; this one names the item after its collection, folder,
/// request, example or JSON node.
/// </summary>
public sealed class AccessibleTreeView : TreeView
{
    protected override Type StyleKeyOverride => typeof(TreeView);
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new AccessibleTreeViewItem();
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<AccessibleTreeViewItem>(item, out recycleKey);
}

public sealed class AccessibleTreeViewItem : TreeViewItem
{
    protected override Type StyleKeyOverride => typeof(TreeViewItem);
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new AccessibleTreeViewItem();
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<AccessibleTreeViewItem>(item, out recycleKey);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>What a screen reader says for a tree item.</summary>
    internal static string NameOf(object? item) => item switch
    {
        Collection c => c.Name,
        Folder f => $"Folder {f.Name}",
        RequestDef r => $"{r.Method} {r.Name}",
        SavedResponse s => $"Example {s.Name}",
        Ghostman.Core.Http.JsonTreeNode n => n.Display,
        _ => item?.ToString() ?? "",
    };

    sealed class Peer(AccessibleTreeViewItem owner) : TreeViewItemAutomationPeer(owner), IExpandCollapseProvider, ISelectionItemProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;
        protected override string? GetNameCore() => AutomationProperties.GetName(owner) is { Length: > 0 } set ? set : NameOf(owner.DataContext);

        public ExpandCollapseState ExpandCollapseState =>
            owner.ItemCount == 0 ? ExpandCollapseState.LeafNode : owner.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public bool ShowsMenu => false;
        public void Expand() => owner.IsExpanded = true;
        public void Collapse() => owner.IsExpanded = false;

        public bool IsSelected => owner.IsSelected;
        public ISelectionProvider? SelectionContainer => null;
        public void Select() => owner.IsSelected = true;
        public void AddToSelection() => owner.IsSelected = true;
        public void RemoveFromSelection() => owner.IsSelected = false;
    }
}
