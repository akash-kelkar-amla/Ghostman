namespace Ghostman.Core.Sharing;

/// <summary>Something in a shared collection that is synced one item at a time: a request or a folder (ADR 0020, 0021).</summary>
public interface ISyncItem
{
    string Id { get; set; }
    string Name { get; }
    /// <summary>Server revision this item was last synced at (0 = never synced).</summary>
    long Revision { get; set; }
    /// <summary>Content hash at the last sync; a different <see cref="ContentHash"/> means unsynced local edits.</summary>
    string SyncedHash { get; set; }
    /// <summary>Hash of everything that is shared (sync bookkeeping and local UI state excluded).</summary>
    string ContentHash();
}
