using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>A collection definition as stored on the sync server (ADR 0054). Secrets are omitted.</summary>
public record CollectionDef(
    string Id,
    string Name,
    string OrderKey = "a0",
    IReadOnlyList<Variable>? Variables = null,
    string? Documentation = null,
    AuthDef? Auth = null,
    string? PreRequestScript = null,
    string? PostResponseScript = null);

/// <summary>An environment definition as stored on the sync server (ADR 0055). Secrets are omitted.</summary>
public record EnvironmentDef(string Id, string Name, IReadOnlyList<Variable>? Variables = null);

/// <summary>Global variables definition as stored on the sync server (ADR 0055). Secrets are omitted.</summary>
public record GlobalsDef(IReadOnlyList<Variable>? Variables = null);

/// <summary>
/// An item as the server holds it: a request, a folder, a collection, an environment, globals, or (all null) a tombstone for a deleted one.
/// Ids are GUIDs, so a tombstone needs no kind. <see cref="UpdatedBy"/> is the address of the member who pushed this revision (null before #65).
/// </summary>
public record RemoteItem(string Id, long Revision, RequestDef? Request, Folder? Folder = null, string? UpdatedBy = null, CollectionDef? Collection = null, EnvironmentDef? Environment = null, GlobalsDef? Globals = null);

/// <summary>Everything that changed after a revision, and the collection's revision now.</summary>
public record ChangeSet(long Revision, IReadOnlyList<RemoteItem> Items, bool FullResyncRequired = false);

/// <summary>A local change to push: a request, a folder, a collection, an environment, globals, or none of them to delete. <see cref="BaseRevision"/> is what the change was made on.</summary>
public record ItemChange(string Id, long BaseRevision, RequestDef? Request, Folder? Folder = null, CollectionDef? Collection = null, EnvironmentDef? Environment = null, GlobalsDef? Globals = null);

/// <summary>Server answer to a push: changes it took (with their new revision) and ones it refused because the server copy moved on.</summary>
public record PushResult(long Revision, IReadOnlyList<RemoteItem> Accepted, IReadOnlyList<RemoteItem> Conflicts);

/// <summary>A shared collection the signed-in user can see; <see cref="Role"/> is "owner", "editor", or "viewer".</summary>
public record SharedCollectionInfo(
    string Id,
    string Name,
    string Role,
    IReadOnlyList<string>? SharedViaTeams = null,
    IReadOnlyList<string>? Permissions = null,
    IReadOnlyList<string>? SharedViaTeamIds = null)
{
    public virtual bool Equals(SharedCollectionInfo? other) =>
        other is not null &&
        Id == other.Id &&
        Name == other.Name &&
        Role == other.Role &&
        SeqEqual(SharedViaTeams, other.SharedViaTeams) &&
        SeqEqual(Permissions, other.Permissions) &&
        SeqEqual(SharedViaTeamIds, other.SharedViaTeamIds);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Id);
        h.Add(Name);
        h.Add(Role);
        if (SharedViaTeams != null) foreach (var t in SharedViaTeams) h.Add(t);
        if (Permissions != null) foreach (var p in Permissions) h.Add(p);
        if (SharedViaTeamIds != null) foreach (var tid in SharedViaTeamIds) h.Add(tid);
        return h.ToHashCode();
    }

    static bool SeqEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b));
}

/// <summary>Someone with access to a shared collection (<see cref="Email"/> is the invite address); <see cref="Role"/> is "owner", "editor", or "invited" while the invite is not accepted.</summary>
public record Member(string Email, string Role);

/// <summary>An invite to a shared collection, waiting for the signed-in user to accept or decline it (ADR 0033, point 9).</summary>
public record Invitation(string Id, string Name, string InvitedBy);

/// <summary>Metadata for a sync scope (a personal workspace or shared collection) (ADR 0054, ADR 0068).</summary>
public record ScopeInfo(string Id, string Name, long Revision = 0, bool Enabled = true);

/// <summary>A losing version of an item from conflict resolution, preserved for recovery (ADR 0056).</summary>
public record RecoverableVersion(string Title, string Description, DateTime Timestamp, ISyncItem? Local, RemoteItem? Remote, bool LocalWon = false);

/// <summary>Boundary to the sync server.</summary>
public interface ISharingClient
{
    /// <summary>Shares a new collection (empty on the server; the first sync uploads its requests). Returns its server id.</summary>
    Task<string> CreateAsync(string name);
    Task<IReadOnlyList<SharedCollectionInfo>> ListAsync();
    Task InviteAsync(string collectionId, string email);
    Task<IReadOnlyList<Member>> MembersAsync(string collectionId);
    Task RemoveMemberAsync(string collectionId, string email);
    Task DeleteAsync(string collectionId);
    /// <summary>Invites to the signed-in user's verified address that are not accepted yet.</summary>
    Task<IReadOnlyList<Invitation>> InvitationsAsync();
    /// <summary>Takes the seat; the collection then lists and syncs like any other.</summary>
    Task AcceptAsync(string collectionId);
    /// <summary>Removes the invite; the owner can invite again.</summary>
    Task DeclineAsync(string collectionId);
    Task<ChangeSet> PullAsync(string collectionId, long since);
    /// <summary>Pushes changes under an idempotency <paramref name="key"/>: the same key sent again changes nothing and gets the first answer (ADR 0049).</summary>
    Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key);
    /// <summary>The answer to an earlier push with this key; null when the server never applied it.</summary>
    Task<PushResult?> ReceiptAsync(string collectionId, string key);
    /// <summary>Exports all data owned by the signed-in account as a JSON string (ADR 0052).</summary>
    Task<string> ExportAccountAsync() => Task.FromResult("{}");
    /// <summary>Permanently deletes the signed-in account and all orphaned data on the server (ADR 0052).</summary>
    Task DeleteAccountAsync() => Task.CompletedTask;
    /// <summary>Gets the signed-in user's personal workspace scope info (ADR 0054).</summary>
    Task<ScopeInfo> GetPersonalWorkspaceAsync() => Task.FromResult(new ScopeInfo("personal", "Personal Workspace", 0));
    /// <summary>Pulls changes from a specific scope (personal workspace or shared collection) (ADR 0054).</summary>
    Task<ChangeSet> PullScopeAsync(string scopeId, long since) => PullAsync(scopeId, since);
    /// <summary>Pushes changes to a specific scope under an idempotency key (ADR 0054).</summary>
    Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key) => PushAsync(scopeId, changes, key);
    /// <summary>Gets the receipt for a push to a specific scope (ADR 0054).</summary>
    Task<PushResult?> ReceiptScopeAsync(string scopeId, string key) => ReceiptAsync(scopeId, key);

    // ---- Teams (ADRs 0071-0074) ----

    /// <summary>Gets server status including whether Teams is enabled for the caller (ADR 0071).</summary>
    Task<ServerStatusInfo> GetStatusAsync() => Task.FromResult(new ServerStatusInfo("ok"));
    Task<IReadOnlyList<TeamInfo>> ListTeamsAsync() => Task.FromResult<IReadOnlyList<TeamInfo>>([]);
    Task<TeamInfo> CreateTeamAsync(string name) => throw new NotSupportedException();
    Task RenameTeamAsync(string teamId, string name) => throw new NotSupportedException();
    Task DeleteTeamAsync(string teamId) => throw new NotSupportedException();
    Task<IReadOnlyList<TeamMember>> TeamMembersAsync(string teamId) => Task.FromResult<IReadOnlyList<TeamMember>>([]);
    Task InviteTeamMemberAsync(string teamId, string email) => throw new NotSupportedException();
    Task InviteTeamMemberAsync(string teamId, string email, string? role) => InviteTeamMemberAsync(teamId, email);
    Task ResendTeamInviteAsync(string teamId, string email) => throw new NotSupportedException();
    Task UpdateTeamMemberRoleAsync(string teamId, string email, string role) => throw new NotSupportedException();
    Task TransferTeamOwnershipAsync(string teamId, string newOwnerEmail) => UpdateTeamMemberRoleAsync(teamId, newOwnerEmail, "owner");
    Task RemoveTeamMemberAsync(string teamId, string email) => throw new NotSupportedException();
    Task<IReadOnlyList<TeamInvitation>> TeamInvitationsAsync() => Task.FromResult<IReadOnlyList<TeamInvitation>>([]);
    Task AcceptTeamInvitationAsync(string teamId) => throw new NotSupportedException();
    Task DeclineTeamInvitationAsync(string teamId) => throw new NotSupportedException();
    Task<IReadOnlyList<CollectionTeamShare>> CollectionTeamsAsync(string collectionId) => Task.FromResult<IReadOnlyList<CollectionTeamShare>>([]);
    Task ShareCollectionWithTeamAsync(string collectionId, string teamId, string role = "editor") => throw new NotSupportedException();
    Task UnshareCollectionWithTeamAsync(string collectionId, string teamId) => throw new NotSupportedException();
    Task<IReadOnlyList<TeamRoleInfo>> TeamRolesAsync(string teamId) => Task.FromResult<IReadOnlyList<TeamRoleInfo>>([]);
    Task UpsertTeamRoleAsync(string teamId, string roleName, IReadOnlyList<string> permissions) => throw new NotSupportedException();
    Task DeleteTeamRoleAsync(string teamId, string roleName) => throw new NotSupportedException();
}
