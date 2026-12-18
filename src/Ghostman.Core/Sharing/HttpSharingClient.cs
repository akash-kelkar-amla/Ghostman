using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Talks to Ghostman.Server. <paramref name="token"/> supplies the access token for each call; <paramref name="rejected"/>
/// is told when the server refuses it, and the call is then made once more with whatever token comes next.
/// </summary>
public class HttpSharingClient(HttpClient http, Func<Task<string>> token, Action? rejected = null, string? clientVersion = null) : ISharingClient
{
    public string ClientVersion { get; set; } = clientVersion ?? typeof(HttpSharingClient).Assembly.GetName().Version?.ToString() ?? "1.0.0";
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

    public async Task<ChangeSet> PullAsync(string collectionId, long since)
    {
        try
        {
            using var res = await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/changes?since={since}");
            var cs = (await res.Content.ReadFromJsonAsync<ChangeSet>())!;
            var headerFlag = res.Headers.TryGetValues("X-Ghostman-Full-Resync", out var v) && v.Any(x => x.Equals("true", StringComparison.OrdinalIgnoreCase));
            return headerFlag && !cs.FullResyncRequired ? cs with { FullResyncRequired = true } : cs;
        }
        catch (SharingException e) when (e.Status == System.Net.HttpStatusCode.Gone || e.IsFullResyncRequired)
        {
            return new ChangeSet(0, Array.Empty<RemoteItem>(), FullResyncRequired: true);
        }
    }

    public async Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) =>
        await Read<PushResult>(await Send(HttpMethod.Post, $"v1/collections/{Uri.EscapeDataString(collectionId)}/changes", changes, key));

    public async Task<PushResult?> ReceiptAsync(string collectionId, string key)
    {
        try { return await Read<PushResult>(await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/receipts/{Uri.EscapeDataString(key)}")); }
        catch (SharingException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { return null; } // never applied (or no longer visible: the pull says so)
    }

    public async Task<string> ExportAccountAsync()
    {
        using var res = await Send(HttpMethod.Get, "v1/account/export");
        return await res.Content.ReadAsStringAsync();
    }

    public async Task DeleteAccountAsync() =>
        await Send(HttpMethod.Delete, "v1/account");

    public async Task<ScopeInfo> GetPersonalWorkspaceAsync()
    {
        using var res = await Send(HttpMethod.Get, "v1/workspace/personal");
        return (await res.Content.ReadFromJsonAsync<ScopeInfo>())!;
    }

    public async Task<ChangeSet> PullScopeAsync(string scopeId, long since)
    {
        try
        {
            using var res = await Send(HttpMethod.Get, $"v1/scopes/{Uri.EscapeDataString(scopeId)}/changes?since={since}");
            var cs = (await res.Content.ReadFromJsonAsync<ChangeSet>())!;
            var headerFlag = res.Headers.TryGetValues("X-Ghostman-Full-Resync", out var v) && v.Any(x => x.Equals("true", StringComparison.OrdinalIgnoreCase));
            return headerFlag && !cs.FullResyncRequired ? cs with { FullResyncRequired = true } : cs;
        }
        catch (SharingException e) when (e.Status == System.Net.HttpStatusCode.Gone || e.IsFullResyncRequired)
        {
            return new ChangeSet(0, Array.Empty<RemoteItem>(), FullResyncRequired: true);
        }
    }

    public async Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key) =>
        await Read<PushResult>(await Send(HttpMethod.Post, $"v1/scopes/{Uri.EscapeDataString(scopeId)}/changes", changes, key));

    public async Task<PushResult?> ReceiptScopeAsync(string scopeId, string key)
    {
        try { return await Read<PushResult>(await Send(HttpMethod.Get, $"v1/scopes/{Uri.EscapeDataString(scopeId)}/receipts/{Uri.EscapeDataString(key)}")); }
        catch (SharingException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    public async Task<ServerStatusInfo> GetStatusAsync() =>
        await Read<ServerStatusInfo>(await Send(HttpMethod.Get, "v1/status"));

    public async Task<IReadOnlyList<TeamInfo>> ListTeamsAsync() =>
        await Read<List<TeamInfo>>(await Send(HttpMethod.Get, "v1/teams"));

    public async Task<TeamInfo> CreateTeamAsync(string name) =>
        await Read<TeamInfo>(await Send(HttpMethod.Post, "v1/teams", new { name }));

    public async Task RenameTeamAsync(string teamId, string name) =>
        await Send(HttpMethod.Patch, $"v1/teams/{Uri.EscapeDataString(teamId)}", new { name });

    public async Task DeleteTeamAsync(string teamId) =>
        await Send(HttpMethod.Delete, $"v1/teams/{Uri.EscapeDataString(teamId)}");

    public async Task<IReadOnlyList<TeamMember>> TeamMembersAsync(string teamId) =>
        await Read<List<TeamMember>>(await Send(HttpMethod.Get, $"v1/teams/{Uri.EscapeDataString(teamId)}/members"));

    public Task InviteTeamMemberAsync(string teamId, string email) =>
        InviteTeamMemberAsync(teamId, email, null);

    public async Task InviteTeamMemberAsync(string teamId, string email, string? role) =>
        await Send(HttpMethod.Post, $"v1/teams/{Uri.EscapeDataString(teamId)}/invites", new { email, role });

    public async Task ResendTeamInviteAsync(string teamId, string email) =>
        await Send(HttpMethod.Post, $"v1/teams/{Uri.EscapeDataString(teamId)}/invites/resend", new { email });

    public async Task UpdateTeamMemberRoleAsync(string teamId, string email, string role) =>
        await Send(HttpMethod.Patch, $"v1/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(email)}", new { role });

    public async Task TransferTeamOwnershipAsync(string teamId, string newOwnerEmail) =>
        await Send(HttpMethod.Post, $"v1/teams/{Uri.EscapeDataString(teamId)}/transfer-ownership", new { newOwnerEmail });

    public async Task RemoveTeamMemberAsync(string teamId, string email) =>
        await Send(HttpMethod.Delete, $"v1/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(email)}");

    public async Task<IReadOnlyList<TeamInvitation>> TeamInvitationsAsync() =>
        await Read<List<TeamInvitation>>(await Send(HttpMethod.Get, "v1/team-invitations"));

    public async Task AcceptTeamInvitationAsync(string teamId) =>
        await Send(HttpMethod.Post, $"v1/teams/{Uri.EscapeDataString(teamId)}/invites/accept");

    public async Task DeclineTeamInvitationAsync(string teamId) =>
        await Send(HttpMethod.Post, $"v1/teams/{Uri.EscapeDataString(teamId)}/invites/decline");

    public async Task<IReadOnlyList<CollectionTeamShare>> CollectionTeamsAsync(string collectionId) =>
        await Read<List<CollectionTeamShare>>(await Send(HttpMethod.Get, $"v1/collections/{Uri.EscapeDataString(collectionId)}/teams"));

    public async Task ShareCollectionWithTeamAsync(string collectionId, string teamId, string role = "editor") =>
        await Send(HttpMethod.Post, $"v1/collections/{Uri.EscapeDataString(collectionId)}/teams", new { teamId, role });

    public async Task UnshareCollectionWithTeamAsync(string collectionId, string teamId) =>
        await Send(HttpMethod.Delete, $"v1/collections/{Uri.EscapeDataString(collectionId)}/teams/{Uri.EscapeDataString(teamId)}");

    public async Task<IReadOnlyList<TeamRoleInfo>> TeamRolesAsync(string teamId) =>
        await Read<List<TeamRoleInfo>>(await Send(HttpMethod.Get, $"v1/teams/{Uri.EscapeDataString(teamId)}/roles"));

    public async Task UpsertTeamRoleAsync(string teamId, string roleName, IReadOnlyList<string> permissions) =>
        await Send(HttpMethod.Put, $"v1/teams/{Uri.EscapeDataString(teamId)}/roles/{Uri.EscapeDataString(roleName)}", new { permissions });

    public async Task DeleteTeamRoleAsync(string teamId, string roleName) =>
        await Send(HttpMethod.Delete, $"v1/teams/{Uri.EscapeDataString(teamId)}/roles/{Uri.EscapeDataString(roleName)}");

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
            var msg = await Message(res);
            var retryAfter = res.Headers.RetryAfter?.Delta
                ?? (res.Headers.RetryAfter?.Date is { } date ? (date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero) : null);
            if (retryAfter == null && res.Headers.TryGetValues("Retry-After", out var raw) && int.TryParse(raw.FirstOrDefault(), out var sec))
                retryAfter = TimeSpan.FromSeconds(sec);

            var isKillSwitch = (res.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable &&
                                (res.Headers.TryGetValues("X-Ghostman-KillSwitch", out var ks) && ks.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase))))
                               || (res.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && msg.Contains("maintenance", StringComparison.OrdinalIgnoreCase))
                               || (res.Headers.TryGetValues("X-Ghostman-KillSwitch", out var ks2) && ks2.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase)));

            var isClientOutdated = res.StatusCode == (System.Net.HttpStatusCode)426
                                  || (res.Headers.TryGetValues("X-Ghostman-Upgrade-Required", out var ur) && ur.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase)))
                                  || res.Headers.Contains("X-Ghostman-Min-Client-Version")
                                  || msg.Contains("update required", StringComparison.OrdinalIgnoreCase)
                                  || msg.Contains("upgrade required", StringComparison.OrdinalIgnoreCase)
                                  || msg.Contains("client is outdated", StringComparison.OrdinalIgnoreCase)
                                  || msg.Contains("minimum client version", StringComparison.OrdinalIgnoreCase);

            var isFullResync = res.StatusCode == System.Net.HttpStatusCode.Gone
                              || (res.Headers.TryGetValues("X-Ghostman-Full-Resync", out var fr) && fr.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase)))
                              || msg.Contains("full resync", StringComparison.OrdinalIgnoreCase);

            throw new SharingException(res.StatusCode, msg, retryAfter, isKillSwitch, isClientOutdated, isFullResync);
        }
        return res;

        async Task<HttpResponseMessage> Once()
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token());
            req.Headers.TryAddWithoutValidation("X-Ghostman-Client-Version", ClientVersion);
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

/// <summary>The server refused a call (not signed in, no access, bad input, rate limited, kill switch, outdated client); <see cref="Status"/> tells which.</summary>
public class SharingException(
    System.Net.HttpStatusCode status,
    string message,
    TimeSpan? retryAfter = null,
    bool isKillSwitchActive = false,
    bool isClientOutdated = false,
    bool isFullResyncRequired = false) : Exception(message)
{
    public System.Net.HttpStatusCode Status { get; } = status;
    /// <summary>When rate-limited (HTTP 429), how long the client should wait before retrying, if the server sent a Retry-After header.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    /// <summary>True when the request was throttled by the server (HTTP 429 Too Many Requests).</summary>
    public bool IsRateLimited => Status == System.Net.HttpStatusCode.TooManyRequests;
    /// <summary>True when the server has enabled the kill switch or maintenance mode (HTTP 503 Service Unavailable with X-Ghostman-KillSwitch).</summary>
    public bool IsKillSwitchActive { get; } = isKillSwitchActive;
    /// <summary>True when the server requires a newer client version to sync.</summary>
    public bool IsClientOutdated { get; } = isClientOutdated;
    /// <summary>True when the server indicates that tombstones were compacted and a full resync from revision 0 is required.</summary>
    public bool IsFullResyncRequired { get; } = isFullResyncRequired;
}
