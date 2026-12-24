using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Ghostman.Core.Updates;

public sealed record ReleaseInfo(string Version, string ReleaseUrl, string? Notes = null, DateTimeOffset? PublishedAt = null);

/// <summary><paramref name="RateLimitedUntil"/> is set when GitHub refused the check for its rate limit (DateTimeOffset.MaxValue: reset time unknown).</summary>
public sealed record UpdateCheckResult(bool IsUpdateAvailable, string CurrentVersion, ReleaseInfo? Latest = null, string? Error = null,
    DateTimeOffset? RateLimitedUntil = null);

public interface IUpdateChecker
{
    /// <summary>The Microsoft Store installs the updates, so Ghostman does not look for a release or offer a download (ADR 0097).</summary>
    bool UpdatedByStore => false;

    Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default);
}

/// <summary>Checks GitHub Releases (or GHOSTMAN_UPDATE_URL) for a newer Ghostman release (ADR 0066).
/// The anonymous API allows 60 calls an hour per IP, so the checker keeps the last ETag and result (a 304 costs nothing)
/// and, once rate-limited, answers from memory until GitHub's reset time instead of calling again.</summary>
public sealed class UpdateChecker : IUpdateChecker
{
    public const string DefaultEndpoint = "https://api.github.com/repos/akash-kelkar-amla/Ghostman/releases/latest";

    static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    readonly HttpClient http;
    readonly string endpointUrl;
    readonly string currentVersion;
    readonly TimeProvider clock;
    string? etag;
    UpdateCheckResult? lastResult;
    UpdateCheckResult? rateLimited;

    public UpdateChecker(HttpClient? http = null, string? endpointUrl = null, string? currentVersion = null, TimeProvider? clock = null)
    {
        this.http = http ?? SharedHttp;
        this.clock = clock ?? TimeProvider.System;
        var envUrl = Environment.GetEnvironmentVariable("GHOSTMAN_UPDATE_URL");
        this.endpointUrl = !string.IsNullOrWhiteSpace(endpointUrl)
            ? endpointUrl
            : !string.IsNullOrWhiteSpace(envUrl)
                ? envUrl
                : DefaultEndpoint;
        this.currentVersion = string.IsNullOrWhiteSpace(currentVersion) ? AppVersion.Current : currentVersion;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri))
            return new UpdateCheckResult(false, currentVersion, Error: "Invalid update endpoint URL.");

        if (rateLimited is { RateLimitedUntil: { } limitedUntil } limited && limitedUntil > clock.GetUtcNow())
            return limited;
        rateLimited = null;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.ParseAdd($"Ghostman/{currentVersion}");
            if (etag != null && lastResult != null)
                req.Headers.TryAddWithoutValidation("If-None-Match", etag);

            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.NotModified && lastResult != null)
                return lastResult;
            if (RateLimitReset(res) is { } until)
                return rateLimited = new UpdateCheckResult(false, currentVersion,
                    Error: "GitHub's update check limit was reached.", RateLimitedUntil: until);
            if (!res.IsSuccessStatusCode)
                return new UpdateCheckResult(false, currentVersion, Error: $"Update check failed ({(int)res.StatusCode} {res.ReasonPhrase}).");

            await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var result = ParseRelease(doc.RootElement, currentVersion);
            if (result.Error == null && res.Headers.ETag is { } tag)
                (etag, lastResult) = (tag.ToString(), result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new UpdateCheckResult(false, currentVersion, Error: ex.Message);
        }
    }

    /// <summary>When GitHub refused the call for its rate limit (403 or 429 with remaining 0 or Retry-After), the time it resets; otherwise null.</summary>
    DateTimeOffset? RateLimitReset(HttpResponseMessage res)
    {
        if (res.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) return null;
        var remaining = Header(res, "X-RateLimit-Remaining");
        var retryAfter = res.Headers.RetryAfter;
        if (res.StatusCode == HttpStatusCode.Forbidden && remaining != "0" && retryAfter == null) return null; // a real 403

        if (retryAfter?.Delta is { } delta) return clock.GetUtcNow() + delta;
        if (retryAfter?.Date is { } date) return date;
        if (long.TryParse(Header(res, "X-RateLimit-Reset"), out var epoch)) return DateTimeOffset.FromUnixTimeSeconds(epoch);
        return DateTimeOffset.MaxValue;
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    public static UpdateCheckResult ParseRelease(JsonElement root, string currentVersion)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return new UpdateCheckResult(false, currentVersion, Error: "Unexpected release response.");

        if (TryGetBool(root, "draft") || TryGetBool(root, "prerelease"))
            return new UpdateCheckResult(false, currentVersion);

        var tag = TryGetString(root, "tag_name");
        var htmlUrl = TryGetString(root, "html_url");
        if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(htmlUrl))
            return new UpdateCheckResult(false, currentVersion, Error: "Release metadata is missing tag_name or html_url.");

        if (!SemVer.TryParse(tag, out var latestVer) || !SemVer.TryParse(currentVersion, out var currentVer))
            return new UpdateCheckResult(false, currentVersion, Error: "Could not parse version.");

        DateTimeOffset? published = null;
        if (TryGetString(root, "published_at") is { } pubStr && DateTimeOffset.TryParse(pubStr, out var dto))
            published = dto;

        var notes = TryGetString(root, "body");
        var info = new ReleaseInfo(latestVer.ToString(), htmlUrl, notes, published);
        var isNewer = latestVer.CompareTo(currentVer) > 0;
        return new UpdateCheckResult(isNewer, currentVersion, isNewer ? info : null);
    }

    static string? TryGetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    static bool TryGetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;
}
