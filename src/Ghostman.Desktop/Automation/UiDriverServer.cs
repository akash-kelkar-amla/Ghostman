using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ghostman.Desktop.Automation;

/// <summary>
/// Opt-in loopback HTTP/JSON server for cross-platform UI automation of Ghostman.Desktop (ADR 0065).
/// Active only when GHOSTMAN_UI_PORT and GHOSTMAN_UI_TOKEN are set (issue #234).
/// </summary>
public sealed class UiDriverServer : IDisposable
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly UiAutomationDriver driver;
    readonly TcpListener listener;
    const int MaxBodyBytes = 1024 * 1024;
    static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    readonly byte[] token;
    readonly CancellationTokenSource cts = new();
    readonly Task acceptLoop;

    public int Port { get; }

    public UiDriverServer(UiAutomationDriver driver, int port, string token)
    {
        if (string.IsNullOrEmpty(token)) throw new ArgumentException("A token is required.", nameof(token));
        this.driver = driver;
        this.token = Encoding.UTF8.GetBytes(token);
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static UiDriverServer? TryStartFromEnvironment(Func<IReadOnlyList<Window>> getWindows)
    {
        var rawPort = Environment.GetEnvironmentVariable("GHOSTMAN_UI_PORT");
        if (string.IsNullOrWhiteSpace(rawPort) || !int.TryParse(rawPort, out var port) || port < 0 || port > 65535)
            return null;

        var token = Environment.GetEnvironmentVariable("GHOSTMAN_UI_TOKEN");
        if (string.IsNullOrEmpty(token))
        {
            Console.Error.WriteLine("GHOSTMAN_UI_PORT is set but GHOSTMAN_UI_TOKEN is not: the UI driver is not started.");
            return null;
        }
        var server = new UiDriverServer(new UiAutomationDriver(getWindows), port, token);

        if (Environment.GetEnvironmentVariable("GHOSTMAN_UI_PORT_FILE") is { Length: > 0 } portFile)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(portFile));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(portFile, server.Port.ToString());
        }
        return server;
    }

    async Task AcceptLoopAsync()
    {
        while (!cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (cts.IsCancellationRequested) break; continue; }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                readCts.CancelAfter(ReadTimeout);
                HttpReq? req;
                try { req = await ReadHttpRequestAsync(stream, readCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cts.IsCancellationRequested) { return; }
                catch (BodyTooLargeException)
                {
                    await WriteJsonAsync(stream, 413, new { error = "Payload Too Large" }).ConfigureAwait(false);
                    return;
                }
                if (req == null) return;

                // A browser page (CSRF) always sends Origin on POST; DNS rebinding sends a foreign Host.
                if (req.Headers.ContainsKey("Origin") ||
                    !req.Headers.TryGetValue("Host", out var host) || host != $"127.0.0.1:{Port}")
                {
                    await WriteJsonAsync(stream, 403, new { error = "Forbidden" }).ConfigureAwait(false);
                    return;
                }

                if (!req.Headers.TryGetValue("X-Ghostman-Ui-Token", out var supplied) ||
                    !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), token))
                {
                    await WriteJsonAsync(stream, 401, new { error = "Unauthorized" }).ConfigureAwait(false);
                    return;
                }

                await RouteAsync(stream, req).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                try { await WriteJsonAsync(stream, 500, new { error = ex.Message }).ConfigureAwait(false); }
                catch { /* client already gone */ }
            }
        }
    }

    async Task RouteAsync(NetworkStream stream, HttpReq req)
    {
        var q = req.Query;
        int? winIdx = int.TryParse(q["window"], out var w) ? w : null;
        bool includeHidden = string.Equals(q["includeHidden"], "true", StringComparison.OrdinalIgnoreCase);

        switch (req.Method, req.Path)
        {
            case ("GET", "/health"):
                await WriteJsonAsync(stream, 200, new { ok = true, port = Port }).ConfigureAwait(false);
                return;

            case ("GET", "/windows"):
                var windows = await Dispatcher.UIThread.InvokeAsync(() => driver.GetWindows());
                await WriteJsonAsync(stream, 200, windows).ConfigureAwait(false);
                return;

            case ("GET", "/tree"):
                var tree = await Dispatcher.UIThread.InvokeAsync(() => driver.DumpTree(winIdx, includeHidden));
                await WriteJsonAsync(stream, 200, tree).ConfigureAwait(false);
                return;

            case ("GET", "/find"):
                var found = await Dispatcher.UIThread.InvokeAsync(() => driver.Find(q["id"], q["name"], q["type"], winIdx, includeHidden));
                if (found == null) { await WriteJsonAsync(stream, 404, new { error = "Not found" }).ConfigureAwait(false); return; }
                await WriteJsonAsync(stream, 200, found).ConfigureAwait(false);
                return;

            case ("GET", "/text"):
                var text = await Dispatcher.UIThread.InvokeAsync(() => driver.GetText(q["id"], q["name"], q["type"], winIdx));
                if (text == null) { await WriteJsonAsync(stream, 404, new { error = "Not found" }).ConfigureAwait(false); return; }
                await WriteJsonAsync(stream, 200, new { value = text }).ConfigureAwait(false);
                return;

            case ("GET", "/state"):
                var state = await Dispatcher.UIThread.InvokeAsync(() => driver.GetState(q["id"], q["name"], q["type"], winIdx));
                if (state == null) { await WriteJsonAsync(stream, 404, new { error = "Not found" }).ConfigureAwait(false); return; }
                await WriteJsonAsync(stream, 200, state).ConfigureAwait(false);
                return;

            case ("GET", "/screenshot"):
                var png = await Dispatcher.UIThread.InvokeAsync(() => driver.CaptureScreenshot(winIdx));
                if (png == null) { await WriteJsonAsync(stream, 404, new { error = "No window" }).ConfigureAwait(false); return; }
                await WriteBytesAsync(stream, 200, "image/png", png).ConfigureAwait(false);
                return;

            case ("POST", "/set-text"):
            {
                var body = ParseBody<SetTextRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.SetText(body.Id, body.Name, body.Type, body.Text ?? "", body.Window));
                await WriteActionResultAsync(stream, ok, "Control not found or read-only").ConfigureAwait(false);
                return;
            }

            case ("POST", "/invoke"):
            {
                var body = ParseBody<TargetRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.Invoke(body.Id, body.Name, body.Type, body.Window));
                await WriteActionResultAsync(stream, ok, "Control not found or not invokable").ConfigureAwait(false);
                return;
            }

            case ("POST", "/select"):
            {
                var body = ParseBody<SelectRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.SelectCombo(body.Id, body.Name, body.Item, body.Index, body.Window));
                await WriteActionResultAsync(stream, ok, "ComboBox or item not found").ConfigureAwait(false);
                return;
            }

            case ("POST", "/expand"):
            {
                var body = ParseBody<ExpandRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.ExpandCollapse(body.Id, body.Name, body.Type, body.Expand ?? true, body.Window));
                await WriteActionResultAsync(stream, ok, "Control not found or not expandable").ConfigureAwait(false);
                return;
            }

            case ("POST", "/focus"):
            {
                var body = ParseBody<TargetRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.Focus(body.Id, body.Name, body.Type, body.Window));
                await WriteActionResultAsync(stream, ok, "Control not found or not focusable").ConfigureAwait(false);
                return;
            }

            case ("POST", "/keys"):
            {
                var body = ParseBody<KeysRequest>(req.Body);
                if (body == null) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }).ConfigureAwait(false); return; }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.SendKeys(body.Keys ?? "", body.Window));
                await WriteActionResultAsync(stream, ok, "No window").ConfigureAwait(false);
                return;
            }

            case ("POST", "/resize"):
            {
                var body = ParseBody<ResizeRequest>(req.Body);
                if (body == null || body.Width <= 0 || body.Height <= 0)
                {
                    await WriteJsonAsync(stream, 400, new { error = "Invalid dimensions" }).ConfigureAwait(false);
                    return;
                }
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.Resize(body.Width, body.Height, body.X, body.Y, body.Window));
                await WriteActionResultAsync(stream, ok, "No window").ConfigureAwait(false);
                return;
            }

            case ("POST", "/close"):
            {
                var body = string.IsNullOrWhiteSpace(req.Body) ? new TargetRequest(null, null, null, winIdx) : ParseBody<TargetRequest>(req.Body);
                var ok = await Dispatcher.UIThread.InvokeAsync(() => driver.CloseWindow(body?.Window));
                await WriteActionResultAsync(stream, ok, "No window").ConfigureAwait(false);
                return;
            }

            default:
                await WriteJsonAsync(stream, 404, new { error = $"Unknown route: {req.Method} {req.Path}" }).ConfigureAwait(false);
                return;
        }
    }

    static Task WriteActionResultAsync(NetworkStream stream, bool ok, string notFoundError) =>
        ok ? WriteJsonAsync(stream, 200, new { ok = true })
           : WriteJsonAsync(stream, 404, new { error = notFoundError });

    static T? ParseBody<T>(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return default;
        try { return JsonSerializer.Deserialize<T>(body, JsonOptions); }
        catch (JsonException) { return default; }
    }

    static Task WriteJsonAsync<T>(NetworkStream stream, int status, T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        return WriteBytesAsync(stream, status, "application/json; charset=utf-8", bytes);
    }

    static async Task WriteBytesAsync(NetworkStream stream, int status, string contentType, byte[] body)
    {
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 413 => "Payload Too Large", _ => "Internal Server Error" };
        var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    sealed record HttpReq(string Method, string Path, NameValueCollection Query, Dictionary<string, string> Headers, string Body);

    static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n == 0) return null;
            ms.Write(buffer, 0, n);
            headerEnd = IndexOfHeaderEnd(ms.GetBuffer(), (int)ms.Length);
            if (ms.Length > 65536 && headerEnd < 0) return null;
        }

        var allBytes = ms.GetBuffer();
        var totalLen = (int)ms.Length;
        var headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;
        var method = parts[0].ToUpperInvariant();
        var rawTarget = parts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        var query = ParseQueryString(qIdx >= 0 ? rawTarget[(qIdx + 1)..] : "");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        var contentLength = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var len) ? Math.Max(0, len) : 0;
        if (contentLength > MaxBodyBytes) throw new BodyTooLargeException();
        var bodyOffset = headerEnd + 4;
        var bodyHave = totalLen - bodyOffset;
        while (bodyHave < contentLength)
        {
            var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n == 0) break;
            ms.Write(buffer, 0, n);
            bodyHave = (int)ms.Length - bodyOffset;
        }

        var bodyStr = contentLength > 0 && (int)ms.Length >= bodyOffset + contentLength
            ? Encoding.UTF8.GetString(ms.GetBuffer(), bodyOffset, contentLength)
            : "";

        return new HttpReq(method, path, query, headers, bodyStr);
    }

    static int IndexOfHeaderEnd(byte[] buf, int len)
    {
        for (var i = 0; i <= len - 4; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    static NameValueCollection ParseQueryString(string qs)
    {
        var nvc = new NameValueCollection();
        if (string.IsNullOrEmpty(qs)) return nvc;
        foreach (var pair in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) nvc[Uri.UnescapeDataString(pair)] = "";
            else nvc[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }
        return nvc;
    }

    public void Dispose()
    {
        cts.Cancel();
        listener.Stop();
        cts.Dispose();
    }

    sealed class BodyTooLargeException : Exception;

    sealed record TargetRequest(string? Id, string? Name, string? Type, int? Window);
    sealed record SetTextRequest(string? Id, string? Name, string? Type, string? Text, int? Window);
    sealed record SelectRequest(string? Id, string? Name, string? Item, int? Index, int? Window);
    sealed record ExpandRequest(string? Id, string? Name, string? Type, bool? Expand, int? Window);
    sealed record KeysRequest(string? Keys, int? Window);
    sealed record ResizeRequest(int Width, int Height, int? X, int? Y, int? Window);
}
