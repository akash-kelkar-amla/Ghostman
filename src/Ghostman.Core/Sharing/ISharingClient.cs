using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>A request as the server holds it; <see cref="Request"/> is null for a deleted one.</summary>
public record RemoteRequest(string Id, long Revision, RequestDef? Request);

/// <summary>Everything that changed after a revision, and the collection's revision now.</summary>
public record ChangeSet(long Revision, IReadOnlyList<RemoteRequest> Items);

/// <summary>A local change to push; <see cref="Request"/> null deletes. <see cref="BaseRevision"/> is what the change was made on.</summary>
public record RequestChange(string Id, long BaseRevision, RequestDef? Request);

/// <summary>Server answer to a push: changes it took (with their new revision) and ones it refused because the server copy moved on.</summary>
public record PushResult(long Revision, IReadOnlyList<RemoteRequest> Accepted, IReadOnlyList<RemoteRequest> Conflicts);

/// <summary>A shared collection the signed-in user can see; <see cref="Role"/> is "owner" or "editor".</summary>
public record SharedCollectionInfo(string Id, string Name, string Role);

/// <summary>Someone with access to a shared collection (<see cref="Email"/> is the invite address).</summary>
public record Member(string Email, string Role);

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
    Task<ChangeSet> PullAsync(string collectionId, long since);
    Task<PushResult> PushAsync(string collectionId, IReadOnlyList<RequestChange> changes);
}
