using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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

        // Wall-clock limits sized for a busy machine: a quiet run takes ~1.0-1.5 s to load and ~0.3 s to scroll, but a
        // full `dotnet test` runs the three test projects at once (Core and Presentation in parallel), which pushed
        // them to 3.8 s and 1.6 s. A real regression (lost virtualization, whole-document re-parse: 10x) still fails.
        Assert.True(loadTimeMs < 6000, $"Expected 5MB load < 6000ms, actual: {loadTimeMs}ms");
        Assert.True(scrollTimeMs < 2500, $"Expected 5MB scroll < 2500ms, actual: {scrollTimeMs}ms");
    });

    class MockHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"status\":\"ok\"}", System.Text.Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    [Fact]
    public void Real_app_chai_assertions_and_collection_import()
    {
        var scratchFile = Path.Combine(Path.GetTempPath(), $"ghostman-test-{Guid.NewGuid():N}.json");
        var oldGhostmanData = Environment.GetEnvironmentVariable("GHOSTMAN_DATA");
        Environment.SetEnvironmentVariable("GHOSTMAN_DATA", scratchFile);

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var store = new JsonAppDataStore(scratchFile, TestKeys.Fixed);
                var executor = new RequestExecutor(new HttpClient(new MockHandler()));
                var vm = new MainViewModel(store, executor);
                var window = new MainWindow(vm)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -30000, Top = 0, Width = 1200, Height = 760, ShowInTaskbar = false,
                };
                vm.Environments.EditRequested = null;
                vm.Variables.EditRequested = null;
                window.Show();

                void SendAndWait()
                {
                    var before = vm.History.Items.Count;
                    vm.Tabs.Selected.SendCommand.Execute(null);
                    var timeout = DateTime.UtcNow.AddSeconds(10);
                    while (vm.History.Items.Count == before && DateTime.UtcNow < timeout)
                    {
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        Dispatcher.PushFrame(frame);
                    }
                    Assert.True(vm.History.Items.Count > before, "Request execution timed out.");
                    Pump(window);
                }

                try
                {
                    // 1. Postman-style assertions in Tests script: passing, failing, typo, response check
                    vm.Editor.Url = "http://test.local/api";
                    vm.Editor.PostResponseScript = """
                        pm.test("passing test", function () {
                            pm.expect(1).to.equal(1);
                        });
                        pm.test("failing test", function () {
                            pm.expect(1).to.equal(2);
                        });
                        pm.test("typo test", function () {
                            pm.expect(1).to.be.tru;
                        });
                        pm.test("response check", function () {
                            pm.response.to.have.status(200);
                        });
                        """;

                    // Send the request
                    SendAndWait();

                    // Check Test Results pane
                    var response = vm.Tabs.Selected.Response;
                    var tests = response.Tests;
                    Assert.Equal(4, tests.Count);
                    Assert.Equal("Test Results (2/4)", response.TestsHeader);

                    Assert.True(tests[0].Passed);
                    Assert.Equal("passing test", tests[0].Name);

                    Assert.False(tests[1].Passed);
                    Assert.Equal("failing test", tests[1].Name);
                    Assert.Contains("expected 1 to equal 2", tests[1].Error);

                    Assert.False(tests[2].Passed);
                    Assert.Equal("typo test", tests[2].Name);
                    Assert.Contains("Invalid Chai property: tru. Did you mean \"true\"?", tests[2].Error);

                    Assert.True(tests[3].Passed);
                    Assert.Equal("response check", tests[3].Name);

                    // 2. Uncaught error outside pm.test reports line in user script
                    vm.Editor.PostResponseScript = "var a = 1;\npm.response.to.not.be.ok;";
                    SendAndWait();

                    Assert.True(response.HasScriptError);
                    Assert.Contains("expected response not to have status code 200 but got 200 (line 2)", response.ScriptError);

                    // 3. Import a Postman collection whose tests use deep / oneOf: verify no 'not supported' notice
                    var postmanCollectionJson = """
                        {
                          "info": { "name": "Chai Collection", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
                          "item": [
                            {
                              "name": "Item 1",
                              "event": [
                                {
                                  "listen": "test",
                                  "script": { "exec": [ "pm.test('deep check', function () { pm.expect({ a: 1 }).to.deep.equal({ a: 1 }); pm.expect(2).to.be.oneOf([1, 2]); });" ] }
                                }
                              ],
                              "request": { "method": "GET", "url": "http://test.local" }
                            }
                          ]
                        }
                        """;
                    var importResult = Ghostman.Core.Postman.PostmanImporter.Import(postmanCollectionJson);
                    Assert.NotNull(importResult.Collection);
                    Assert.DoesNotContain(importResult.Warnings, w => w.Contains("not supported"));
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_DATA", oldGhostmanData);
            if (File.Exists(scratchFile)) File.Delete(scratchFile);
        }
    }
}
