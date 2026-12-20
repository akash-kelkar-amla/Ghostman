using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Microsoft.Web.WebView2.Core;

namespace Ghostman.Desktop.Http;

/// <summary>
/// Sends requests through Edge's engine (WebView2) for hosts behind a bot check (ADR 0043, 0064). A copy of
/// Ghostman.App's handler until WPF is retired: the same origin rule, fetch script and checks; only the hidden parent
/// (a plain Win32 popup), the dispatcher and the "Bot check" window are Avalonia / Win32 here. A fix to one is made to both.
/// It opens the request's own origin first, so the check runs in a real browser, then sends the request as a
/// same-origin <c>fetch</c>. A check that does not clear by itself is shown to the user; Ghostman never answers one.
/// One hidden engine, created on first use; one request at a time, on the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BrowserEngineHandler(string userDataFolder) : HttpMessageHandler
{
    static readonly TimeSpan SelfClearWait = TimeSpan.FromSeconds(10);
    const uint WsPopup = 0x80000000;

    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, TaskCompletionSource<JsonElement>> pending = [];
    IntPtr hidden;                      // the engine's parent while nobody needs to see it: a popup that is never shown
    CoreWebView2Controller? controller;
    CoreWebView2? web;
    string? origin;                     // the origin the page is on; requests and messages are accepted only for it
    bool verifyTls = true;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    static extern bool DestroyWindow(IntPtr window);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(ct);
        await gate.WaitAsync(ct);
        try { return await Dispatcher.UIThread.InvokeAsync(() => SendOnUiAsync(request, body, ct)); }
        finally { gate.Release(); }
    }

    async Task<HttpResponseMessage> SendOnUiAsync(HttpRequestMessage request, byte[]? body, CancellationToken ct)
    {
        var settings = request.Options.TryGetValue(RequestExecutor.SettingsOption, out var s) ? s : new RequestSettings();
        verifyTls = settings.VerifyTls;
        var uri = request.RequestUri!;
        var page = await EngineAsync();
        await OpenOriginAsync(page, uri.GetLeftPart(UriPartial.Authority), uri.Host, ct);

        var id = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = reply;
        try
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .SelectMany(h => h.Value.Select(v => new[] { h.Key, v }));
            var payload = JsonSerializer.Serialize(new
            {
                id, url = uri.AbsoluteUri, method = request.Method.Method, headers,
                body = body == null ? null : Convert.ToBase64String(body),
                redirect = settings.FollowRedirects ? "follow" : "manual",
            });
            await page.ExecuteScriptAsync(FetchScript.Replace("__PAYLOAD__", payload));
            using (ct.Register(() => reply.TrySetCanceled(ct)))
                return ToResponse(await reply.Task, request);
        }
        finally { pending.Remove(id); }
    }

    // Runs in the page. Bodies travel as base64 so binary content survives; headers as pairs so repeats survive.
    const string FetchScript = """
        (async (p) => {
          const post = m => chrome.webview.postMessage(Object.assign({ id: p.id }, m));
          try {
            const init = { method: p.method, headers: p.headers, redirect: p.redirect, credentials: 'include', cache: 'no-store' };
            if (p.body !== null) init.body = Uint8Array.from(atob(p.body), c => c.charCodeAt(0));
            const r = await fetch(p.url, init);
            if (r.type === 'opaqueredirect') { post({ error: 'The response is a redirect, which the Edge engine cannot show while "Follow redirects" is off. Turn it on in Settings to follow it.' }); return; }
            const bytes = new Uint8Array(await r.arrayBuffer());
            let bin = '';
            for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
            post({ status: r.status, reason: r.statusText, headers: [...r.headers], body: btoa(bin) });
          } catch (e) {
            post({ error: 'The Edge engine could not send the request: ' + e.message });
          }
        })(__PAYLOAD__);
        """;

    static HttpResponseMessage ToResponse(JsonElement reply, HttpRequestMessage request)
    {
        if (reply.TryGetProperty("error", out var error)) throw new HttpRequestException(error.GetString());
        var res = new HttpResponseMessage((HttpStatusCode)reply.GetProperty("status").GetInt32())
        {
            RequestMessage = request,
            Content = new ByteArrayContent(Convert.FromBase64String(reply.GetProperty("body").GetString() ?? "")),
        };
        if (reply.GetProperty("reason").GetString() is { Length: > 0 } reason) res.ReasonPhrase = reason;
        foreach (var pair in reply.GetProperty("headers").EnumerateArray())
        {
            var (name, value) = (pair[0].GetString()!, pair[1].GetString()!);
            if (!res.Headers.TryAddWithoutValidation(name, value)) res.Content.Headers.TryAddWithoutValidation(name, value);
        }
        return res;
    }

    // ---- the engine ----

    async Task<CoreWebView2> EngineAsync()
    {
        if (web != null) return web;
        CoreWebView2Environment env;
        try { env = await CoreWebView2Environment.CreateAsync(null, userDataFolder); }
        catch (WebView2RuntimeNotFoundException)
        {
            throw new HttpRequestException("This host has a bot check, and sending through the Edge engine needs the Microsoft Edge WebView2 Runtime. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and send again.");
        }
        if (hidden == IntPtr.Zero)
        {
            hidden = CreateWindowExW(0, "Static", "Ghostman browser engine", WsPopup, 0, 0, 1024, 768, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hidden == IntPtr.Zero) throw new HttpRequestException("The Edge engine could not start: no window for it.");
        }
        controller = await env.CreateCoreWebView2ControllerAsync(hidden);
        controller.Bounds = new System.Drawing.Rectangle(0, 0, 1024, 768);
        var w = controller.CoreWebView2;
        w.Settings.AreDevToolsEnabled = false;
        w.Settings.AreDefaultContextMenusEnabled = false;
        w.Settings.AreHostObjectsAllowed = false;
        w.Settings.IsStatusBarEnabled = false;
        w.Settings.IsZoomControlEnabled = false;
        w.NewWindowRequested += (_, e) => e.Handled = true;
        w.DownloadStarting += (_, e) => e.Cancel = true;
        w.NavigationStarting += (_, e) => { if (Origin(e.Uri) != origin) e.Cancel = true; };   // the page never leaves the request's origin
        w.ServerCertificateErrorDetected += (_, e) => e.Action = verifyTls
            ? CoreWebView2ServerCertificateErrorAction.Default : CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        w.WebMessageReceived += (_, e) =>
        {
            if (Origin(e.Source) != origin) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.TryGetProperty("id", out var id) && pending.TryGetValue(id.GetString() ?? "", out var reply))
                reply.TrySetResult(doc.RootElement.Clone());
        };
        w.ProcessFailed += (_, _) =>
        {
            foreach (var reply in pending.Values) reply.TrySetException(new HttpRequestException("The Edge engine stopped. Send again to restart it."));
            controller?.Close();
            controller = null;
            web = null;
            origin = null;
        };
        return web = w;
    }

    static string? Origin(string? uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : null;

    // Puts the page on the request's origin and waits until no check is showing: first on its own, then with the user.
    async Task OpenOriginAsync(CoreWebView2 page, string target, string host, CancellationToken ct)
    {
        if (origin == target && !await NotReadyAsync(page)) return;
        origin = target;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done(object? _, CoreWebView2NavigationCompletedEventArgs __) => loaded.TrySetResult();
        page.NavigationCompleted += Done;
        try
        {
            page.Navigate(target + "/");
            using (ct.Register(() => loaded.TrySetCanceled(ct))) await loaded.Task;
        }
        finally { page.NavigationCompleted -= Done; }

        var waited = System.Diagnostics.Stopwatch.StartNew();
        CheckWindow? window = null;
        try
        {
            while (await NotReadyAsync(page))
            {
                if (window == null && waited.Elapsed > SelfClearWait) window = new CheckWindow(controller!, hidden, host);
                if (window?.ClosedByUser == true)
                    throw new HttpRequestException($"The bot check for {host} was not completed, so the request was not sent.");
                await Task.Delay(500, ct);
            }
        }
        finally { window?.Release(); }

        var href = JsonSerializer.Deserialize<string>(await page.ExecuteScriptAsync("location.href"));
        if (Origin(href) != target)
            throw new HttpRequestException($"The Edge engine could not open {target}: it was sent to another site.");
    }

    // Still loading, or a check is showing: Cloudflare's challenge page sets _cf_chl_opt, and its title is the fallback.
    static async Task<bool> NotReadyAsync(CoreWebView2 page) =>
        await page.ExecuteScriptAsync("document.readyState !== 'complete' || !!window._cf_chl_opt || document.title === 'Just a moment...'") == "true";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            controller?.Close();
            if (hidden != IntPtr.Zero) DestroyWindow(hidden);
            gate.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Shows the engine to the user while a check needs them; closing it gives up on the request.</summary>
    sealed class CheckWindow : Window
    {
        readonly CoreWebView2Controller controller;
        readonly IntPtr hiddenParent;
        readonly Border host = new();
        public bool ClosedByUser { get; private set; }

        public CheckWindow(CoreWebView2Controller controller, IntPtr hiddenParent, string hostName)
        {
            this.controller = controller;
            this.hiddenParent = hiddenParent;
            Title = $"Bot check: {hostName}";
            Width = 560;
            Height = 680;
            CanMinimize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();
            var hint = new TextBlock
            {
                Text = $"{hostName} wants to check that a person is sending this request. Complete the check below and Ghostman sends the request. Close this window to give up.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 10, 12, 10),
            };
            hint[!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextBrush").ToBinding();
            DockPanel.SetDock(hint, Dock.Top);
            Content = new DockPanel { Children = { hint, host } };
            host.SizeChanged += (_, _) => Fit();
            // The engine goes back to its hidden parent before this window's handle is destroyed, or it would go with it.
            Closing += (_, _) => GiveBack();
            Closed += (_, _) => ClosedByUser = true;
            var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (owner is { IsVisible: true }) Show(owner); else Show();
            controller.ParentWindow = TryGetPlatformHandle()?.Handle ?? hiddenParent;
            Fit();
            controller.IsVisible = true;
        }

        void Fit()
        {
            if (host.Bounds.Width == 0) UpdateLayout();
            var scale = RenderScaling;
            var at = host.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
            controller.Bounds = new System.Drawing.Rectangle((int)(at.X * scale), (int)(at.Y * scale),
                (int)(host.Bounds.Width * scale), (int)(host.Bounds.Height * scale));
        }

        void GiveBack()
        {
            controller.ParentWindow = hiddenParent;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1024, 768);
        }

        /// <summary>Closes the window once the check has cleared, unless the user already closed it.</summary>
        public void Release()
        {
            if (!ClosedByUser) Close();
        }
    }
}
