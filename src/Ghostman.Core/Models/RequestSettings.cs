namespace Ghostman.Core.Models;

/// <summary>How every request is sent (ADR 0023). One global set, saved with the app data.</summary>
public class RequestSettings
{
    /// <summary>Seconds to wait for a response; 0 or less waits forever.</summary>
    public int TimeoutSeconds { get; set; } = 60;
    public bool FollowRedirects { get; set; } = true;
    /// <summary>False accepts any server certificate (self-signed development servers).</summary>
    public bool VerifyTls { get; set; } = true;
    /// <summary>Spaces per indent level when Beautify formats a request body and in the response's Pretty view.</summary>
    public int BeautifyIndent { get; set; } = 2;
    /// <summary>When a bot check (Cloudflare) challenges a request, resend it through the browser engine (ADR 0043).</summary>
    public bool BrowserFallback { get; set; } = true;
    /// <summary>Hosts sent straight through the browser engine; a host is added when it challenges (ADR 0043).</summary>
    public List<string> BrowserHosts { get; set; } = [];
}
