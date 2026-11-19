using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>
/// An item as the server holds it: a request, a folder, or (both null) a tombstone for a deleted one. Ids are GUIDs, so a
/// tombstone needs no kind. <see cref="UpdatedBy"/> is the address of the member who pushed this revision (null before #65).
/// </summary>
public record RemoteItem(string Id, long Revision, RequestDef? Request, Folder? Folder = null, string? UpdatedBy = null);

/// <summary>Everything that changed after a revision, and the collection's revision now.</summary>
public record ChangeSet(long Revision, IReadOnlyList<RemoteItem> Items, bool FullResyncRequired = false);

/// <summary>A local change to push: a request, a folder, or neither to delete. <see cref="BaseRevision"/> is what the change was made on.</summary>
public record ItemChange(string Id, long BaseRevision, RequestDef? Request, Folder? Folder = null);

/// <summary>Server answer to a push: changes it took (with their new revision) and ones it refused because the server copy moved on.</summary>
public record PushResult(long Revision, IReadOnlyList<RemoteItem> Accepted, IReadOnlyList<RemoteItem> Conflicts);

/// <summary>A shared collection the signed-in user can see; <see cref="Role"/> is "owner" or "editor".</summary>
public record SharedCollectionInfo(string Id, string Name, string Role);

/// <summary>Someone with access to a shared collection (<see cref="Email"/> is the invite address); <see cref="Role"/> is "owner", "editor", or "invited" while the invite is not accepted.</summary>
public record Member(string Email, string Role);

/// <summary>An invite to a shared collection, waiting for the signed-in user to accept or decline it (ADR 0033, point 9).</summary>
public record Invitation(string Id, string Name, string InvitedBy);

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
}
