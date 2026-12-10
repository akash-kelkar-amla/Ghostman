using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Ghostman.Core.Security;
using Microsoft.Web.WebView2.Core;

namespace Ghostman.Desktop.Views;

/// <summary>
/// The Preview view of an HTML response (ADR 0075). On Windows with the WebView2 Runtime it renders the page in an
/// Edge engine of its own, with scripts, dev tools, host objects and web messages off, every navigation but the page
/// itself cancelled, and every sub-request blocked unless <see cref="LoadExternal"/> is on. Elsewhere it shows a
/// notice pointing at "Open in browser". The engine is created the first time the view is shown.
/// </summary>
public sealed class ResponsePreview : Decorator
{
    public static readonly StyledProperty<string> HtmlProperty = AvaloniaProperty.Register<ResponsePreview, string>(nameof(Html), "");
    public static readonly StyledProperty<bool> LoadExternalProperty = AvaloniaProperty.Register<ResponsePreview, bool>(nameof(LoadExternal));
    public static readonly StyledProperty<bool> IsActiveProperty = AvaloniaProperty.Register<ResponsePreview, bool>(nameof(IsActive));
    public static readonly DirectProperty<ResponsePreview, bool> InAppProperty =
        AvaloniaProperty.RegisterDirect<ResponsePreview, bool>(nameof(InApp), p => p.InApp);

    /// <summary>Shown where the page cannot be rendered in the app.</summary>
    public const string FallbackNotice = "The in-app preview needs Windows and the Microsoft Edge WebView2 Runtime. "
        + "Use Open in browser to see the page; scripts stay off there too.";

    /// <summary>The engine's own profile folder, never the bot-check engine's (set by the app; tests leave the default).</summary>
    public static string EngineFolder { get; set; } = Path.Combine(Path.GetTempPath(), "Ghostman", "PreviewEngine");

    /// <summary>Whether the page can be rendered here; tests replace it.</summary>
    internal static Func<bool> Supported { get; set; } = () => OperatingSystem.IsWindows() && RuntimeInstalled();

    bool inApp;

    public string Html { get => GetValue(HtmlProperty); set => SetValue(HtmlProperty, value); }
    public bool LoadExternal { get => GetValue(LoadExternalProperty); set => SetValue(LoadExternalProperty, value); }
    /// <summary>True while Preview is the chosen view; the engine starts the first time this turns on.</summary>
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    /// <summary>True when the page is rendered in the app; false when only the notice is shown.</summary>
    public bool InApp { get => inApp; private set => SetAndRaise(InAppProperty, ref inApp, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty && IsActive && Child == null) Start();
        else if ((change.Property == HtmlProperty || change.Property == LoadExternalProperty) && OperatingSystem.IsWindows())
            (Child as WebViewHost)?.Show();
    }

    void Start()
    {
        if (Supported() && OperatingSystem.IsWindows())
        {
            Child = new WebViewHost(this);
            InApp = true;
        }
        else FallBack(FallbackNotice);
    }

    /// <summary>Replaces the engine with the notice, e.g. when it could not start.</summary>
    internal void FallBack(string notice)
    {
        InApp = false;
        Child = new TextBlock
        {
            Name = "PreviewNotice",
            Text = notice,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8),
            Focusable = true,   // reachable by keyboard, so a screen reader reads it
            [AutomationProperties.NameProperty] = "Preview notice",
        };
    }

    static bool RuntimeInstalled()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString() != null; }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or DllNotFoundException or COMException) { return false; }
    }

    // ---- the rules, kept apart from the engine so they can be tested without one ----

    /// <summary>The page itself arrives as a string (about: / data:); nothing else may load in the main frame.</summary>
    internal static bool IsPageItself(string uri) =>
        uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sub-requests (images, styles, fonts, frames) load only inline, or over http / https when the user turned external
    /// resources on; file:, UNC and other schemes never load (a file:// image would send Windows credentials, #235).
    /// </summary>
    internal static bool AllowsResource(string uri, bool loadExternal) => IsPageItself(uri) || loadExternal && WebLinks.Web(uri) != null;

    /// <summary>A link the user may open in the system browser: http or https only.</summary>
    internal static Uri? LinkTarget(string uri) => WebLinks.Web(uri);

    /// <summary>NavigateToString takes at most 2 MB; a larger page is offered in the browser instead.</summary>
    internal const int MaxInAppChars = 1_500_000;

    internal const string TooLargePage = "<!DOCTYPE html><html><body style=\"font-family:sans-serif\"><p>This page is too large for the in-app preview. Use Open in browser to see it.</p></body></html>";

    /// <summary>The engine, inside a native child window. Windows only.</summary>
    [SupportedOSPlatform("windows")]
    sealed class WebViewHost : NativeControlHost
    {
        const uint WsChild = 0x40000000, WsVisible = 0x10000000, WsClipChildren = 0x02000000;

        readonly ResponsePreview owner;
        IntPtr window;
        CoreWebView2Environment? env;
        CoreWebView2Controller? controller;
        CoreWebView2? web;
        bool expectingPage;   // set just before NavigateToString: the one navigation allowed

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr window);

        public WebViewHost(ResponsePreview owner)
        {
            this.owner = owner;
            AutomationProperties.SetName(this, "Response preview");
        }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            window = CreateWindowExW(0, "Static", "", WsChild | WsVisible | WsClipChildren, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (window == IntPtr.Zero) return base.CreateNativeControlCore(parent);
            _ = StartAsync(window);
            return new PlatformHandle(window, "HWND");
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            controller?.Close();
            (controller, web) = (null, null);
            if (window != IntPtr.Zero) DestroyWindow(window);
            window = IntPtr.Zero;
            base.DestroyNativeControlCore(control);
        }

        async Task StartAsync(IntPtr parent)
        {
            try
            {
                env ??= await CoreWebView2Environment.CreateAsync(null, EngineFolder);
                var made = await env.CreateCoreWebView2ControllerAsync(parent);
                if (parent != window) { made.Close(); return; }   // the native window went while the engine started
                controller = made;
                Harden(made.CoreWebView2);
                web = made.CoreWebView2;
                Fit();
                Show();
            }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                owner.FallBack($"The in-app preview could not start ({e.Message}). Use Open in browser to see the page; scripts stay off there too.");
            }
        }

        void Harden(CoreWebView2 w)
        {
            var s = w.Settings;
            s.IsScriptEnabled = false;
            s.AreDefaultScriptDialogsEnabled = false;
            s.IsWebMessageEnabled = false;
            s.AreDevToolsEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsStatusBarEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;

            w.NavigationStarting += (_, e) =>
            {
                var page = expectingPage && IsPageItself(e.Uri);
                expectingPage = false;
                if (page) return;
                e.Cancel = true;
                if (e.IsUserInitiated) Offer(e.Uri);
            };
            w.FrameNavigationStarting += (_, e) => { if (!AllowsResource(e.Uri, owner.LoadExternal)) e.Cancel = true; };
            w.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;   // never a second window; a clicked target="_blank" link is offered like any other
                if (e.IsUserInitiated) Offer(e.Uri);
            };
            w.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            w.WebResourceRequested += (_, e) =>
            {
                if (!AllowsResource(e.Request.Uri, owner.LoadExternal))
                    e.Response = env!.CreateWebResourceResponse(null, 403, "Blocked by Ghostman", "");
            };
            w.DownloadStarting += (_, e) => e.Cancel = true;
            w.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            w.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
            w.ProcessFailed += (_, _) =>
            {
                controller?.Close();
                (controller, web) = (null, null);
                owner.FallBack("The in-app preview stopped. Use Open in browser to see the page; scripts stay off there too.");
            };
        }

        /// <summary>Renders the current page; called when the page or the external-resources toggle changes.</summary>
        public void Show()
        {
            if (web == null) return;
            var html = owner.Html;
            expectingPage = true;
            web.NavigateToString(html.Length > MaxInAppChars ? TooLargePage : html.Length == 0 ? "<html></html>" : html);
        }

        void Offer(string uri)
        {
            if (LinkTarget(uri) is not { } target || TopLevel.GetTopLevel(this) is not Window top) return;
            Dispatcher.UIThread.Post(async () =>
            {
                if (await MessageDialog.Show(top, $"Open this link in your browser?\n\n{target.AbsoluteUri}", yesNo: true))
                    Shell.OpenWithShell(target.AbsoluteUri);
            });
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            Fit();
        }

        void Fit()
        {
            if (controller == null) return;
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        }
    }
}
