using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Desktop.Automation;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

public class UiDriverTests
{
    static (MainWindow Window, MainViewModel Vm, UiAutomationDriver Driver) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var driver = new UiAutomationDriver(() => new Window[] { window });
        return (window, vm, driver);
    }

    [AvaloniaFact]
    public void TryStartFromEnvironment_returns_null_when_unset()
    {
        var prev = Environment.GetEnvironmentVariable("GHOSTMAN_UI_PORT");
        try
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_UI_PORT", null);
            Assert.Null(UiDriverServer.TryStartFromEnvironment(() => Array.Empty<Window>()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_UI_PORT", prev);
        }
    }

    [AvaloniaFact]
    public void Driver_finds_edits_reads_and_selects_controls_on_main_window()
    {
        var (window, vm, driver) = Shown();
        try
        {
            Assert.Single(driver.GetWindows());

            var urlBox = driver.Find("UrlBox", null, null);
            Assert.NotNull(urlBox);
            Assert.Equal("Edit", urlBox.Type);

            Assert.True(driver.SetText("UrlBox", null, null, "https://example.test/api"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("https://example.test/api", vm.Editor.Url);
            Assert.Equal("https://example.test/api", driver.GetText("UrlBox", null, null));

            Assert.True(driver.SelectCombo("MethodPicker", null, "POST", null));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("POST", vm.Editor.Method);

            Assert.True(driver.Invoke(null, "Body", "TabItem"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(driver.SetText("RawBodyBox", null, null, "{\"ok\":true}"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("{\"ok\":true}", vm.Editor.Body);

            vm.Response.Show(new ResponseResult(200, "OK", 12, 11, "", "{\"ok\":true}", null));
            Dispatcher.UIThread.RunJobs();
            var responseText = driver.GetText("ResponseBody", null, null);
            Assert.Contains("\"ok\"", responseText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Driver_never_exposes_password_text_box_value()
    {
        var (window, vm, driver) = Shown();
        try
        {
            Assert.True(driver.Invoke(null, "Authorization", "TabItem"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(driver.SelectCombo("AuthTypePicker", null, "Basic Auth", null));
            Dispatcher.UIThread.RunJobs();

            Assert.True(driver.SetText("AuthPassMasked", null, null, "super-secret-value"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("super-secret-value", vm.Editor.Auth.Pass);

            Assert.Equal("", driver.GetText("AuthPassMasked", null, null));
            var dumped = driver.DumpTree();
            Assert.DoesNotContain(dumped, e => e.Value.Contains("super-secret-value", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Driver_captures_window_png_and_resizes_window()
    {
        var (window, _, driver) = Shown();
        try
        {
            Assert.True(driver.Resize(820, 520));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(820, window.Width);
            Assert.Equal(520, window.Height);

            var png = driver.CaptureScreenshot();
            Assert.NotNull(png);
            Assert.True(png.Length > 100);
            // PNG magic header: 89 50 4E 47 0D 0A 1A 0A
            Assert.Equal(0x89, png[0]);
            Assert.Equal((byte)'P', png[1]);
            Assert.Equal((byte)'N', png[2]);
            Assert.Equal((byte)'G', png[3]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Server_enforces_token_and_serves_health_on_loopback()
    {
        var driver = new UiAutomationDriver(() => Array.Empty<Window>());
        using var server = new UiDriverServer(driver, port: 0, token: "secret-tok");
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        var unauth = await http.GetAsync("/health");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Add("X-Ghostman-Ui-Token", "secret-tok");
        var ok = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = await ok.Content.ReadAsStringAsync();
        Assert.Contains("\"ok\":true", json);
    }
}
