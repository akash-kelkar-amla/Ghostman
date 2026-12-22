using System.Net;
using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Mock;

/// <summary>One request served by a local <see cref="MockServer"/> (ADR 0081).</summary>
public sealed record MockHit(
    DateTime Timestamp,
    string Method,
    string Path,
    int Status,
    string? MatchedRequestName,
    string? MatchedResponseName,
    bool IsMatched);

/// <summary>Abstraction for a collection's loopback HTTP mock server so ViewModels stay testable (ADR 0092).</summary>
public interface IMockServer : IDisposable
{
    Collection Collection { get; }
    int Port { get; }
    int DelayMs { get; set; }
    bool IsRunning { get; }
    string BaseUrl { get; }
    event Action<MockHit>? HitRecorded;
    IReadOnlyList<MockHit> GetLog();
    void ClearLog();
    void Reload();
    void Start(int port, int delayMs = 0);
    void Stop();
}

/// <summary>
/// Loopback-only HTTP mock server serving a collection's saved responses (ADR 0081).
/// Never binds outside <c>127.0.0.1</c>, never runs scripts, and never forwards to a real API.
/// </summary>
public sealed class MockServer : IMockServer
{
    public const int MaxLogEntries = 1000;

    static readonly HashSet<string> SkippedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection",
        "Keep-Alive",
        "Proxy-Authenticate",
        "Proxy-Authorization",
        "TE",
        "Trailer",
        "Transfer-Encoding",
        "Upgrade",
        "Content-Length",
    };

    readonly object gate = new();
    readonly List<MockHit> log = new();

    HttpListener? listener;
    CancellationTokenSource? cts;
    Task? loopTask;
    volatile IReadOnlyList<MockRoute> routes;

    public MockServer(Collection collection)
    {
        Collection = collection;
        routes = MockMatcher.BuildRoutes(collection);
    }

    public Collection Collection { get; }
    public int Port { get; private set; }
    public int DelayMs { get; set; }
    public bool IsRunning => listener?.IsListening == true;
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    /// <summary>Raised on the background listener thread when a request is logged.</summary>
    public event Action<MockHit>? HitRecorded;

    public IReadOnlyList<MockHit> GetLog()
    {
        lock (gate) return log.ToList();
    }

    public void ClearLog()
    {
        lock (gate) log.Clear();
    }

    /// <summary>Rebuilds routes from <see cref="Collection"/> without restarting the listener.</summary>
    public void Reload() => routes = MockMatcher.BuildRoutes(Collection);

    /// <summary>Starts listening on <c>http://127.0.0.1:&lt;port&gt;/</c>. Throws if the port is already in use.</summary>
    public void Start(int port, int delayMs = 0)
    {
        if (IsRunning) return;
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");

        Reload();
        DelayMs = Math.Max(0, delayMs);
        Port = port;

        var l = new HttpListener();
        l.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            l.Start();
        }
        catch (HttpListenerException ex)
        {
            l.Close();
            throw new InvalidOperationException($"Could not start mock server on port {port}: {ex.Message}", ex);
        }

        listener = l;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        loopTask = Task.Run(() => AcceptLoopAsync(l, token), token);
    }

    public void Stop()
    {
        var l = listener;
        var c = cts;
        listener = null;
        cts = null;
        loopTask = null;

        try { c?.Cancel(); } catch { }
        try { l?.Stop(); } catch { }
        try { l?.Close(); } catch { }
        c?.Dispose();
    }

    public void Dispose() => Stop();

    async Task AcceptLoopAsync(HttpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && l.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await l.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { break; }
            catch (HttpListenerException) { break; }
            catch (InvalidOperationException) { break; }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
        }
    }

    async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var rawPath = req.RawUrl ?? req.Url?.PathAndQuery ?? "/";
        var method = req.HttpMethod;

        try
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? key in req.Headers.AllKeys)
            {
                if (!string.IsNullOrEmpty(key))
                    headers[key] = req.Headers[key] ?? "";
            }

            var delay = DelayMs;
            if (delay > 0)
                await Task.Delay(delay, ct).ConfigureAwait(false);

            var currentRoutes = routes;
            var match = MockMatcher.Match(currentRoutes, method, rawPath, headers: headers,
                body: req.HasEntityBody && currentRoutes.Any(r => r.GraphQL != null) ? await new StreamReader(req.InputStream, Encoding.UTF8).ReadToEndAsync(ct).ConfigureAwait(false) : null);

            if (match != null)
            {
                var saved = match.Response;
                res.StatusCode = saved.Status >= 200 ? saved.Status : 200;   // a 1xx never ends a reply: a saved subscription has 101
                if (saved.Status >= 200 && !string.IsNullOrWhiteSpace(saved.Reason))
                    res.StatusDescription = saved.Reason;

                if (saved.Status >= 200) ApplyHeaders(res, saved.Headers);
                else res.ContentType = "application/json; charset=utf-8";   // the headers were those of the handshake

                var bytes = Encoding.UTF8.GetBytes(saved.Body ?? "");
                res.ContentLength64 = bytes.LongLength;
                await res.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);

                RecordHit(new MockHit(
                    DateTime.Now,
                    method,
                    rawPath,
                    res.StatusCode,
                    match.Route.Request.Name,
                    saved.Name,
                    true));
            }
            else
            {
                var body = MockMatcher.NotFoundJson(currentRoutes);
                var bytes = Encoding.UTF8.GetBytes(body);
                res.StatusCode = 404;
                res.ContentType = "application/json; charset=utf-8";
                res.ContentLength64 = bytes.LongLength;
                await res.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);

                RecordHit(new MockHit(
                    DateTime.Now,
                    method,
                    rawPath,
                    404,
                    null,
                    null,
                    false));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            try { res.OutputStream.Close(); } catch { }
            try { res.Close(); } catch { }
        }
    }

    static void ApplyHeaders(HttpListenerResponse res, string rawHeaders)
    {
        if (string.IsNullOrWhiteSpace(rawHeaders)) return;
        foreach (var line in rawHeaders.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Length == 0 || SkippedResponseHeaders.Contains(name)) continue;

            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                res.ContentType = value;
                continue;
            }

            try { res.Headers.Add(name, value); }
            catch (ArgumentException) { }
        }
    }

    void RecordHit(MockHit hit)
    {
        lock (gate)
        {
            log.Add(hit);
            if (log.Count > MaxLogEntries)
                log.RemoveAt(0);
        }
        HitRecorded?.Invoke(hit);
    }
}
