namespace Ghostman.Core.Models;

/// <summary>Per-collection local mock server configuration (ADR 0081). Device-local, never synced.</summary>
public class MockConfig
{
    public const int DefaultPort = 4010;

    public int Port { get; set; } = DefaultPort;
    public int DelayMs { get; set; }
    public bool AutoStart { get; set; }
}
