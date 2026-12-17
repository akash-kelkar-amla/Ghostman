using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class DocumentationViewTests
{
    [AvaloniaFact]
    public void Collection_folder_and_request_context_menus_have_documentation_items_and_open_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Payments", Documentation = "Payments overview." };
        var folder = col.AddFolder("Refunds");
        folder.Documentation = "Refunds overview.";
        var req = new RequestDef { Name = "Create Refund", Method = "POST", Url = "http://x.test/refund", FolderId = folder.Id, Documentation = "Creates a refund." };
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);

        window.Show();

        var colMenu = window.Sidebar.NodeContextMenu(col);
        Assert.Contains(colMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "View documentation");
        Assert.Contains(colMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Generate documentation...");

        var folderMenu = window.Sidebar.NodeContextMenu(folder);
        Assert.Contains(folderMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "View documentation");
        Assert.Contains(folderMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Generate documentation...");

        var reqMenu = window.Sidebar.NodeContextMenu(req);
        Assert.Contains(reqMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Generate documentation");

        vm.Collections.Selected = col;
        vm.Collections.ViewDocumentationCommand.Execute(null);

        Assert.True(vm.Tabs.Selected.IsDocumentation);
        var docsView = window.FindControl<DocumentationView>("DocumentationTabView")!;
        Assert.True(docsView.IsVisible);
        var markdownView = docsView.FindControl<MarkdownView>("ComposedMarkdownPreview")!;
        Assert.Contains("Payments overview.", markdownView.Markdown);
        Assert.Contains("Refunds overview.", markdownView.Markdown);
        Assert.Contains("Creates a refund.", markdownView.Markdown);

        window.Close();
    }

    [AvaloniaFact]
    public void Request_workspace_exposes_Docs_tab_and_preview_toggle()
    {
        var window = TestShell.NewWindow(out var vm);
        vm.Tabs.Selected.Editor.Load(new RequestDef { Name = "Ping", Method = "GET", Url = "http://x.test/ping", Documentation = "Health check." });
        window.Show();

        var docsTab = window.FindControl<TabItem>("RequestDocsTab")!;
        Assert.NotNull(docsTab);
        docsTab.IsSelected = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var editorBox = window.FindControl<TextBox>("RequestDocsEditorBox")!;
        Assert.Equal("Health check.", editorBox.Text);

        vm.Tabs.Selected.Editor.ToggleDocsPreviewCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Tabs.Selected.Editor.IsDocsPreview);
        var preview = window.FindControl<MarkdownView>("RequestDocsPreview")!;
        Assert.Contains("Health check.", preview.Markdown);

        window.Close();
    }
}
