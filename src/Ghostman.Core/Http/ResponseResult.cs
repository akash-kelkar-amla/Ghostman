namespace Ghostman.Core.Http;

public record ResponseResult(int Status, string Reason, long ElapsedMs, long SizeBytes, string Headers, string Body, string? Error);
