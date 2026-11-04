namespace Ghostman.Core.Models;

/// <summary>How every request is sent (ADR 0023). One global set, saved with the app data.</summary>
public class RequestSettings
{
    /// <summary>Seconds to wait for a response; 0 or less waits forever.</summary>
    public int TimeoutSeconds { get; set; } = 60;
    public bool FollowRedirects { get; set; } = true;
    /// <summary>False accepts any server certificate (self-signed development servers).</summary>
    public bool VerifyTls { get; set; } = true;
}
