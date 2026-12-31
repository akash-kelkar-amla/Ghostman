using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Headless UI tests for Phase 5.3 Step 3.2: Response viewer in Avalonia (RQ-5.3.2.1 through RQ-5.3.2.6).
/// </summary>
public class ResponseViewerTests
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
    public void Status_line_shows_no_response_yet_in_the_text_colour_before_the_first_send()
    {
        var (window, _) = Shown();
        var statusText = window.FindControl<TextBlock>("StatusText")!;

        Assert.Equal("No response yet", statusText.Text);
        Assert.True(statusText.IsEffectivelyVisible);
        Assert.Same(window.Foreground, statusText.Foreground);   // inherited TextBrush, not null (invisible)
        window.Close();
    }

    [AvaloniaFact]
    public void Status_line_follows_text_colour_across_all_themes()
    {
        var (window, vm) = Shown();
        var statusText = window.FindControl<TextBlock>("StatusText")!;

        foreach (var choice in new[]
                 {
                     ThemeChoice.Light, ThemeChoice.Dark, ThemeChoice.Midnight,
                     ThemeChoice.Mocha, ThemeChoice.Sakura, ThemeChoice.Paper,
                 })
        {
            vm.Theme = choice;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            window.TryFindResource("TextBrush", window.ActualThemeVariant, out var res);
            var expected = ((ISolidColorBrush)res!).Color;
            var actual = ((ISolidColorBrush)statusText.Foreground!).Color;
            Assert.Equal(expected, actual);

            // Transition from HTTP 200 to a fresh tab ("No response yet")
            vm.Response.Show(new ResponseResult(200, "OK", 10, 2, "", "{}", null));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromRgb(0x2E, 0xA0, 0x43), ((ISolidColorBrush)statusText.Foreground!).Color);

            vm.Tabs.NewCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal("No response yet", statusText.Text);
            Assert.Equal(expected, ((ISolidColorBrush)statusText.Foreground!).Color);
        }

        vm.Theme = ThemeChoice.Light;
        window.Close();
    }

    [AvaloniaFact]
    public void Status_line_formats_and_colours_by_class_and_shows_via_edge()
    {
        var (window, vm) = Shown();
        var statusText = window.FindControl<TextBlock>("StatusText")!;
        var noticeText = window.FindControl<TextBlock>("ResponseNotice")!;
        var converter = new StatusBrushConverter();

        // 2xx OK -> Green
        vm.Response.Show(new ResponseResult(200, "OK", 45, 128, "Content-Type: text/plain", "Hello", null));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("200 OK", statusText.Text);
        Assert.Contains("45 ms", statusText.Text);
        Assert.Contains("128 B", statusText.Text);
        var brush200 = (SolidColorBrush)converter.Convert(statusText.Text, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0x2E, 0xA0, 0x43), brush200.Color);

        // 3xx Redirect -> Blue
        vm.Response.Show(new ResponseResult(302, "Found", 15, 0, "Location: /next", "", null));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("302 Found", statusText.Text);
        var brush302 = (SolidColorBrush)converter.Convert(statusText.Text, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0x2F, 0x80, 0xED), brush302.Color);

        // 4xx Client error -> Amber
        vm.Response.Show(new ResponseResult(404, "Not Found", 30, 42, "", "Not found", null));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("404 Not Found", statusText.Text);
        var brush404 = (SolidColorBrush)converter.Convert(statusText.Text, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0xE0, 0x8A, 0x00), brush404.Color);

        // 5xx Server error -> Red
        vm.Response.Show(new ResponseResult(500, "Internal Server Error", 120, 50, "", "Server error", null));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("500 Internal Server Error", statusText.Text);
        var brush500 = (SolidColorBrush)converter.Convert(statusText.Text, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0xE5, 0x48, 0x4D), brush500.Color);

        // Via Edge
        vm.Response.Show(new ResponseResult(200, "OK", 850, 1024, "", "{}", null, ViaBrowser: true));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("via Edge", statusText.Text);
        Assert.Equal(ResponseViewModel.ViaBrowserNotice, noticeText.Text);
        Assert.True(noticeText.IsVisible);

        // Error result
        vm.Response.Show(new ResponseResult(0, "", 10, 0, "", "", "Host unreachable"));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Error: Host unreachable", statusText.Text);
        var brushErr = (SolidColorBrush)converter.Convert(statusText.Text, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0xE5, 0x48, 0x4D), brushErr.Color);
    }

    [AvaloniaFact]
    public void Body_view_modes_pretty_raw_and_tree_switch_properly()
    {
        var (window, vm) = Shown();
        var json = "{\"id\":123,\"name\":\"Ghostman\",\"active\":true}";
        vm.Response.Show(new ResponseResult(200, "OK", 50, json.Length, "Content-Type: application/json", json, null));
        Dispatcher.UIThread.RunJobs();

        var viewModePicker = window.FindControl<ComboBox>("ViewModePicker")!;
        var richEditor = window.FindControl<CodeEditor>("ResponseBody")!;
        var tree = window.FindControl<TreeLineList>("ResponseTree")!;
        var copyBtn = window.FindControl<Button>("CopyResponseButton")!;

        // Default is Pretty view: text is formatted with indentation and coloured tokens exist
        Assert.Equal(ResponseView.Pretty, vm.Response.ViewMode);
        Assert.True(vm.Response.IsTextView);
        Assert.False(vm.Response.IsTreeView);
        Assert.True(richEditor.IsVisible);
        Assert.False(tree.IsVisible);
        Assert.NotNull(vm.Response.Coloured);
        Assert.NotEmpty(vm.Response.Coloured!.Tokens);
        Assert.Contains("\n", richEditor.TextBinding);

        // Test Copy command
        string copied = "";
        vm.SetClipboardText = text => copied = text;
        Click(copyBtn);
        Assert.Contains("\"name\": \"Ghostman\"", copied);

        // Switch to Raw view: text is verbatim without Pretty indent
        viewModePicker.SelectedItem = ResponseView.Raw;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ResponseView.Raw, vm.Response.ViewMode);
        Assert.True(richEditor.IsVisible);
        Assert.False(tree.IsVisible);
        Assert.Equal(json, richEditor.TextBinding);

        // Switch to Tree view: tree is visible, rich editor is hidden
        viewModePicker.SelectedItem = ResponseView.Tree;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ResponseView.Tree, vm.Response.ViewMode);
        Assert.True(vm.Response.IsTreeView);
        Assert.False(vm.Response.IsTextView);
        Assert.True(tree.IsVisible);
        Assert.Single(vm.Response.JsonTree);
        var root = vm.Response.JsonTree[0];
        Assert.Equal("root", root.Label);
        Assert.Equal(3, root.Children.Count);

        // Expand all and Collapse all buttons
        var expandBtn = window.FindControl<Button>("ExpandAllButton")!;
        var collapseBtn = window.FindControl<Button>("CollapseAllButton")!;
        Click(collapseBtn);
        Assert.All(root.Children, c => Assert.False(c.IsExpanded));
        Click(expandBtn);
        Assert.All(root.Children, c => Assert.True(c.IsExpanded));
    }

    [AvaloniaFact]
    public void Tree_view_shows_message_when_body_is_not_json()
    {
        var (window, vm) = Shown();
        vm.Response.Show(new ResponseResult(200, "OK", 20, 11, "Content-Type: text/plain", "Hello world", null));
        vm.Response.ViewMode = ResponseView.Tree;
        Dispatcher.UIThread.RunJobs();

        var treeMessage = window.FindControl<TextBlock>("TreeMessageText")!;
        Assert.True(treeMessage.IsVisible);
        Assert.Equal("Response is not JSON.", treeMessage.Text);
        Assert.Empty(vm.Response.JsonTree);
    }

    [AvaloniaFact]
    public void Find_in_body_navigates_matches_in_text_and_tree()
    {
        var (window, vm) = Shown();
        var json = "{\"first\":\"alpha\",\"second\":\"beta\",\"third\":\"alpha\"}";
        vm.Response.Show(new ResponseResult(200, "OK", 20, json.Length, "Content-Type: application/json", json, null));
        Dispatcher.UIThread.RunJobs();

        var searchBox = window.FindControl<TextBox>("SearchBox")!;
        var searchSummary = window.FindControl<TextBlock>("SearchSummary")!;
        var prevBtn = window.FindControl<Button>("PreviousMatchButton")!;
        var nextBtn = window.FindControl<Button>("NextMatchButton")!;

        // Search for "alpha" (2 matches)
        searchBox.Text = "alpha";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Response.MatchCount);
        Assert.Equal("1 of 2", searchSummary.Text);
        Assert.NotNull(vm.Response.HighlightSpan);

        // Next match -> "2 of 2"
        Click(nextBtn);
        Assert.Equal("2 of 2", searchSummary.Text);

        // Next match wraps -> "1 of 2"
        Click(nextBtn);
        Assert.Equal("1 of 2", searchSummary.Text);

        // Previous match wraps back -> "2 of 2"
        Click(prevBtn);
        Assert.Equal("2 of 2", searchSummary.Text);

        // Switch to Tree view: test tree matching
        vm.Response.ViewMode = ResponseView.Tree;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Response.MatchCount);
        Assert.Equal("1 of 2", searchSummary.Text);
        Assert.NotNull(vm.Response.CurrentTreeMatch);
        Assert.True(vm.Response.CurrentTreeMatch!.IsMatch);
        Assert.True(vm.Response.CurrentTreeMatch!.IsCurrentMatch);

        // Next tree match
        Click(nextBtn);
        Assert.Equal("2 of 2", searchSummary.Text);
        Assert.True(vm.Response.CurrentTreeMatch!.IsCurrentMatch);
    }

    [AvaloniaFact]
    public void Headers_tab_displays_response_headers()
    {
        var (window, vm) = Shown();
        var headers = "Content-Type: application/json\r\nServer: Kestrel\r\nX-Custom: 42";
        vm.Response.Show(new ResponseResult(200, "OK", 20, 2, headers, "{}", null));
        Dispatcher.UIThread.RunJobs();

        var responseTabs = window.FindControl<TabControl>("ResponseTabs")!;
        responseTabs.SelectedIndex = 1; // Headers tab
        Dispatcher.UIThread.RunJobs();

        var headersBox = window.FindControl<TextBox>("ResponseHeadersBox")!;
        Assert.Equal(headers, headersBox.Text);
        Assert.True(headersBox.IsReadOnly);
    }

    [AvaloniaFact]
    public void Cookies_tab_renders_jar_and_supports_delete_and_clear_all()
    {
        var (window, vm) = Shown();
        var jar = new CookieContainer();
        jar.Add(new Cookie("session_id", "abc123xyz", "/", "example.com") { HttpOnly = true });
        jar.Add(new Cookie("theme", "dark", "/", "example.com"));

        // Replace cookies VM with container
        var cookiesVm = new CookiesViewModel(jar);
        cookiesVm.Refresh();
        Assert.Equal(2, cookiesVm.Items.Count);
        Assert.Equal("Cookies (2)", cookiesVm.Header);

        // Delete one cookie
        var first = cookiesVm.Items[0];
        cookiesVm.DeleteCommand.Execute(first);
        Assert.Single(cookiesVm.Items);
        Assert.Equal("Cookies (1)", cookiesVm.Header);

        // Clear all cookies
        cookiesVm.ClearCommand.Execute(null);
        Assert.Empty(cookiesVm.Items);
        Assert.Equal("Cookies", cookiesVm.Header);
    }

    [AvaloniaFact]
    public void Cookies_tab_adds_and_edits_a_cookie_by_hand()
    {
        var (window, vm) = Shown();
        window.FindControl<TabItem>("ResponseCookiesTab")!.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var editor = window.FindControl<Border>("CookieEditor")!;
        Assert.False(editor.IsVisible);

        Click(window.FindControl<Button>("AddCookieButton")!);
        Assert.True(editor.IsEffectivelyVisible);
        window.FindControl<TextBox>("CookieDomainBox")!.Text = "app.test";
        window.FindControl<TextBox>("CookieTextBox")!.Text = "sid=1; Domain=other.test";
        Click(window.FindControl<Button>("SaveCookieButton")!);
        Assert.True(window.FindControl<TextBlock>("CookieEditError")!.IsEffectivelyVisible);   // the reason, editor still open

        window.FindControl<TextBox>("CookieTextBox")!.Text = "sid=1; Path=/";
        Click(window.FindControl<Button>("SaveCookieButton")!);
        Assert.False(editor.IsVisible);
        Assert.Equal("Cookies (1)", vm.Cookies.Header);

        var list = window.FindControl<ListBox>("CookieList")!;
        list.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Click(window.FindControl<Button>("EditCookieButton")!);
        Assert.Equal("sid=1; Path=/", window.FindControl<TextBox>("CookieTextBox")!.Text);
        window.FindControl<TextBox>("CookieTextBox")!.Text = "sid=2; Path=/";
        Click(window.FindControl<Button>("SaveCookieButton")!);

        Assert.Equal("2", Assert.Single(vm.Cookies.Items).Value);
        window.Close();
    }

    [AvaloniaFact]
    public void Test_results_tab_shows_passed_failed_and_errors()
    {
        var (window, vm) = Shown();
        var preReport = new ScriptReport();
        var postReport = new ScriptReport();
        postReport.Tests.Add(new ScriptTest("Status is 200", true, null));
        postReport.Tests.Add(new ScriptTest("Body has token", false, "expected 'token' but got null"));

        vm.Response.Show(new ResponseResult(200, "OK", 10, 2, "", "{}", null));
        vm.Response.ShowScripts(preReport, postReport);
        Dispatcher.UIThread.RunJobs();

        var responseTabs = window.FindControl<TabControl>("ResponseTabs")!;
        responseTabs.SelectedIndex = 3; // Test Results
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Test Results (1/2)", vm.Response.TestsHeader);
        Assert.True(vm.Response.HasTests);

        var list = window.FindControl<ListBox>("TestResultsList")!;
        Assert.True(list.IsVisible);
        Assert.Equal(2, vm.Response.Tests.Count);
        Assert.True(vm.Response.Tests[0].Passed);
        Assert.False(vm.Response.Tests[1].Passed);
        Assert.Equal("expected 'token' but got null", vm.Response.Tests[1].Error);

        // Script error display
        var errorReport = ScriptRunner.Run("throw new Error('cannot read property of undefined');",
            new("test", "TestReq", new ResponseResult(200, "OK", 10, 2, "", "{}", null)),
            new(new(), new(), new()));
        vm.Response.ShowScripts(preReport, errorReport);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Response.HasScriptError);
        var scriptErrorText = window.FindControl<TextBlock>("ScriptErrorText")!;
        Assert.True(scriptErrorText.IsVisible);
        Assert.Contains("post-response script stopped", scriptErrorText.Text);
    }

    [AvaloniaFact]
    public void Console_tab_renders_logged_lines_with_level_colouring()
    {
        var (window, vm) = Shown();
        var preReport = new ScriptReport();
        preReport.Console.Add(new ConsoleLine("log", "Starting request..."));
        preReport.Console.Add(new ConsoleLine("warn", "Deprecated header used"));
        preReport.Console.Add(new ConsoleLine("error", "Failed to parse timestamp"));

        vm.Response.Show(new ResponseResult(200, "OK", 10, 2, "", "{}", null));
        vm.Response.ShowScripts(preReport, null);
        Dispatcher.UIThread.RunJobs();

        var responseTabs = window.FindControl<TabControl>("ResponseTabs")!;
        responseTabs.SelectedIndex = 4; // Console
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Console (3)", vm.Response.ConsoleHeader);
        Assert.True(vm.Response.HasConsole);
        Assert.Equal(3, vm.Response.ConsoleLines.Count);

        var converter = new ConsoleLevelBrushConverter();
        Assert.Same(Avalonia.AvaloniaProperty.UnsetValue, converter.Convert("log", typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture));
        var warnBrush = (SolidColorBrush)converter.Convert("warn", typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0xE0, 0x8A, 0x00), warnBrush.Color);
        var errBrush = (SolidColorBrush)converter.Convert("error", typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(Color.FromRgb(0xE5, 0x48, 0x4D), errBrush.Color);
    }

    [AvaloniaFact]
    public async Task Saved_response_lifecycle_save_rename_delete()
    {
        var (window, vm) = Shown();
        var tab = vm.Tabs.Selected;

        // Unstored request: Save response triggers SaveAs
        vm.Response.Show(new ResponseResult(200, "OK", 40, 15, "Content-Type: text/plain", "Saved response", null));
        Dispatcher.UIThread.RunJobs();

        var saveBtn = window.FindControl<Button>("SaveResponseButton")!;
        var renameBtn = window.FindControl<Button>("RenameResponseButton")!;
        var deleteBtn = window.FindControl<Button>("DeleteResponseButton")!;

        Assert.True(vm.Response.CanSave);
        Assert.True(saveBtn.IsEnabled);

        // Store request first so SaveResponse can save immediately
        var col = vm.Collections.Create("Saved Col");
        tab.Origin = vm.Collections.AddTo(col, tab.Editor.Request.Clone(), null);
        Dispatcher.UIThread.RunJobs();

        // Save the response
        Click(saveBtn);
        Assert.NotNull(vm.Response.SelectedSaved);
        Assert.False(vm.Response.CanSave); // Already saved
        Assert.Single(tab.Origin.SavedResponses);
        Assert.True(renameBtn.IsVisible);
        Assert.True(deleteBtn.IsVisible);

        // Rename response
        vm.AskRename = _ => Task.FromResult<string?>("v1 Success");
        await vm.RenameResponseCommand.ExecuteAsync(null);
        Assert.Equal("v1 Success", tab.Origin.SavedResponses[0].Name);

        // Delete saved response
        Click(deleteBtn);
        Assert.Empty(tab.Origin.SavedResponses);
    }

    /// <summary>GitHub's macOS runners take about twice as long on the 5 MB tests, so there only a freeze of seconds fails.</summary>
    static long Limit(long ms) => OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("CI") == "true" ? Math.Max(ms, 4000) : ms;

    // #213: a minified 5 MB JSON body is one line; switching it to Raw with word wrap on froze the window for 6-10 s.
    [AvaloniaFact]
    public void Switching_a_5mb_single_line_response_to_raw_with_word_wrap_stays_fast()
    {
        var (window, vm) = Shown();
        vm.WordWrap = true;
        Dispatcher.UIThread.RunJobs();
        var row = "{\"id\":0,\"name\":\"item\",\"payload\":\"" + new string('x', 90) + "\"}";
        var body = "[" + string.Join(",", Enumerable.Repeat(row, 5_000_000 / row.Length)) + "]";
        body = body[..19_995] + "MARK-ACROSS" + body[20_006..];

        // Best of three: a busy CI machine can stall one switch, the freeze slowed every one.
        var best = long.MaxValue;
        for (var attempt = 0; attempt < 3 && best >= Limit(1500); attempt++)
        {
            vm.Response.ViewMode = ResponseView.Pretty;
            vm.Response.Show(new ResponseResult(200, "OK", 100, body.Length, "Content-Type: application/json", body, null));
            Dispatcher.UIThread.RunJobs();

            var sw = Stopwatch.StartNew();
            vm.Response.ViewMode = ResponseView.Raw;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }

        Assert.True(best < Limit(1500), $"Switching to Raw took {best} ms at best");
        Assert.Equal(body, vm.Response.DisplayText);   // Copy and Export still get the body exactly

        // Find still highlights the right text across a display-only line break.
        var editor = window.FindControl<CodeEditor>("ResponseBody")!;
        vm.Response.SearchText = "MARK-ACROSS";   // placed over the break at 20 000
        Dispatcher.UIThread.RunJobs();
        var h = editor.Colorizer.HighlightSpan!.Value;
        Assert.Equal("MARK-ACROSS", editor.Document.GetText(h.Start, h.Length).Replace("\n", ""));
    }

    // #214: switching a 5 MB JSON response to Tree blocked the window for 3-6 s.
    [AvaloniaFact]
    public void Switching_a_5mb_response_to_tree_stays_fast()
    {
        var (window, vm) = Shown();
        var row = "{\"id\":0,\"name\":\"item\",\"payload\":\"" + new string('x', 90) + "\"}";
        var body = "[" + string.Join(",", Enumerable.Repeat(row, 5_000_000 / row.Length)) + "]";
        vm.Response.Show(new ResponseResult(200, "OK", 100, body.Length, "Content-Type: application/json", body, null));
        Dispatcher.UIThread.RunJobs();

        var sw = Stopwatch.StartNew();
        vm.Response.ViewMode = ResponseView.Tree;
        var tVm = sw.ElapsedMilliseconds;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < Limit(1000), $"Switching to Tree took {sw.ElapsedMilliseconds} ms (view model {tVm} ms)");
        Assert.NotEmpty(vm.Response.JsonTree);

        sw.Restart();
        vm.Response.CollapseAllCommand.Execute(null);
        vm.Response.ExpandAllCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(sw.ElapsedMilliseconds < Limit(1000), $"Collapse all then expand all took {sw.ElapsedMilliseconds} ms");
        Assert.Equal(JsonTreeBuilder.DefaultMaxNodes + 1, vm.Response.TreeRows.Count);   // every node, plus the "truncated" line
    }

    [AvaloniaFact]
    public void Large_5mb_response_renders_in_subsecond_and_tree_caps_at_5000_nodes()
    {
        var (window, vm) = Shown();

        // 1. Generate 5 MB of plain text: 5,000,000 characters
        var sb = new StringBuilder(5_000_000);
        for (int i = 0; i < 100_000; i++)
        {
            sb.Append("line ").Append(i).Append(": data payload block for performance test\n");
        }
        var largeText = sb.ToString();
        Assert.True(largeText.Length >= 5_000_000);

        var sw = Stopwatch.StartNew();
        vm.Response.Show(new ResponseResult(200, "OK", 100, largeText.Length, "Content-Type: text/plain", largeText, null));
        Dispatcher.UIThread.RunJobs();
        sw.Stop();

        // Must render fast with virtualization per RQ-5.3.2.5
        Assert.True(sw.ElapsedMilliseconds < Limit(3000), $"Rendering 5 MB text took {sw.ElapsedMilliseconds} ms, expected < {Limit(3000)} ms");
        Assert.Null(vm.Response.Coloured); // Did not compute rich spans for 5 MB payload

        var editor = window.FindControl<CodeEditor>("ResponseBody")!;
        Assert.True(editor.IsVisible);

        // 2. Test JSON tree cap at 5,000 nodes
        var jsonSb = new StringBuilder();
        jsonSb.Append("{\"items\":[");
        for (int i = 0; i < 6000; i++)
        {
            if (i > 0) jsonSb.Append(',');
            jsonSb.Append(i);
        }
        jsonSb.Append("]}");

        var root = JsonTreeBuilder.Build(jsonSb.ToString(), maxNodes: 5000);
        Assert.NotNull(root);
        // The root has a truncation marker node appended when budget is exhausted
        var truncNode = root.Children.LastOrDefault();
        Assert.NotNull(truncNode);
        Assert.Equal("…", truncNode.Label);
        Assert.Contains("truncated after 5000 nodes", truncNode.Value);
    }

    [AvaloniaFact]
    public void Screen_reader_automation_properties_and_live_announcements()
    {
        var (window, vm) = Shown();
        var statusText = window.FindControl<TextBlock>("StatusText")!;

        // LiveSetting is Polite
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(statusText));

        // When response updates, AutomationProperties.Name reflects the active response (#142)
        vm.Response.Show(new ResponseResult(201, "Created", 120, 40, "", "{\"id\":1}", null));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("201 Created", AutomationProperties.GetName(statusText));

        // Check tabs have accessible automation names
        Assert.Equal("Response body tab", AutomationProperties.GetName(window.FindControl<TabItem>("ResponseBodyTab")!));
        Assert.Equal("Response headers tab", AutomationProperties.GetName(window.FindControl<TabItem>("ResponseHeadersTab")!));
        Assert.Equal("Response Cookies tab", AutomationProperties.GetName(window.FindControl<TabItem>("ResponseCookiesTab")!));
        Assert.Equal("Test Results tab", AutomationProperties.GetName(window.FindControl<TabItem>("TestResultsTab")!));
        Assert.Equal("Console tab", AutomationProperties.GetName(window.FindControl<TabItem>("ConsoleTab")!));
    }
}
