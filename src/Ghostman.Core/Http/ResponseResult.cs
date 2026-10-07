using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

public record ResponseResult(int Status, string Reason, long ElapsedMs, long SizeBytes, string Headers, string Body, string? Error)
{
    /// <summary>True when the server answered; false for network and URL failures.</summary>
    public bool IsHttpResponse => Error == null;

    public SavedResponse ToSaved(DateTime savedAt) =>
        new() { Name = $"{Status} {Reason} - {savedAt.ToLocalTime():g}", Status = Status, Reason = Reason, ElapsedMs = ElapsedMs, SizeBytes = SizeBytes, Headers = Headers, Body = Body, SavedAt = savedAt };

    public static ResponseResult FromSaved(SavedResponse s) =>
        new(s.Status, s.Reason, s.ElapsedMs, s.SizeBytes, s.Headers, s.Body, null);
}
