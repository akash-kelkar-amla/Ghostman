using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>#185: what screen readers and UI Automation get from the editors, the trees and the masked password.</summary>
public class AccessibilityTests
{
    static (MainWindow Window, MainViewModel Vm) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static AutomationPeer Peer(Control c) => ControlAutomationPeer.CreatePeerForElement(c);

    [AvaloniaFact]
    public void Code_editors_are_named_documents_with_their_text_and_the_response_is_read_only()
    {
        var (window, vm) = Shown();
        vm.Response.Show(new ResponseResult(200, "OK", 5, 20, "", "{\"answer\":42}", null));
        Dispatcher.UIThread.RunJobs();

        var body = Peer(window.FindControl<CodeEditor>("RawBodyBox")!);
        Assert.Equal(AutomationControlType.Document, body.GetAutomationControlType());
        Assert.Equal("Request body", body.GetName());
        Assert.True(body.IsControlElement());
        Assert.Equal(vm.Editor.Body, ((IValueProvider)body).Value);

        foreach (var (name, label) in new[] { ("PreRequestScriptBox", "Pre-request script"), ("PostResponseScriptBox", "Post-response script") })
            Assert.Equal(label, Peer(window.FindControl<CodeEditor>(name)!).GetName());

        var response = (IValueProvider)Peer(window.FindControl<CodeEditor>("ResponseBody")!);
        Assert.Contains("\"answer\"", response.Value);
        Assert.True(response.IsReadOnly);
        window.Close();
    }

    [AvaloniaFact]
    public void Collection_tree_items_are_named_and_can_be_expanded_and_selected()
    {
        var (window, vm) = Shown();
        var collection = new Collection { Name = "Shop" };
        collection.Requests.Add(new RequestDef { Name = "users", Method = "GET", Url = "https://x.test/users" });
        vm.Collections.Items.Add(collection);
        Dispatcher.UIThread.RunJobs();
        var tree = window.FindControl<TreeView>("CollectionsTree")!;
        tree.UpdateLayout();

        var item = (AccessibleTreeViewItem)tree.ContainerFromIndex(0)!;
        var peer = Peer(item);
        Assert.Equal("Shop", peer.GetName());
        Assert.Equal(AutomationControlType.TreeItem, peer.GetAutomationControlType());

        ((IExpandCollapseProvider)peer).Collapse();
        Assert.Equal(ExpandCollapseState.Collapsed, ((IExpandCollapseProvider)peer).ExpandCollapseState);
        ((IExpandCollapseProvider)peer).Expand();
        Dispatcher.UIThread.RunJobs();
        Assert.True(item.IsExpanded);

        item.UpdateLayout();
        var request = Peer((Control)item.ContainerFromIndex(0)!);
        Assert.Equal("GET users", request.GetName());
        ((ISelectionItemProvider)request).Select();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(collection.Requests[0], tree.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public void Method_url_and_request_tabs_have_screen_reader_names()   // #46
    {
        var (window, vm) = Shown();
        vm.Tabs.Selected.Editor.Url = "http://x.test";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Method", Peer(window.FindControl<ComboBox>("MethodPicker")!).GetName());
        Assert.Equal("URL", Peer(window.FindControl<Control>("UrlBox")!).GetName());
        var strip = window.FindControl<ListBox>("TabStrip")!;
        strip.UpdateLayout();
        Assert.Equal("GET http://x.test", Peer((Control)strip.ContainerFromItem(vm.Tabs.Selected)!).GetName());
        window.Close();
    }

    [AvaloniaFact]
    public void The_masked_password_never_gives_its_text_to_ui_automation()
    {
        var (window, vm) = Shown();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 2; // Authorization
        Dispatcher.UIThread.RunJobs();
        var auth = window.FindControl<AuthEditor>("RequestAuth")!;
        auth.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "AuthTypePicker").SelectedItem = AuthType.Basic;
        Dispatcher.UIThread.RunJobs();
        var masked = auth.GetVisualDescendants().OfType<PasswordTextBox>().Single(b => b.Name == "AuthPassMasked");
        masked.Text = "pw-CANARY";

        var value = (IValueProvider)Peer(masked);
        Assert.Equal("", value.Value);

        value.SetValue("typed-by-a-tool"); // a tool or screen reader can still type a password
        Assert.Equal("typed-by-a-tool", vm.Editor.Auth.Pass);
        window.Close();
    }

    // #214: the JSON tree is a virtualized list, but a screen reader and the keyboard still get a tree.
    [AvaloniaFact]
    public void Json_tree_lines_are_tree_items_that_expand_by_peer_and_keyboard()
    {
        var (window, vm) = Shown();
        var json = "{\"user\":{\"id\":1,\"tags\":[\"a\"]}}";
        vm.Response.Show(new ResponseResult(200, "OK", 5, json.Length, "Content-Type: application/json", json, null));
        vm.Response.ViewMode = ResponseView.Tree;
        Dispatcher.UIThread.RunJobs();
        var list = window.FindControl<JsonTreeList>("ResponseTree")!;
        list.UpdateLayout();
        Assert.Equal(AutomationControlType.Tree, Peer(list).GetAutomationControlType());

        var tags = vm.Response.JsonTree[0].Children[0].Children[1];
        var row = (JsonTreeRow)list.ContainerFromItem(tags)!;
        var peer = Peer(row);
        Assert.Equal("tags [1]", peer.GetName());
        Assert.Equal(AutomationControlType.TreeItem, peer.GetAutomationControlType());
        Assert.Equal(ExpandCollapseState.Collapsed, ((IExpandCollapseProvider)peer).ExpandCollapseState);
        ((IExpandCollapseProvider)peer).Expand();
        Assert.True(tags.IsExpanded);
        Assert.Contains(tags.Children[0], vm.Response.TreeRows);

        list.SelectedItem = tags;
        list.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Assert.False(tags.IsExpanded);
        list.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Assert.Same(tags.Parent, list.SelectedItem);   // Left on a collapsed line goes to its parent
        window.Close();
    }

    // #219: the Tests and Console tabs carry their counts; the tab strip, the collections tree and the Save dialog's inputs have names.
    [AvaloniaFact]
    public void Count_tabs_lists_and_save_dialog_inputs_have_names()
    {
        var (window, vm) = Shown();
        string Name(string control) => AutomationProperties.GetName(window.FindControl<Control>(control)!) ?? "";

        Assert.Equal("Request tabs", Name("TabStrip"));
        Assert.Equal("Collections", Name("CollectionsTree"));
        Assert.Equal("Test Results tab", Name("TestResultsTab"));

        var post = new Ghostman.Core.Scripting.ScriptReport();
        post.Tests.Add(new("ok", true, null));
        post.Console.Add(new("log", "hi"));
        vm.Response.ShowScripts(null, post);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Test Results (1/1) tab", Name("TestResultsTab"));
        Assert.Equal("Console (1) tab", Name("ConsoleTab"));

        var dialog = new SaveRequestDialog(new SaveRequestViewModel([new Collection { Name = "C" }], null, "R"));
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Request name", "Collection", "Folder", "New collection name"],
            new[] { "NameBox", "CollectionList", "FolderPicker", "NewCollectionBox" }.Select(n => AutomationProperties.GetName(dialog.GetVisualDescendants().OfType<Control>().First(c => c.Name == n))));
        dialog.Close();
    }
}
