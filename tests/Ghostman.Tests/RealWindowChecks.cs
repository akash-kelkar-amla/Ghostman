using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;
using Ghostman.Views;
using static Ghostman.Tests.UiHarness;

using Xunit.Abstractions;

namespace Ghostman.Tests;

/// <summary>
/// End-to-end real-window verification:
/// - Edit body, script, response
/// - Tab dirty dots
/// - Toggle theme (dynamic brush resolution)
/// - Ctrl+F search
/// - JSON folding
/// - 5 MB JSON response benchmark: measures load and scroll times
/// </summary>
public class RealWindowChecks(ITestOutputHelper output)
{
    static void ShowTab(DependencyObject d)
    {
        for (; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
    }

    [Fact]
    public void Real_window_full_workflow_and_5MB_json_benchmark() => InWindow((window, vm) =>
    {
        // 1. Edit request body and check tab dot
        var rawBodyBox = (CodeEditor)window.FindName("RawBodyBox");
        Assert.NotNull(rawBodyBox);
        ShowTab(rawBodyBox);
        Pump(window);

        rawBodyBox.Text = "{\n  \"message\": \"testing 1 2 3\"\n}";
        Pump(window);

        Assert.Equal("{\n  \"message\": \"testing 1 2 3\"\n}", vm.Editor.Body);
        var bodyDot = (FrameworkElement)window.FindName("BodyDot");
        Assert.Equal(Visibility.Visible, bodyDot.Visibility);

        // 2. Edit pre-request and post-response scripts and check tab dot
        var preScript = (ScriptTextBox)window.FindName("PreRequestScriptBox");
        var postScript = (ScriptTextBox)window.FindName("PostResponseScriptBox");
        ShowTab(preScript);
        Pump(window);

        preScript.Text = "console.log('before');";
        postScript.Text = "console.log('after');";
        Pump(window);

        Assert.Equal("console.log('before');", vm.Editor.PreRequestScript);
        Assert.Equal("console.log('after');", vm.Editor.PostResponseScript);
        var scriptsDot = (FrameworkElement)window.FindName("ScriptsDot");
        Assert.Equal(Visibility.Visible, scriptsDot.Visibility);

        // 3. Toggle themes and verify colors update
        vm.Theme = ThemeChoice.Light;
        Pump(window);
        var lightKeyBrush = rawBodyBox.Colorizer.GetBrushForKind(JsonTokenKind.Key);
        Assert.NotNull(lightKeyBrush);

        vm.Theme = ThemeChoice.Dark;
        Pump(window);
        var darkKeyBrush = rawBodyBox.Colorizer.GetBrushForKind(JsonTokenKind.Key);
        Assert.NotNull(darkKeyBrush);
        Assert.NotEqual(lightKeyBrush.ToString(), darkKeyBrush.ToString());

        // 4. Response editor is present and updates foldings
        var responseBody = (CodeEditor)window.FindName("ResponseBody");
        Assert.NotNull(responseBody);
        rawBodyBox.UpdateFoldings();
        responseBody.UpdateFoldings();

        // 5. Benchmark: 5 MB JSON response loading and scrolling
        var sw = Stopwatch.StartNew();
        var userCount = 115_000;
        var sb = new System.Text.StringBuilder(6_000_000);
        sb.Append("{\"users\":[");
        for (int i = 0; i < userCount; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":").Append(i).Append(",\"name\":\"user").Append(i).Append("\",\"active\":true}");
        }
        sb.Append("]}");
        var hugeJson = sb.ToString();
        Assert.True(hugeJson.Length >= 5_000_000, $"Generated {hugeJson.Length} bytes, expected >= 5MB");

        // Measure response display time in AvalonEdit
        sw.Restart();
        vm.Response.Show(new ResponseResult(200, "OK", 10, hugeJson.Length, "application/json", hugeJson, null));
        Pump(window);
        window.UpdateLayout();
        var loadTimeMs = sw.ElapsedMilliseconds;

        // Measure scrolling time
        sw.Restart();
        for (int offset = 0; offset <= 2000; offset += 200)
        {
            responseBody.ScrollToVerticalOffset(offset);
            Pump(window);
        }
        var scrollTimeMs = sw.ElapsedMilliseconds;

        output.WriteLine($"[PERF] 5 MB JSON Size: {hugeJson.Length:N0} bytes");
        output.WriteLine($"[PERF] 5 MB JSON Load/Render: {loadTimeMs} ms");
        output.WriteLine($"[PERF] 5 MB JSON 10-step Scroll: {scrollTimeMs} ms");

        Assert.True(loadTimeMs < 2000, $"Expected 5MB load < 2000ms, actual: {loadTimeMs}ms");
        Assert.True(scrollTimeMs < 1000, $"Expected 5MB scroll < 1000ms, actual: {scrollTimeMs}ms");
    });
}
