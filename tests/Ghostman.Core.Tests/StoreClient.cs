using System.Text.Json;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>
/// The real server store behind the client boundary, with everything copied through JSON as HTTP would, so devices
/// never share objects. <paramref name="store"/> is asked on every call, so the server can be restarted under a
/// device. Faults are switched on by the test.
/// </summary>
class StoreClient(Func<ISharedStore> store, User user) : ISharingClient
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static T Wire<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Web), Web)!;

    public bool Offline;
    /// <summary>The server applies the next push but the answer never arrives.</summary>
    public bool LoseNextPushReply;
    /// <summary>The next push reaches the server twice (a retry below the engine); the second answer is the one delivered.</summary>
    public bool DuplicateNextPush;
    /// <summary>Runs once between this device's next pull and its push: whatever another device does at that moment.</summary>
    public Action? AfterNextPull;
    /// <summary>Ids of everything this device has ever put in a push, whether or not the answer arrived.</summary>
    public HashSet<string> Sent { get; } = new();

    public Task<ChangeSet> PullAsync(string id, long since)
    {
        if (Offline) throw new HttpRequestException("offline");
        var result = Wire(store().Pull(user, id, since));
        var then = AfterNextPull;
        AfterNextPull = null;
        then?.Invoke();
        return Task.FromResult(result);
    }

    public Task<PushResult> PushAsync(string id, IReadOnlyList<ItemChange> changes, string key)
    {
        if (Offline) throw new HttpRequestException("offline");
        foreach (var change in changes) Sent.Add(change.Id);
        var result = store().Push(user, id, Wire(changes), key);
        if (DuplicateNextPush) { DuplicateNextPush = false; result = store().Push(user, id, Wire(changes), key); }
        if (LoseNextPushReply) { LoseNextPushReply = false; throw new HttpRequestException("reply lost"); }
        return Task.FromResult(Wire(result));
    }

    public Task<PushResult?> ReceiptAsync(string id, string key)
    {
        if (Offline) throw new HttpRequestException("offline");
        return Task.FromResult(store().Receipt(user, id, key) is { } r ? Wire(r) : null);
    }

    public void ClearFaults() => (Offline, LoseNextPushReply, DuplicateNextPush, AfterNextPull) = (false, false, false, null);

    public Task<string> CreateAsync(string name) => throw new NotSupportedException();
    public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => throw new NotSupportedException();
    public Task InviteAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => throw new NotSupportedException();
    public Task RemoveMemberAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task DeleteAsync(string collectionId) => throw new NotSupportedException();
    public Task<IReadOnlyList<Invitation>> InvitationsAsync() => throw new NotSupportedException();
    public Task AcceptAsync(string collectionId) => throw new NotSupportedException();
    public Task DeclineAsync(string collectionId) => throw new NotSupportedException();
}
