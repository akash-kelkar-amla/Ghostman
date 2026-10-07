namespace Ghostman.Core.Models;

/// <summary>A response kept with a saved request. Plain data so it round-trips through JSON.</summary>
public class SavedResponse
{
    public int Status { get; set; }
    public string Reason { get; set; } = "";
    public long ElapsedMs { get; set; }
    public long SizeBytes { get; set; }
    public string Headers { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime SavedAt { get; set; }
}
