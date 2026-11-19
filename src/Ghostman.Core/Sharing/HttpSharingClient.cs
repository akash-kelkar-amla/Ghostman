using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Talks to Ghostman.Server. <paramref name="token"/> supplies the access token for each call; <paramref name="rejected"/>
/// is told when the server refuses it, and the call is then made once more with whatever token comes next.
/// </summary>
public class HttpSharingClient(HttpClient http, Func<Task<string>> token, Action? rejected = null) : ISharingClient
{
    public async Task<string> CreateAsync(string name) =>
        (await Read<Created>(await Send(HttpMethod.Post, "v1/collections", new { name }))).Id;

    public async Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() =>
        await Read<List<SharedCollectionInfo>>(await Send(HttpMethod.Get, "v1/collections"));

    public async Task InviteAsync(string collectionId, string email) =>
        await Send(HttpMethod.Post, $"v1/collections/{Uri.EscapeDataString(collectionId)}/members", new { email });

    public async Task<IReadOnlyList<Member>> MembersAsync(string collectionId) =>
        await Read<List<Member>>(await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/members"));

    public async Task RemoveMemberAsync(string collectionId, string email) =>
        await Send(HttpMethod.Delete, $"v1/collections/{Uri.EscapeDataString(collectionId)}/members/{Uri.EscapeDataString(email)}");

    public async Task DeleteAsync(string collectionId) =>
        await Send(HttpMethod.Delete, $"v1/collections/{Uri.EscapeDataString(collectionId)}");

    public async Task<IReadOnlyList<Invitation>> InvitationsAsync() =>
        await Read<List<Invitation>>(await Send(HttpMethod.Get, "v1/invitations"));

    public async Task AcceptAsync(string collectionId) =>
        await Send(HttpMethod.Post, $"v1/invitations/{Uri.EscapeDataString(collectionId)}/accept");

    public async Task DeclineAsync(string collectionId) =>
        await Send(HttpMethod.Delete, $"v1/invitations/{Uri.EscapeDataString(collectionId)}");

    public async Task<ChangeSet> PullAsync(string collectionId, long since) =>
        await Read<ChangeSet>(await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/changes?since={since}"));

    public async Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) =>
        await Read<PushResult>(await Send(HttpMethod.Post, $"v1/collections/{Uri.EscapeDataString(collectionId)}/changes", changes, key));

    public async Task<PushResult?> ReceiptAsync(string collectionId, string key)
    {
        try { return await Read<PushResult>(await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/receipts/{Uri.EscapeDataString(key)}")); }
        catch (SharingException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { return null; } // never applied (or no longer visible: the pull says so)
    }

    record Created(string Id);

    async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null, string? key = null)
    {
        if (http.BaseAddress is not { } server || !SharingConfig.IsSafe(server))
            throw new InvalidOperationException("The sharing server must use https (plain http only for localhost).");
        var res = await Once();
        if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized && rejected != null)
        {
            res.Dispose();
            rejected();
            res = await Once();
        }
        if (!res.IsSuccessStatusCode)
        {
            var retryAfter = res.Headers.RetryAfter?.Delta
                ?? (res.Headers.RetryAfter?.Date is { } date ? (date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero) : null);
            if (retryAfter == null && res.Headers.TryGetValues("Retry-After", out var raw) && int.TryParse(raw.FirstOrDefault(), out var sec))
                retryAfter = TimeSpan.FromSeconds(sec);
            throw new SharingException(res.StatusCode, await Message(res), retryAfter);
        }
        return res;

        async Task<HttpResponseMessage> Once()
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token());
            if (body != null) req.Content = JsonContent.Create(body);
            if (key != null) req.Headers.Add("Idempotency-Key", key);
            return await http.SendAsync(req);
        }
    }

    static async Task<T> Read<T>(HttpResponseMessage res)
    {
        using (res) return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    static async Task<string> Message(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? res.ReasonPhrase ?? res.StatusCode.ToString() : text;
    }
}

/// <summary>The server refused a call (not signed in, no access, bad input, rate limited); <see cref="Status"/> tells which.</summary>
public class SharingException(System.Net.HttpStatusCode status, string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public System.Net.HttpStatusCode Status { get; } = status;
    /// <summary>When rate-limited (HTTP 429), how long the client should wait before retrying, if the server sent a Retry-After header.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    /// <summary>True when the request was throttled by the server (HTTP 429 Too Many Requests).</summary>
    public bool IsRateLimited => Status == System.Net.HttpStatusCode.TooManyRequests;
}
