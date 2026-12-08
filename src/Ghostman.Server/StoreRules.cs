using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// Pure, storage-agnostic sharing and sync rules shared by <see cref="SharedStore"/> and <see cref="PgSharedStore"/>.
/// Keeps base-revision conflict detection, <see cref="StoreLimits"/> cap evaluation (with shrink-by-delete allowance),
/// full-resync / compaction checks, tombstone/receipt rules, and validation identical across both stores.
/// </summary>
internal static class StoreRules
{
    internal static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string Norm(string email) => (email ?? "").Trim().ToLowerInvariant();

    public static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidInputException("A collection needs a name.");
    }

    public static void CheckInvite(string email)
    {
        if (!email.Contains('@') || email.Length < 3) throw new InvalidInputException("Enter a valid email address.");
    }

    public static void ValidateScopeItems(string scopeKind, IReadOnlyList<ItemChange> changes)
    {
        if (scopeKind != "personal" && changes.Any(ch => ch.Environment != null || ch.Globals != null))
            throw new InvalidInputException("Environments and globals can only be synced to a personal workspace.");
    }

    public static bool ShouldFullResync(long since, long compactedRevision) =>
        since > 0 && since < compactedRevision;

    public static bool IsTombstone(RemoteItem item) =>
        item.Request == null &&
        item.Folder == null &&
        item.Collection == null &&
        item.Environment == null &&
        item.Globals == null;

    public static string Kind(RemoteItem item) =>
        item.Request != null ? "request" :
        item.Folder != null ? "folder" :
        item.Collection != null ? "collection" :
        item.Environment != null ? "environment" :
        item.Globals != null ? "globals" : "deleted";

    public static string? Body(RemoteItem item) =>
        item.Request != null ? JsonSerializer.Serialize(item.Request) :
        item.Folder != null ? JsonSerializer.Serialize(item.Folder) :
        item.Collection != null ? JsonSerializer.Serialize(item.Collection) :
        item.Environment != null ? JsonSerializer.Serialize(item.Environment) :
        item.Globals != null ? JsonSerializer.Serialize(item.Globals) : null;

    public static RemoteItem DeserializeItem(string id, long revision, string kind, string? body, string? updatedBy) =>
        new(
            id,
            revision,
            kind == "request" && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<RequestDef>(body) : null,
            kind == "folder" && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<Folder>(body) : null,
            updatedBy,
            kind == "collection" && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<CollectionDef>(body, JsonOptions) : null,
            kind == "environment" && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<EnvironmentDef>(body, JsonOptions) : null,
            kind == "globals" && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<GlobalsDef>(body, JsonOptions) : null
        );

    /// <summary>Bytes an item counts for against the caps: its JSON as stored.</summary>
    public static long Size(RemoteItem item) => JsonSerializer.SerializeToUtf8Bytes(item).Length;

    static string Mb(long bytes) => $"{bytes / 1_000_000.0:0.#} MB";

    /// <summary>Refuses a malformed change or one item over the request cap, before anything is looked at.</summary>
    public static void Check(IReadOnlyList<ItemChange> changes, StoreLimits caps)
    {
        foreach (var ch in changes)
        {
            var kinds = (ch.Request != null ? 1 : 0) + (ch.Folder != null ? 1 : 0) + (ch.Collection != null ? 1 : 0)
                + (ch.Environment != null ? 1 : 0) + (ch.Globals != null ? 1 : 0);
            if (string.IsNullOrEmpty(ch.Id) || kinds > 1
                || (ch.Request != null && ch.Request.Id != ch.Id)
                || (ch.Folder != null && ch.Folder.Id != ch.Id)
                || (ch.Collection != null && ch.Collection.Id != ch.Id)
                || (ch.Environment != null && ch.Environment.Id != ch.Id))
                throw new InvalidInputException("A change needs an id matching its request, folder, collection, or environment (and not more than one).");
        }
        foreach (var ch in changes.Where(c => c.Request != null || c.Folder != null || c.Collection != null || c.Environment != null || c.Globals != null))
            if (Size(new RemoteItem(ch.Id, 0, ch.Request, ch.Folder, null, ch.Collection, ch.Environment, ch.Globals)) is var size && size > caps.MaxRequestBytes)
                throw new TooLargeException($"\"{ch.Request?.Name ?? ch.Folder?.Name ?? ch.Collection?.Name ?? ch.Environment?.Name ?? "Globals"}\" is {Mb(size)} with its saved responses; the server takes at most {Mb(caps.MaxRequestBytes)} per request. Delete saved responses or shorten the body.");
    }

    public static void CheckCollectionCap(string name, long before, long after, StoreLimits caps)
    {
        if (after > caps.MaxCollectionBytes && after > before)
            throw new TooLargeException($"This would make \"{name}\" {Mb(after)}; the server takes at most {Mb(caps.MaxCollectionBytes)} per collection. Delete saved responses or requests you no longer need.");
    }

    public static void CheckStoreCap(long totalAfter, long before, long after, StoreLimits caps)
    {
        if (after > before && totalAfter > caps.MaxStoreBytes)
            throw StoreFull(caps);
    }

    public static TooLargeException StoreFull(StoreLimits caps) =>
        new($"The sharing server is full ({Mb(caps.MaxStoreBytes)} in all). Ask its administrator to raise Data:MaxStoreBytes.");

    public static (List<RemoteItem> Accepted, List<RemoteItem> Conflicts) EvaluatePush(
        IReadOnlyList<ItemChange> changes,
        string updatedBy,
        ref long revision,
        Func<string, RemoteItem?> getCurrent,
        Action<RemoteItem, RemoteItem?> applyAccepted)
    {
        var ok = new List<RemoteItem>();
        var bad = new List<RemoteItem>();
        foreach (var ch in changes)
        {
            var cur = getCurrent(ch.Id);
            if ((cur?.Revision ?? 0) != ch.BaseRevision)
            {
                bad.Add(cur ?? new RemoteItem(ch.Id, 0, null));
                continue;
            }
            var item = new RemoteItem(ch.Id, ++revision, ch.Request, ch.Folder, updatedBy, ch.Collection, ch.Environment, ch.Globals);
            applyAccepted(item, cur);
            ok.Add(item with { Request = null, Folder = null, Collection = null, Environment = null, Globals = null });
        }
        return (ok, bad);
    }

    /// <summary>Only a push that changed something leaves a receipt (ids and revisions only; conflicts are found again by the next sync).</summary>
    public static PushResult? CreateReceipt(long revision, IReadOnlyList<RemoteItem> accepted, string? key) =>
        accepted.Count > 0 && key != null ? new PushResult(revision, accepted, []) : null;
}
