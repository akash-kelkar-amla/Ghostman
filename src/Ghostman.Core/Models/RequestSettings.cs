namespace Ghostman.Core.Models;

/// <summary>How every request is sent (ADR 0023) and how its text is edited. One global set, saved with the app data.</summary>
public class RequestSettings
{
    public const string DefaultEditorFont = "Cascadia Mono";
    /// <summary>Seconds to wait for a response; 0 or less waits forever.</summary>
    public int TimeoutSeconds { get; set; } = 60;
    public bool FollowRedirects { get; set; } = true;
    /// <summary>False accepts any server certificate (self-signed development servers).</summary>
    public bool VerifyTls { get; set; } = true;
    /// <summary>Keep the cookie jar between runs, encrypted beside the data (ADR 0077); off clears it when Ghostman closes.</summary>
    public bool PersistCookies { get; set; } = true;
    /// <summary>Spaces per indent level when Beautify formats a request body and in the response's Pretty view.</summary>
    public int BeautifyIndent { get; set; } = 2;
    /// <summary>Font of the code editors (bodies, responses, scripts); Consolas stands in when it is not installed.</summary>
    public string EditorFont { get; set; } = DefaultEditorFont;
    /// <summary>Font size of the code editors (WPF units; the UI text is 13).</summary>
    public int EditorFontSize { get; set; } = 12;
    /// <summary>Long lines in the code editors wrap instead of scrolling sideways.</summary>
    public bool WordWrap { get; set; } = true;
    /// <summary>When a bot check (Cloudflare) challenges a request, resend it through the browser engine (ADR 0043).</summary>
    public bool BrowserFallback { get; set; } = true;
    /// <summary>Hosts sent straight through the browser engine; a host is added when it challenges (ADR 0043).</summary>
    public List<string> BrowserHosts { get; set; } = [];
    /// <summary>Check GitHub Releases on startup for a newer version of Ghostman (ADR 0066).</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Version tag the user chose to skip in the update banner (ADR 0066).</summary>
    public string SkippedUpdateVersion { get; set; } = "";
    /// <summary>Gemini API key for AI features; encrypted at rest by Secrets.Transform. Falls back to GEMINI_API_KEY env var when empty.</summary>
    public string GeminiApiKey { get; set; } = "";
    /// <summary>Gemini model used by the AI assistant.</summary>
    public string GeminiModel { get; set; } = Ghostman.Core.Ai.GeminiProvider.DefaultModel;
    /// <summary>Multi-provider AI settings (HTTP APIs and local CLI agents, ADR 0093).</summary>
    public AiSettings Ai { get; set; } = new();
    /// <summary>The proxy requests go through (ADR 0076).</summary>
    public ProxySettings Proxy { get; set; } = new();
    /// <summary>Certificates presented to the hosts they name (mTLS, ADR 0076). Paths are per device.</summary>
    public List<ClientCertificate> ClientCertificates { get; set; } = [];
    /// <summary>PEM files of extra certificate authorities trusted alongside the system's (ADR 0076).</summary>
    public List<string> CaCertificatePaths { get; set; } = [];

    /// <summary>
    /// The settings <paramref name="request"/> is sent with (ADR 0086): this instance when it overrides nothing, else a
    /// shallow copy with its values on top. Shallow on purpose: <see cref="BrowserHosts"/> stays the global list.
    /// </summary>
    public RequestSettings For(RequestDef request)
    {
        if (request.TimeoutSeconds == null && request.FollowRedirects == null && request.VerifyTls == null) return this;
        var s = (RequestSettings)MemberwiseClone();
        s.TimeoutSeconds = request.TimeoutSeconds ?? TimeoutSeconds;
        s.FollowRedirects = request.FollowRedirects ?? FollowRedirects;
        s.VerifyTls = request.VerifyTls ?? VerifyTls;
        return s;
    }

    /// <summary>The certificate for <paramref name="host"/>, the first that matches; null when none does.</summary>
    public ClientCertificate? CertificateFor(string host) => ClientCertificates.FirstOrDefault(c => c.Matches(host));

    /// <summary>
    /// True when a request to <paramref name="host"/> must go directly, never through the browser engine (ADR 0076):
    /// the engine cannot use a manual proxy or a client certificate.
    /// </summary>
    public bool NeedsDirectSend(string host) => Proxy.Mode == ProxyMode.Manual || CertificateFor(host) != null;
    /// <summary>
    /// Full paths of the files the user chose with a file picker on this machine; a request uploads no other file
    /// (ADR 0084). Local only: settings are never synced, so a pulled or imported path is never on this list.
    /// </summary>
    public List<string> ChosenFiles { get; set; } = [];
}
