using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Headless UI tests for Phase 5.3 Step 3.3: Collections tree and history in Avalonia (RQ-5.3.3.1 through RQ-5.3.3.8).
/// </summary>
public class CollectionsTreeTests
{
    static (MainWindow Window, MainViewModel Vm) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Collections_tree_renders_collections_folders_requests_and_saved_responses()
    {
        var (window, vm) = Shown();
        var tree = window.FindControl<TreeView>("CollectionsTree")!;

        var col = new Collection { Name = "Users API", SharedId = "shared-col-1" };
        var folder = col.AddFolder("Admin");
        var req1 = new RequestDef { Name = "Get Users", Method = "GET", Url = "https://api.example.com/users" };
        var req2 = new RequestDef { Name = "Create User", Method = "POST", Url = "https://api.example.com/users" };
        var example = new SavedResponse { Name = "200 OK Example", Status = 200, Reason = "OK" };
        req1.SavedResponses.Add(example);

        col.Requests.Add(req1);
        col.Requests.Add(req2);
        col.MoveRequest(req2, folder);

        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        Assert.Single(vm.Collections.VisibleItems);
        Assert.Same(col, vm.Collections.VisibleItems[0]);
        Assert.True(col.IsShared);

        // Collection has folder and req1 as children
        Assert.Equal(2, col.Children.Count);
        Assert.Contains(folder, col.Children);
        Assert.Contains(req1, col.Children);

        // Folder has req2 as child
        Assert.Single(folder.Children);
        Assert.Contains(req2, folder.Children);

        // req1 has saved response
        Assert.Single(req1.SavedResponses);
        Assert.Same(example, req1.SavedResponses[0]);

        // MethodBrush converter checks
        Assert.NotNull(MethodBrush.Instance.Convert("GET", typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(MethodBrush.Instance.Convert("POST", typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture));

        window.Close();
    }

    [AvaloniaFact]
    public void Selecting_request_opens_tab_and_selecting_saved_response_opens_example_tab()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Payments" };
        var req = new RequestDef { Name = "Charge", Method = "POST", Url = "https://api.example.com/charge" };
        var example = new SavedResponse { Name = "Success", Status = 200, Reason = "OK" };
        req.SavedResponses.Add(example);
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        var initialTabCount = vm.Tabs.Items.Count;

        // Select the request -> opens tab
        vm.Collections.OnSelectionChanged(req);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(initialTabCount + 1, vm.Tabs.Items.Count);
        Assert.Same(req, vm.Tabs.Selected.Origin);

        // Select the example -> opens example tab
        vm.Collections.OnSelectionChanged(example);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(initialTabCount + 2, vm.Tabs.Items.Count);
        Assert.Same(example, vm.Tabs.Selected.Example);
        Assert.Same(req, vm.Tabs.Selected.Origin);

        window.Close();
    }

    [AvaloniaFact]
    public void Filter_filters_requests_expands_matches_and_clears_on_esc()
    {
        var (window, vm) = Shown();
        var filterBox = window.FindControl<TextBox>("FilterBox")!;
        var clearFilterButton = window.FindControl<Button>("ClearFilterButton")!;
        var filterSummary = window.FindControl<TextBlock>("FilterSummary")!;

        var col1 = new Collection { Name = "Users", IsExpanded = false };
        var req1 = new RequestDef { Name = "List Users", Method = "GET" };
        col1.Requests.Add(req1);

        var col2 = new Collection { Name = "Orders", IsExpanded = false };
        var req2 = new RequestDef { Name = "Get Order Details", Method = "GET" };
        col2.Requests.Add(req2);

        vm.Collections.Items.Add(col1);
        vm.Collections.Items.Add(col2);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Collections.VisibleItems.Count);
        Assert.False(clearFilterButton.IsVisible);
        Assert.False(filterSummary.IsVisible);

        // Type filter "user"
        filterBox.Text = "user";
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.Collections.IsFiltering);
        Assert.Equal(1, vm.Collections.MatchCount);
        Assert.Single(vm.Collections.VisibleItems);
        Assert.Same(col1, vm.Collections.VisibleItems[0]);
        Assert.True(col1.IsExpanded, "Matching collection should be expanded");
        Assert.True(clearFilterButton.IsVisible);
        Assert.True(filterSummary.IsVisible);
        Assert.Contains("1 matching request", filterSummary.Text);

        // Esc key clears filter
        filterBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.Collections.IsFiltering);
        Assert.Equal("", filterBox.Text);
        Assert.Equal(2, vm.Collections.VisibleItems.Count);
        Assert.False(clearFilterButton.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public void Empty_states_show_when_no_collections_or_when_filter_matches_zero()
    {
        var (window, vm) = Shown();
        var emptyCollections = window.FindControl<StackPanel>("CollectionsEmptyState")!;
        var emptyFilter = window.FindControl<StackPanel>("CollectionsFilterEmptyState")!;
        var emptyHistory = window.FindControl<StackPanel>("HistoryEmptyState")!;

        // Initially no collections and no history
        Assert.True(emptyCollections.IsVisible, "Collections empty state should be visible when Items is empty");
        Assert.False(emptyFilter.IsVisible);
        Assert.True(emptyHistory.IsVisible, "History empty state should be visible when history is empty");

        // Add a collection
        var col = new Collection { Name = "API" };
        col.Requests.Add(new RequestDef { Name = "Health Check", Method = "GET" });
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        Assert.False(emptyCollections.IsVisible, "Collections empty state should hide when an item exists");
        Assert.False(emptyFilter.IsVisible);

        // Filter for nonexistent request
        vm.Collections.Filter = "NonExistent";
        Dispatcher.UIThread.RunJobs();

        Assert.False(emptyCollections.IsVisible);
        Assert.True(emptyFilter.IsVisible, "Filter empty state should show when filter matches 0");

        // Clear filter
        var clearBtn = window.FindControl<Button>("EmptyClearFilterButton")!;
        Click(clearBtn);

        Assert.False(emptyFilter.IsVisible);
        Assert.False(emptyCollections.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public void Context_menus_are_prepared_for_each_node_type()
    {
        var (window, vm) = Shown();

        var col = new Collection { Name = "Shop" };
        var folder = col.AddFolder("Cart");
        var req = new RequestDef { Name = "Add Item", Method = "POST" };
        var example = new SavedResponse { Name = "Success" };
        req.SavedResponses.Add(example);
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        // Check context menus for all node types
        var colMenu = window.Sidebar.NodeContextMenu(col);
        Assert.NotNull(colMenu);
        var colHeaders = colMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Assert.Contains("New folder", colHeaders);
        Assert.Contains("Rename", colHeaders);
        Assert.Contains("Duplicate", colHeaders);
        Assert.Contains("Sort requests", colHeaders);
        Assert.DoesNotContain("Auth, scripts, variables...", colHeaders);
        Assert.Contains("Share", colHeaders);
        Assert.Contains("Export", colHeaders);
        Assert.Contains("Delete", colHeaders);

        var folderMenu = window.Sidebar.NodeContextMenu(folder);
        Assert.NotNull(folderMenu);
        var folderHeaders = folderMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Assert.Contains("New folder", folderHeaders);
        Assert.Contains("Rename", folderHeaders);
        Assert.Contains("Duplicate", folderHeaders);
        Assert.Contains("Move to", folderHeaders);
        Assert.DoesNotContain("Auth and scripts...", folderHeaders);
        Assert.Contains("Delete", folderHeaders);

        var reqMenu = window.Sidebar.NodeContextMenu(req);
        Assert.NotNull(reqMenu);
        var reqHeaders = reqMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Assert.Contains("Rename", reqHeaders);
        Assert.Contains("Duplicate", reqHeaders);
        Assert.Contains("Move to", reqHeaders);
        Assert.Contains("Delete", reqHeaders);

        var exampleMenu = window.Sidebar.NodeContextMenu(example);
        Assert.NotNull(exampleMenu);
        var exHeaders = exampleMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Assert.Contains("Rename", exHeaders);
        Assert.Contains("Delete", exHeaders);

        window.Close();
    }

    [AvaloniaFact]   // QA-070: the tree's own items carry their node's menu at every depth, not only the collections
    public void Right_click_menu_of_each_tree_item_is_its_own_nodes()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Shop", IsExpanded = true };
        var folder = col.AddFolder("Cart");
        folder.IsExpanded = true;
        var top = new RequestDef { Name = "List", Method = "GET" };
        var nested = new RequestDef { Name = "Add Item", Method = "POST" };
        nested.SavedResponses.Add(new SavedResponse { Name = "Success" });
        col.Requests.Add(top);
        col.Requests.Add(nested);
        col.MoveRequest(nested, folder);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        var tree = window.FindControl<TreeView>("CollectionsTree")!;
        TreeViewItem Item(object node) => tree.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.DataContext == node);
        string[] Menu(object node) => Item(node).ContextMenu!.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Item(nested).IsExpanded = true;   // shows its saved example
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("Share", Menu(col));
        Assert.Contains("Move to", Menu(folder));
        Assert.DoesNotContain("Share", Menu(folder));
        foreach (var request in new[] { top, nested })
        {
            Assert.Contains("Move to", Menu(request));
            Assert.DoesNotContain("Share", Menu(request));
        }
        Assert.DoesNotContain("Move to", Menu(nested.SavedResponses[0]));

        window.Close();
    }

    [AvaloniaFact]
    public void Delete_collection_dialog_requires_typing_exact_name_to_confirm()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Production API" };
        vm.Collections.Items.Add(col);
        vm.Collections.Selected = col;

        TextPromptDialog Open()
        {
            vm.Collections.DeleteCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            return Assert.IsType<TextPromptDialog>(Assert.Single(window.OwnedWindows));
        }
        static T Named<T>(TextPromptDialog dialog, string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        var dialog = Open();
        var input = Named<TextBox>(dialog, "PromptInput");
        var error = Named<TextBlock>(dialog, "PromptError");
        var delete = Named<Button>(dialog, "OkButton");
        Assert.Equal("Delete", delete.Content);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text!.StartsWith("This will permanently delete the collection \"Production API\""));
        Assert.False(error.IsVisible);

        // A blank or wrong name deletes nothing: the dialog stays open and says why
        foreach (var (text, message) in new[] { (null, "Collection name is required."), ("", "Collection name is required."), ("prod", "The name does not match the collection name."),
            ("production api", "The name does not match the collection name."), ("Production API ", "The name does not match the collection name.") })
        {
            input.Text = text;
            Dispatcher.UIThread.RunJobs();
            Click(delete);
            Assert.True(dialog.IsVisible);
            Assert.Contains(col, vm.Collections.Items);
            Assert.True(error.IsVisible);
            Assert.Equal(message, error.Text);
        }

        // Typing clears the error; Cancel deletes nothing, even with the right name
        input.Text = "Production API";
        Dispatcher.UIThread.RunJobs();
        Assert.False(error.IsVisible);
        Click(Named<Button>(dialog, "CancelButton"));
        Assert.Empty(window.OwnedWindows);
        Assert.Contains(col, vm.Collections.Items);

        dialog = Open();
        Named<TextBox>(dialog, "PromptInput").Text = "Production API";
        Click(Named<Button>(dialog, "OkButton"));
        Assert.Empty(window.OwnedWindows);
        Assert.DoesNotContain(col, vm.Collections.Items);

        window.Close();
    }

    [AvaloniaFact]
    public void Delete_collection_confirms_via_dialog_and_removes_from_tree()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Old API" };
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        Assert.Single(vm.Collections.Items);

        // Fast-path confirm delete without showing modal dialog
        vm.Collections.ConfirmDeleteCollection = c => Task.FromResult<string?>(c.Name);
        vm.Collections.Selected = col;
        vm.Collections.DeleteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(vm.Collections.Items);

        window.Close();
    }

    [AvaloniaFact]
    public void Delete_folder_prompts_confirmation_when_non_empty()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "API" };
        var folder = col.AddFolder("V1");
        var req = new RequestDef { Name = "Endpoint", Method = "GET" };
        col.Requests.Add(req);
        col.MoveRequest(req, folder);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        bool askedConfirmation = false;
        vm.Collections.ConfirmDeleteFolder = (f, count) =>
        {
            askedConfirmation = true;
            Assert.Same(folder, f);
            Assert.Equal(1, count);
            return Task.FromResult(true);
        };

        vm.Collections.Selected = folder;
        vm.Collections.DeleteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(askedConfirmation);
        Assert.Empty(col.Folders);
        Assert.Empty(col.Requests);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Delete_request_asks_first_and_keeps_it_until_confirmed()   // #47
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "API" };
        var req = new RequestDef { Name = "Endpoint", Method = "GET" };
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        foreach (var (answer, kept) in new[] { ("NoButton", true), ("YesButton", false) })
        {
            vm.Collections.Selected = req;
            vm.Collections.DeleteCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var question = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Contains("Delete the request \"Endpoint\"", question.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            Click(question.GetVisualDescendants().OfType<Button>().First(b => b.Name == answer));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(kept, col.Requests.Contains(req));
        }
        window.Close();
    }

    [AvaloniaFact]
    public void Drag_and_drop_reorders_and_moves_requests_and_folders()
    {
        var (window, vm) = Shown();

        var col1 = new Collection { Name = "Source Col" };
        var folder = col1.AddFolder("Target Folder");
        var req1 = new RequestDef { Name = "Request 1", Method = "GET" };
        var req2 = new RequestDef { Name = "Request 2", Method = "POST" };
        col1.Requests.Add(req1);
        col1.Requests.Add(req2);

        var col2 = new Collection { Name = "Dest Col" };
        vm.Collections.Items.Add(col1);
        vm.Collections.Items.Add(col2);
        Dispatcher.UIThread.RunJobs();

        // 1. Move req1 into folder
        Assert.True(vm.Collections.CanDrop(req1, folder));
        Assert.True(vm.Collections.TryDrop(req1, folder));
        Assert.Equal(folder.Id, req1.FolderId);

        // 2. Move req1 from col1 into col2
        Assert.True(vm.Collections.CanDrop(req1, col2));
        Assert.True(vm.Collections.TryDrop(req1, col2));
        Assert.Contains(req1, col2.Requests);
        Assert.DoesNotContain(req1, col1.Requests);
        Assert.Null(req1.FolderId);

        // 3. Move folder to root (folder move within collection)
        Assert.True(vm.Collections.CanDrop(folder, col1));

        window.Close();
    }

    [AvaloniaFact]
    public void Sort_requests_sorts_by_name_and_method()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Sort Col" };
        var r1 = new RequestDef { Name = "Zeta", Method = "POST" };
        var r2 = new RequestDef { Name = "Alpha", Method = "GET" };
        var r3 = new RequestDef { Name = "Beta", Method = "DELETE" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);
        col.Requests.Add(r3);
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        vm.Collections.Selected = col;

        // Sort Name Ascending
        vm.Collections.SortCommand.Execute(RequestSort.NameAscending);
        Assert.Equal(["Alpha", "Beta", "Zeta"], col.Requests.Select(r => r.Name));

        // Sort Name Descending
        vm.Collections.SortCommand.Execute(RequestSort.NameDescending);
        Assert.Equal(["Zeta", "Beta", "Alpha"], col.Requests.Select(r => r.Name));

        // Sort By Method (standard order: GET, POST, PUT, PATCH, DELETE)
        vm.Collections.SortCommand.Execute(RequestSort.Method);
        Assert.Equal(["GET", "POST", "DELETE"], col.Requests.Select(r => r.Method));

        window.Close();
    }

    [AvaloniaFact]
    public void Sidebar_new_menu_populates_folder_in_collection_options()
    {
        var (window, vm) = Shown();
        var button = window.FindControl<Button>("SidebarNewButton")!;
        var flyout = (MenuFlyout)button.Flyout!;

        var col1 = new Collection { Name = "Frontend API" };
        var col2 = new Collection { Name = "Backend API" };
        vm.Collections.Items.Add(col1);
        vm.Collections.Items.Add(col2);
        Dispatcher.UIThread.RunJobs();

        var folderItem = flyout.Items.OfType<MenuItem>().Single(i => i.Name == "NewFolderMenuItem");
        Assert.True(folderItem.IsEnabled);
        var subHeaders = folderItem.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToArray();
        Assert.Equal(["Frontend API", "Backend API"], subHeaders);
        Assert.IsType<Separator>(flyout.Items[^2]);
        Assert.Equal("Import", ((MenuItem)flyout.Items[^1]!).Header);

        window.Close();
    }

    [AvaloniaFact]
    public void History_tab_displays_sent_requests_and_opens_in_tab()
    {
        var (window, vm) = Shown();
        var historyList = window.FindControl<ListBox>("HistoryList")!;
        var emptyHistory = window.FindControl<StackPanel>("HistoryEmptyState")!;

        Assert.True(emptyHistory.IsVisible);

        var sent1 = new RequestDef { Name = "GET Users", Method = "GET", Url = "https://httpbin.org/get" };
        var sent2 = new RequestDef { Name = "POST Login", Method = "POST", Url = "https://httpbin.org/post" };

        vm.History.Add(sent1);
        vm.History.Add(sent2);
        Dispatcher.UIThread.RunJobs();

        Assert.False(emptyHistory.IsVisible);
        Assert.Equal(2, vm.History.Items.Count);
        // Newest first
        Assert.Same(sent2, vm.History.Items[0]);
        Assert.Same(sent1, vm.History.Items[1]);

        var tabCountBefore = vm.Tabs.Items.Count;

        // Selecting a history item opens it in a new tab
        historyList.SelectedItem = sent2;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(tabCountBefore + 1, vm.Tabs.Items.Count);
        Assert.Equal("https://httpbin.org/post", vm.Tabs.Selected.Editor.Url);

        window.Close();
    }

    [AvaloniaFact]
    public void Parent_settings_tab_edits_auth_scripts_and_collection_variables()
    {
        var (window, vm) = Shown();
        var col = new Collection { Name = "Secure API" };
        vm.Collections.Items.Add(col);
        Dispatcher.UIThread.RunJobs();

        vm.Collections.OnSelectionChanged(col); // selecting a collection opens its settings tab
        var view = window.FindControl<ParentSettingsView>("ParentSettingsTabView")!;
        Dispatcher.UIThread.RunJobs();

        // Check tabs exist
        var tabs = view.FindControl<TabControl>("SettingsTabs")!;
        Assert.Equal(4, tabs.Items.Count); // Auth, Pre-request, Post-response, Variables

        var preBox = view.FindControl<CodeEditor>("ParentPreRequestBox")!;
        var postBox = view.FindControl<CodeEditor>("ParentPostResponseBox")!;
        var varsGrid = view.FindControl<VariablesGrid>("ParentVariables")!;

        Assert.NotNull(preBox);
        Assert.NotNull(postBox);
        Assert.NotNull(varsGrid);

        // Edit scripts
        preBox.TextBinding = "gm.environment.set('token', 'abc');";
        postBox.TextBinding = "gm.test('Status is 200', () => pm.response.to.have.status(200));";

        // Add a variable
        varsGrid.ItemsSource!.Add(new Variable { Key = "baseUrl", Value = "https://api.example.com", Enabled = true });

        // Edits go straight to the collection
        ((AuthDef)view.FindControl<AuthEditor>("ParentAuth")!.DataContext!).Type = AuthType.Bearer;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(AuthType.Bearer, col.Auth!.Type);
        Assert.Equal("gm.environment.set('token', 'abc');", col.PreRequestScript);
        Assert.Equal("gm.test('Status is 200', () => pm.response.to.have.status(200));", col.PostResponseScript);
        Assert.Single(col.Variables);
        Assert.Equal("baseUrl", col.Variables[0].Key);
        Assert.Equal("https://api.example.com", col.Variables[0].Value);

        window.Close();
    }
}
