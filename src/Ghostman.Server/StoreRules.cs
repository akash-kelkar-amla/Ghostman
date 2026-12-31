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

    // Field lengths (#230): generous for real use, small enough that no field can carry a payload.
    public const int MaxNameLength = 200, MaxEmailLength = 254, MaxKeyLength = 128, MaxItemIdLength = 64;

    public static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidInputException("A collection needs a name.");
        if (name.Trim().Length > MaxNameLength) throw new InvalidInputException($"A collection name can be at most {MaxNameLength} characters.");
    }

    public static void CheckInvite(string email)
    {
        if (!email.Contains('@') || email.Length < 3 || email.Length > MaxEmailLength) throw new InvalidInputException("Enter a valid email address.");
    }

    public static void CheckKey(string? key)
    {
        if (key?.Length > MaxKeyLength) throw new InvalidInputException($"An Idempotency-Key can be at most {MaxKeyLength} characters.");
    }

    public static void CheckOwnedCount(int owned, StoreLimits caps)
    {
        if (owned >= caps.MaxOwnedCollections)
            throw new InvalidInputException($"You own {owned} shared collections, the most this server allows. Delete one you no longer need first.");
    }

    /// <summary><paramref name="seats"/>: members and open invites of the collection; <paramref name="openToAddress"/>: open invites to the address, anywhere.</summary>
    public static void CheckInviteCaps(int seats, int openToAddress, StoreLimits caps)
    {
        if (seats >= caps.MaxSeatsPerCollection)
            throw new InvalidInputException($"This collection has {seats} members and invites, the most this server allows. Remove one first.");
        if (openToAddress >= caps.MaxOpenInvitesPerAddress)
            throw new InvalidInputException("That address has too many invites it has not answered yet.");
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
            if (string.IsNullOrEmpty(ch.Id) || ch.Id.Length > MaxItemIdLength || kinds > 1
                || (ch.Request != null && ch.Request.Id != ch.Id)
                || (ch.Folder != null && ch.Folder.Id != ch.Id)
                || (ch.Collection != null && ch.Collection.Id != ch.Id)
                || (ch.Environment != null && ch.Environment.Id != ch.Id))
                throw new InvalidInputException($"A change needs an id of at most {MaxItemIdLength} characters matching its request, folder, collection, or environment (and not more than one).");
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

    /// <summary><paramref name="ownerAfter"/>: every collection the owner owns, this one at its new size.</summary>
    public static void CheckOwnerCap(long ownerAfter, long before, long after, StoreLimits caps)
    {
        if (after > before && ownerAfter > caps.MaxOwnerBytes)
            throw new TooLargeException($"The collections this one's owner owns would be {Mb(ownerAfter)}; the server takes at most {Mb(caps.MaxOwnerBytes)} per owner. Delete saved responses or collections you no longer need.");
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

    // ---- Team validation & role helpers (ADRs 0071-0074) ----

    public const int MaxTeamNameLength = 100;
    public const int MaxRoleNameLength = 50;

    public static void CheckTeamName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidInputException("A team needs a name.");
        if (name.Trim().Length > MaxTeamNameLength) throw new InvalidInputException($"A team name can be at most {MaxTeamNameLength} characters.");
    }

    public static void CheckUserTeamCount(int teamCount, StoreLimits caps)
    {
        if (teamCount >= caps.MaxTeamsPerUser)
            throw new TooLargeException($"You belong to {teamCount} teams, the most this server allows.");
    }

    public static void CheckTeamMemberCap(int memberAndInviteCount, StoreLimits caps)
    {
        if (memberAndInviteCount >= caps.MaxMembersPerTeam)
            throw new TooLargeException($"This team has {memberAndInviteCount} members and invites, the most this server allows.");
    }

    public static void CheckInviteRole(string myRole, string role, IReadOnlyDictionary<string, IReadOnlyList<string>> customRoles)
    {
        if (role == "owner")
            throw new InvalidInputException("Cannot invite a member as owner.");
        CheckRoleExists(role, customRoles);
        if (role == "admin" && !TeamRbac.EnforceTeam(myRole, customRoles, "member", "manage_roles"))
            throw new AccessDeniedException("Only the team owner can invite admins.");
        if (role != "member" && !MayAssignRoles(myRole, customRoles))
            throw new AccessDeniedException("You do not have permission to assign roles on invite.");
    }

    public static void CheckRoleChange(string myRole, string targetRole, string role, IReadOnlyDictionary<string, IReadOnlyList<string>> customRoles)
    {
        if (string.Equals(targetRole, "owner", StringComparison.OrdinalIgnoreCase))
            throw new InvalidInputException("Transfer ownership before changing the owner's role.");
        CheckRoleExists(role, customRoles);
        if ((role == "admin" || string.Equals(targetRole, "admin", StringComparison.OrdinalIgnoreCase))
            && !TeamRbac.EnforceTeam(myRole, customRoles, "member", "manage_roles"))
            throw new AccessDeniedException("Only the team owner can promote or demote admins.");
        if (!MayAssignRoles(myRole, customRoles))
            throw new AccessDeniedException("You do not have permission to change member roles.");
    }

    static void CheckRoleExists(string role, IReadOnlyDictionary<string, IReadOnlyList<string>> customRoles)
    {
        if (role is not ("admin" or "member") && !customRoles.ContainsKey(role))
            throw new InvalidInputException($"Unknown team role \"{role}\".");
    }

    static bool MayAssignRoles(string myRole, IReadOnlyDictionary<string, IReadOnlyList<string>> customRoles) =>
        TeamRbac.EnforceTeam(myRole, customRoles, "member", "manage_roles") || TeamRbac.EnforceTeam(myRole, customRoles, "role", "manage_roles");

    public static string CheckCustomRoleName(string roleName)
    {
        var trimmed = (roleName ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(trimmed)) throw new InvalidInputException("A role needs a name.");
        if (trimmed.Length > MaxRoleNameLength) throw new InvalidInputException($"A role name can be at most {MaxRoleNameLength} characters.");
        if (TeamRbac.BuiltInTeamRoles.Contains(trimmed)) throw new InvalidInputException($"\"{trimmed}\" is a built-in role and cannot be modified.");
        return trimmed;
    }

    public static List<string> CheckCustomPermissions(IReadOnlyList<string> permissions)
    {
        if (permissions == null) throw new InvalidInputException("Permissions are required.");
        var clean = new List<string>();
        foreach (var p in permissions)
        {
            var norm = (p ?? "").Trim().ToLowerInvariant();
            if (!TeamRbac.AssignableCustomPermissions.Contains(norm))
                throw new InvalidInputException($"Unsupported or reserved team permission \"{p}\".");
            if (!clean.Contains(norm, StringComparer.OrdinalIgnoreCase))
                clean.Add(norm);
        }
        return clean;
    }

    public static string NormalizeCollectionShareRole(string? role)
    {
        var r = string.IsNullOrWhiteSpace(role) ? "editor" : role.Trim().ToLowerInvariant();
        if (r is not ("editor" or "viewer"))
            throw new InvalidInputException("Collection share role must be \"editor\" or \"viewer\".");
        return r;
    }

    public static int CollectionRoleRank(string? role) => role?.ToLowerInvariant() switch
    {
        "owner" => 3,
        "editor" => 2,
        "viewer" => 1,
        _ => 0,
    };

    public static string? MaxCollectionRole(string? a, string? b) =>
        CollectionRoleRank(a) >= CollectionRoleRank(b) ? a : b;
}
