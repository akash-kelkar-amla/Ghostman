using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class AiTestRunnerViewTests
{
    [AvaloniaFact]
    public void Console_rows_of_both_runners_show_the_level_and_the_text()
    {
        var template = (Avalonia.Controls.Templates.IDataTemplate)Avalonia.Application.Current!.FindResource("RunnerConsoleRow")!;
        var line = new Ghostman.Core.Scripting.ConsoleLine("warn", "slow answer");
        var row = template.Build(line)!;
        row.DataContext = line;
        var window = new Window { Content = row };
        window.Show();

        Assert.Equal(["warn", "slow answer"], row.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
        window.Close();
    }

    [AvaloniaFact]
    public void Collection_folder_and_request_context_menus_have_ai_test_items_and_open_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Orders" };
        var folder = col.AddFolder("Checkout");
        var req = new RequestDef
        {
            Name = "Create Order",
            Method = "POST",
            Url = "http://x.test/orders",
            FolderId = folder.Id,
            PostResponseScript = "gm.test('ok', function () {});",
        };
        col.Requests.Add(req);
        vm.Collections.Items.Add(col);

        window.Show();

        var colMenu = window.Sidebar.NodeContextMenu(col);
        Assert.Contains(colMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Test generator & runner");

        var folderMenu = window.Sidebar.NodeContextMenu(folder);
        Assert.Contains(folderMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Test generator & runner");

        var reqMenu = window.Sidebar.NodeContextMenu(req);
        Assert.Contains(reqMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Generate tests");

        vm.Collections.Selected = col;
        vm.Collections.OpenAiTestRunnerCommand.Execute(null);

        Assert.True(vm.Tabs.Selected.IsAiTestRunner);
        var runnerView = window.FindControl<AiTestRunnerView>("AiTestRunnerTabView")!;
        Assert.True(runnerView.IsVisible);

        var scopeLabel = runnerView.FindControl<TextBlock>("AiTestScopeLabel")!;
        Assert.Equal("Collection: Orders", scopeLabel.Text);

        var scriptEditor = runnerView.FindControl<TextBox>("SelectedRequestScriptEditor")!;
        Assert.Contains("gm.test('ok'", scriptEditor.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void Request_workspace_exposes_compact_AI_test_trigger_and_flyout_in_Post_response_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        vm.Tabs.Selected.Editor.Load(new RequestDef { Name = "Ping", Method = "GET", Url = "http://x.test/ping" });
        window.Show();

        var scriptTabs = window.FindControl<TabControl>("ScriptKindTabs")!;
        var preTab = window.FindControl<TabItem>("PreRequestScriptTab")!;
        var postTab = window.FindControl<TabItem>("PostResponseScriptTab")!;
        var triggerButton = window.FindControl<Button>("GenerateTestsFlyoutButton")!;
        var progressPanel = window.FindControl<StackPanel>("RequestTestsProgressPanel")!;
        var cancelButton = window.FindControl<Button>("CancelGenerateRequestTestsButton")!;

        Assert.NotNull(preTab);
        Assert.NotNull(postTab);
        Assert.NotNull(triggerButton);
        Assert.NotNull(progressPanel);
        Assert.NotNull(cancelButton);
        Assert.False(progressPanel.IsVisible);

        window.FindControl<TabControl>("RequestTabs")!.SelectedItem = scriptTabs.FindLogicalAncestorOfType<TabItem>();   // the Scripts tab
        scriptTabs.SelectedItem = preTab;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(triggerButton.IsVisible);

        scriptTabs.SelectedItem = postTab;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(triggerButton.IsVisible);

        var flyout = Assert.IsType<Flyout>(triggerButton.Flyout);
        var flyoutRoot = Assert.IsAssignableFrom<Control>(flyout.Content);
        var flyoutControls = flyoutRoot.GetLogicalDescendants().OfType<Control>().ToList();
        Assert.Contains(flyoutControls, c => c is TextBox { Name: "TestInstructionsBox" });
        Assert.Contains(flyoutControls, c => c is Button { Name: "GenerateRequestTestsButton" });
        Assert.DoesNotContain(flyoutControls, c => c is Button { Name: "CancelGenerateFlyoutButton" });

        window.Close();
    }

    [AvaloniaFact]
    public void Script_subtab_dots_reflect_pre_and_post_script_content()
    {
        var window = TestShell.NewWindow(out var vm);
        vm.Tabs.Selected.Editor.Load(new RequestDef { Name = "Ping", Method = "GET", Url = "http://x.test/ping" });
        window.Show();

        var preDot = window.FindControl<Avalonia.Controls.Shapes.Ellipse>("PreRequestScriptDot")!;
        var postDot = window.FindControl<Avalonia.Controls.Shapes.Ellipse>("PostResponseScriptDot")!;
        Assert.False(preDot.IsVisible);
        Assert.False(postDot.IsVisible);

        vm.Tabs.Selected.Editor.PreRequestScript = "console.log('pre');";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(preDot.IsVisible);
        Assert.False(postDot.IsVisible);

        vm.Tabs.Selected.Editor.PostResponseScript = "gm.test('ok', function () {});";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(preDot.IsVisible);
        Assert.True(postDot.IsVisible);

        vm.Tabs.Selected.Editor.PreRequestScript = "   ";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(preDot.IsVisible);
        Assert.True(postDot.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public void Response_status_bar_shows_test_summary_badge_and_navigates_to_Test_Results_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();

        var badge = window.FindControl<Button>("TestSummaryBadgeButton")!;
        Assert.False(badge.IsVisible);

        var report = new Ghostman.Core.Scripting.ScriptReport();
        report.Tests.Add(new Ghostman.Core.Scripting.ScriptTest("status 200", true, null));
        vm.Tabs.Selected.Response.ShowScripts(null, report);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(badge.IsVisible);
        Assert.Equal("Tests: 1/1 passed", vm.Tabs.Selected.Response.TestSummaryText);

        badge.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var responseTabs = window.FindControl<TabControl>("ResponseTabs")!;
        var testResultsTab = window.FindControl<TabItem>("TestResultsTab")!;
        Assert.Same(testResultsTab, responseTabs.SelectedItem);

        window.Close();
    }

    [AvaloniaFact]
    public void Post_response_script_editor_offers_gm_script_autocomplete_suggestions()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();

        var postBox = window.FindControl<CodeEditor>("PostResponseScriptBox")!;
        Assert.True(postBox.EnableScriptCompletion);

        postBox.Text = "gm.response.";
        postBox.CaretOffset = postBox.Text.Length;
        postBox.SuggestScripts(invoked: true);

        Assert.Contains("code", postBox.OfferedScriptSuggestions);
        Assert.Contains("responseTime", postBox.OfferedScriptSuggestions);
        Assert.Contains("headers", postBox.OfferedScriptSuggestions);
        Assert.Contains("json", postBox.OfferedScriptSuggestions);

        window.Close();
    }
}
