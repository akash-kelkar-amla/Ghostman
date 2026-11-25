using System.Net.Http.Headers;
using System.Text.Json;

namespace Ghostman.Core.Updates;

public sealed record ReleaseInfo(string Version, string ReleaseUrl, string? Notes = null, DateTimeOffset? PublishedAt = null);

public sealed record UpdateCheckResult(bool IsUpdateAvailable, string CurrentVersion, ReleaseInfo? Latest = null, string? Error = null);

public interface IUpdateChecker
{
    Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default);
}

/// <summary>Checks GitHub Releases (or GHOSTMAN_UPDATE_URL) for a newer Ghostman release (ADR 0066).</summary>
public sealed class UpdateChecker : IUpdateChecker
{
    public const string DefaultEndpoint = "https://api.github.com/repos/akash-kelkar-amla/Ghostman/releases/latest";

    static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    readonly HttpClient http;
    readonly string endpointUrl;
    readonly string currentVersion;

    public UpdateChecker(HttpClient? http = null, string? endpointUrl = null, string? currentVersion = null)
    {
        this.http = http ?? SharedHttp;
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

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.ParseAdd($"Ghostman/{currentVersion}");

            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return new UpdateCheckResult(false, currentVersion, Error: $"Update check failed ({(int)res.StatusCode} {res.ReasonPhrase}).");

            await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            return ParseRelease(doc.RootElement, currentVersion);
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
