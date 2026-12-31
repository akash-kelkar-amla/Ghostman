namespace Ghostman.Core.Sharing;

/// <summary>Something in a shared collection that is synced one item at a time: a request or a folder (ADR 0020, 0021).</summary>
public interface ISyncItem
{
    string Id { get; set; }
    string Name { get; }
    /// <summary>Server revision this item was last synced at (0 = never synced, <see cref="Unacknowledged"/> = never synced, but the server has one).</summary>
    long Revision { get; set; }
    /// <summary>
    /// A push of ours landed without this device learning of it, and the server's version now differs. Matches no server
    /// revision, so a push still reports the conflict; unlike 0, a delete here is still sent (ADR 0049).
    /// </summary>
    const long Unacknowledged = -1;
    /// <summary>Content hash at the last sync; a different <see cref="ContentHash"/> means unsynced local edits.</summary>
    string SyncedHash { get; set; }
    /// <summary>Hash of everything that is shared (sync bookkeeping and local UI state excluded).</summary>
    string ContentHash();
    /// <summary>
    /// Who last changed this here through a pull, until the user has seen it (#65); null when there is nothing to show.
    /// Local only: saved with the data, never synced, not part of <see cref="ContentHash"/>.
    /// </summary>
    string? ChangedBy { get; set; }
}
