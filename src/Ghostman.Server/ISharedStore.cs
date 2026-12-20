using Ghostman.Core.Sharing;

namespace Ghostman.Server;

/// <summary>
/// The sharing server's rules (ADR 0020), which every store keeps the same way (ADR 0046, point 8): <see cref="SharedStore"/>
/// in memory or a JSON file, and later a PostgreSQL store. The store tests and the sync invariants are the contract.
/// <list type="bullet">
/// <item>A collection the caller is not a member of does not exist for them: <see cref="AccessDeniedException"/> "No such
/// collection." (404); an owner-only action by an editor is "Only the owner can do that." (403).</item>
/// <item>A member is matched by <see cref="User.Issuer"/> and <see cref="User.Subject"/> only. An invite is an open seat for an
/// address: it gives nothing until a caller whose verified address matches accepts it, which binds it to them.</item>
/// <item>Revisions per collection only go up and are never reused, across restarts too.</item>
/// <item>A refused or failed call changes nothing: bad input, a cap, a conflict-only push, a write that fails.</item>
/// </list>
/// </summary>
public interface ISharedStore
{
    /// <summary>Creates a collection owned by the caller and returns its id.</summary>
    Task<string> Create(User user, string name, CancellationToken ct = default);

    /// <summary>The collections the caller is a member of, with their role in each.</summary>
    Task<IReadOnlyList<SharedCollectionInfo>> List(User user, CancellationToken ct = default);

    /// <summary>Owner only: opens a seat for <paramref name="email"/>; inviting a present address again does nothing.</summary>
    Task Invite(User user, string id, string email, CancellationToken ct = default);

    /// <summary>Everyone with a seat; an invite not accepted yet has role "invited".</summary>
    Task<IReadOnlyList<Member>> Members(User user, string id, CancellationToken ct = default);

    /// <summary>Open invites to the caller's address, if it is verified, in collections the caller is not a member of yet.</summary>
    Task<IReadOnlyList<Invitation>> Invitations(User user, CancellationToken ct = default);

    /// <summary>Binds the open invite to the caller; "No such invite." (404) when there is none for their verified address. Accepting as a member does nothing.</summary>
    Task Accept(User user, string id, CancellationToken ct = default);

    /// <summary>Removes the open invite to the caller's verified address; "No such invite." (404) when there is none.</summary>
    Task Decline(User user, string id, CancellationToken ct = default);

    /// <summary>
    /// Owner only: removes the seat invited as <paramref name="email"/>. Null removes the caller's own seat (leave), whatever
    /// address it was invited as. The owner's seat cannot be removed.
    /// </summary>
    Task RemoveMember(User user, string id, string? email, CancellationToken ct = default);

    /// <summary>Owner only: deletes the collection for everyone.</summary>
    Task Delete(User user, string id, CancellationToken ct = default);

    /// <summary>The collection's revision and every item (tombstones included) changed after <paramref name="since"/>.</summary>
    Task<ChangeSet> Pull(User user, string id, long since, CancellationToken ct = default);

    /// <summary>
    /// Applies each change whose base revision is still the server's for that item, each with the next revision and the
    /// caller's seat address as <see cref="RemoteItem.UpdatedBy"/>; the rest
    /// come back as conflicts carrying the server's current version. A delete leaves a tombstone so other clients learn
    /// about it. A push over a <see cref="StoreLimits"/> cap is refused whole (<see cref="TooLargeException"/>), unless it
    /// does not grow what is over the cap.
    /// </summary>
    /// <remarks>
    /// With a <paramref name="key"/> (ADR 0049) the answer is kept as a receipt: the same key again changes nothing and returns that
    /// answer. Only a push that changed something leaves a receipt; one that did not can simply be evaluated again.
    /// </remarks>
    Task<PushResult> Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null, CancellationToken ct = default);

    /// <summary>The answer to the caller's collection's push with this key; null when there is none (never applied, or long forgotten).</summary>
    Task<PushResult?> Receipt(User user, string id, string key, CancellationToken ct = default);

    /// <summary>Checks whether the store is healthy (e.g. database connection alive).</summary>
    Task<bool> CheckHealth(CancellationToken ct = default) => Task.FromResult(true);

    /// <summary>Backs up the store to a JSON file.</summary>
    Task Backup(string filePath, CancellationToken ct = default);

    /// <summary>Restores the store from a JSON file.</summary>
    Task Restore(string filePath, CancellationToken ct = default);

    /// <summary>Exports all collections owned by the caller, including folders and requests.</summary>
    Task<AccountExport> ExportAccount(User user, CancellationToken ct = default);

    /// <summary>Hard deletes the caller's account, transferring owned collections or deleting them if orphaned.</summary>
    Task DeleteAccount(User user, CancellationToken ct = default);

    /// <summary>Deletes tombstones older than <paramref name="retention"/> and advances the compacted revision watermark.</summary>
    Task<int> CompactTombstones(TimeSpan retention, CancellationToken ct = default);

    /// <summary>Retrieves the user's personal scope (kind = 'personal'), or creates it on first sign-in with user as owner (ADR 0054).</summary>
    Task<ScopeInfo> EnsurePersonalScope(User user, CancellationToken ct = default);

    // ---- Teams (ADRs 0071-0074) ----

    Task<TeamInfo> CreateTeam(User user, string name, CancellationToken ct = default);
    Task<IReadOnlyList<TeamInfo>> ListTeams(User user, CancellationToken ct = default);
    Task RenameTeam(User user, string teamId, string name, CancellationToken ct = default);
    Task DeleteTeam(User user, string teamId, CancellationToken ct = default);
    Task<IReadOnlyList<TeamMember>> TeamMembers(User user, string teamId, CancellationToken ct = default);
    Task InviteTeamMember(User user, string teamId, string email, string? role = null, CancellationToken ct = default);
    Task UpdateTeamMemberRole(User user, string teamId, string email, string role, CancellationToken ct = default);
    Task TransferTeamOwnership(User user, string teamId, string newOwnerEmail, CancellationToken ct = default);
    Task RemoveTeamMember(User user, string teamId, string? email, CancellationToken ct = default);
    Task<IReadOnlyList<TeamInvitation>> TeamInvitations(User user, CancellationToken ct = default);
    Task AcceptTeamInvitation(User user, string teamId, CancellationToken ct = default);
    Task DeclineTeamInvitation(User user, string teamId, CancellationToken ct = default);

    Task<IReadOnlyList<CollectionTeamShare>> CollectionTeams(User user, string collectionId, CancellationToken ct = default);
    Task ShareCollectionWithTeam(User user, string collectionId, string teamId, string role = "editor", CancellationToken ct = default);
    Task UnshareCollectionWithTeam(User user, string collectionId, string teamId, CancellationToken ct = default);

    Task<IReadOnlyList<TeamRoleInfo>> TeamRoles(User user, string teamId, CancellationToken ct = default);
    Task UpsertTeamRole(User user, string teamId, string roleName, IReadOnlyList<string> permissions, CancellationToken ct = default);
    Task DeleteTeamRole(User user, string teamId, string roleName, CancellationToken ct = default);
}

/// <summary>
/// The signed-in caller, keyed by <see cref="Issuer"/> and <see cref="Subject"/> (ADR 0033, point 7). <see cref="Email"/> is
/// an attribute: invites are addressed to it, and it can claim an invite only when the issuer says it is verified (point 8).
/// </summary>
public record User(string Issuer, string Subject, string Email, bool EmailVerified = true)
{
    /// <summary>The form an issuer is compared and stored in: "https://x/" and "https://x" are one issuer.</summary>
    public static string NormIssuer(string issuer) => issuer.TrimEnd('/');
}

/// <summary>The caller may not do this (not a member, or not the owner). Mapped to 403/404 by the API.</summary>
public class AccessDeniedException(string message) : Exception(message);

/// <summary>Bad input, e.g. an empty name or a malformed address. Mapped to 400.</summary>
public class InvalidInputException(string message) : Exception(message);

/// <summary>A push would go over one of the <see cref="StoreLimits"/>. Mapped to 413.</summary>
public class TooLargeException(string message) : Exception(message);

/// <summary>
/// Size caps in bytes of stored JSON: one request (saved responses included), one collection, the whole store (#68), and
/// everything one owner owns; and count caps per user so one account cannot fill the server for everyone (#230, ADR 0050).
/// </summary>
public record StoreLimits(
    long MaxRequestBytes,
    long MaxCollectionBytes,
    long MaxStoreBytes,
    long MaxOwnerBytes = 200_000_000,
    int MaxOwnedCollections = 50,
    int MaxSeatsPerCollection = 50,
    int MaxOpenInvitesPerAddress = 20,
    int MaxTeamsPerUser = 20,
    int MaxMembersPerTeam = 50)
{
    public static readonly StoreLimits Default = new(5_000_000, 50_000_000, 1_000_000_000);
}
