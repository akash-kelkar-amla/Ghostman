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

    static void WithEnv(string? port, string? token, Action act)
    {
        string[] names = ["GHOSTMAN_UI_PORT", "GHOSTMAN_UI_TOKEN", "GHOSTMAN_UI_PORT_FILE"];
        var prev = names.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_UI_PORT", port);
            Environment.SetEnvironmentVariable("GHOSTMAN_UI_TOKEN", token);
            Environment.SetEnvironmentVariable("GHOSTMAN_UI_PORT_FILE", null);
            act();
        }
        finally
        {
            for (var i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], prev[i]);
        }
    }

    [AvaloniaFact]
    public void TryStartFromEnvironment_returns_null_when_unset() =>
        WithEnv(null, "tok", () => Assert.Null(UiDriverServer.TryStartFromEnvironment(() => Array.Empty<Window>())));

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    public void TryStartFromEnvironment_without_token_does_not_start(string? token) =>
        WithEnv("0", token, () => Assert.Null(UiDriverServer.TryStartFromEnvironment(() => Array.Empty<Window>())));

    [AvaloniaFact]
    public void TryStartFromEnvironment_with_port_and_token_starts() =>
        WithEnv("0", "tok", () =>
        {
            using var server = UiDriverServer.TryStartFromEnvironment(() => Array.Empty<Window>());
            Assert.NotNull(server);
            Assert.True(server.Port > 0);
        });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Constructor_without_token_throws(string? token) =>
        Assert.Throws<ArgumentException>(() => new UiDriverServer(new UiAutomationDriver(() => Array.Empty<Window>()), 0, token!));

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
        using var server = new UiDriverServer(driver, port: 0, token: Token);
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

    const string Token = "secret-tok";

    static UiDriverServer NewServer() => new(new UiAutomationDriver(() => Array.Empty<Window>()), 0, Token);

    // Raw socket so the test controls Host, Origin and Content-Length exactly; returns the status code.
    static async Task<int> RawStatusAsync(int port, string requestHead)
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(requestHead));
        using var reader = new StreamReader(stream);
        var statusLine = await reader.ReadLineAsync() ?? "";
        return int.Parse(statusLine.Split(' ')[1]);
    }

    [AvaloniaTheory]
    [InlineData("evil.example:{port}")]
    [InlineData("localhost.evil.example:{port}")]
    [InlineData("127.0.0.1:1")]
    [InlineData("")]
    public async Task Server_rejects_foreign_host_with_403(string host)
    {
        using var server = NewServer();
        var hostLine = host == "" ? "" : $"Host: {host.Replace("{port}", server.Port.ToString())}\r\n";
        var status = await RawStatusAsync(server.Port, $"GET /health HTTP/1.1\r\n{hostLine}X-Ghostman-Ui-Token: {Token}\r\n\r\n");
        Assert.Equal(403, status);
    }

    [AvaloniaTheory]
    [InlineData("GET", "/text?id=UrlBox")]
    [InlineData("POST", "/invoke")]
    public async Task Server_rejects_any_origin_with_403(string method, string path)
    {
        using var server = NewServer();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        req.Headers.Add("X-Ghostman-Ui-Token", Token);
        req.Headers.Add("Origin", "http://127.0.0.1");
        if (method == "POST") req.Content = new StringContent("{\"name\":\"Send\"}", System.Text.Encoding.UTF8, "text/plain");

        var res = await http.SendAsync(req);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [AvaloniaFact]
    public async Task Server_rejects_wrong_token_with_401()
    {
        using var server = NewServer();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };
        using var req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Add("X-Ghostman-Ui-Token", "secret-toK");

        var res = await http.SendAsync(req);

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [AvaloniaFact]
    public async Task Server_rejects_oversized_body_with_413()
    {
        using var server = NewServer();
        var status = await RawStatusAsync(server.Port,
            $"POST /set-text HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\nX-Ghostman-Ui-Token: {Token}\r\nContent-Length: {1024 * 1024 + 1}\r\n\r\n");
        Assert.Equal(413, status);
    }

    [AvaloniaFact]
    public async Task Server_drops_client_that_never_sends_a_request()
    {
        using var server = NewServer();
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        var buffer = new byte[16];

        var read = await tcp.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, read);
    }
}
