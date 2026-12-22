using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <param name="ViaBrowser">Sent through the browser engine because the host has a bot check (ADR 0043).</param>
/// <param name="RedirectedTo">The URL the response came from when redirects were followed to another address (#54); null otherwise.</param>
/// <param name="ErrorDetail">The framework's own text for a failure, kept for the status tooltip when <paramref name="Error"/> is a plain-language version (#59).</param>
/// <param name="Streamed">The body is the messages of a GraphQL subscription as a JSON array (ADR 0094).</param>
/// <param name="BotCheckBlocked">The answer is a bot-check challenge that could not be sent again through a browser engine (none on this OS, or the setting is off; ADR 0064).</param>
public record ResponseResult(int Status, string Reason, long ElapsedMs, long SizeBytes, string Headers, string Body, string? Error, bool ViaBrowser = false,
    bool BotCheckBlocked = false, string? ErrorDetail = null, string? RedirectedTo = null, bool Streamed = false)
{
    /// <summary>True when the server answered; false for network and URL failures.</summary>
    public bool IsHttpResponse => Error == null;

    public SavedResponse ToSaved(DateTime savedAt) =>
        new() { Name = $"{Status} {Reason} - {savedAt.ToLocalTime():g}", Status = Status, Reason = Reason, ElapsedMs = ElapsedMs, SizeBytes = SizeBytes, Headers = Headers, Body = Body, SavedAt = savedAt };

    public static ResponseResult FromSaved(SavedResponse s) =>
        new(s.Status, s.Reason, s.ElapsedMs, s.SizeBytes, s.Headers, s.Body, null);
}
