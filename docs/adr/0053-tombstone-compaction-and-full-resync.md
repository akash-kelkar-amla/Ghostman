# ADR 0053: Tombstone compaction and client-side full-resync reconciliation

Status: accepted (2026-11-19; plan step 3.6)

## Context
In Ghostman's sync protocol (ADR 0020, ADR 0049), item deletions are represented as tombstones (items with null request and folder definitions) associated with a monotonically increasing collection revision.

Over months of active collaboration across teams, deleted requests and folders accumulate in server storage:
1. **Unbounded Storage Growth**: Without compaction, tombstone records permanently consume database space in `items` / `shared.json`, and increase memory and network bandwidth during initial pulls (`since = 0`).
2. **Invariant 3 (No Item Resurrection)**:
   > "A deleted item never reappears, including from a device offline past tombstone retention." (*cloud-sync-accounts.md*, section 9, Invariant 3).
   If the server deletes tombstones without tracking what was pruned, a client offline past the retention window would call `PullAsync(since)` and receive only recent changes. Because the deleted items' tombstones are no longer present, the client would retain its obsolete local copies and potentially re-push them to the server, silently resurrecting deleted items.
3. **Compaction Horizon & Full Resync Signal**:
   To prevent resurrection while safely reclaiming storage, the server must track a `compacted_revision` horizon on each collection scope. Any client whose sync cursor falls behind this horizon (`since > 0 && since < compacted_revision`) must be instructed to perform a full resync from revision 0.
4. **Local Reconciliation Rules**:
   A full resync must deterministically reconcile the server's snapshot with local state: obsolete items must be purged, while newly created offline items (`Revision == 0`) must be preserved and uploaded.

## Decision

### 1. Tombstone Retention Window & Compaction Horizon
- **Retention Period**: Server retains tombstones for 90 days (`TimeSpan retention = TimeSpan.FromDays(90)` by default).
- **Scope Compaction Horizon**:
  - PostgreSQL schema migration `004_compaction.sql` adds column `compacted_revision bigint not null default 0` to `scopes`.
  - In-memory and JSON store (`SharedStore`) tracks `CompactedRevision` per shared scope.
- **Compaction Operation (`CompactTombstones`)**:
  - `ISharedStore.CompactTombstones(TimeSpan retention)`:
    - Finds all tombstones (`kind = 'deleted'` / null body) modified earlier than `now - retention`.
    - Identifies the maximum revision among pruned tombstones and updates `scopes.compacted_revision`.
    - Deletes the expired tombstone rows from `items`.
  - Operator tooling: Exposed via CLI command `Ghostman.Server compact-tombstones [--days <n>]`.

### 2. Full Resync Detection & Signaling
- When a client pulls changes via `GET /v1/collections/{id}/changes?since={since}`:
  - If `since > 0` and `since < scope.compacted_revision`:
    - The server signals that incremental sync is invalid and a full resync is required:
      - Sets header `X-Ghostman-Full-Resync: true`.
      - Returns `ChangeSet` with `FullResyncRequired = true`.
- Client `HttpSharingClient`:
  - Detects `FullResyncRequired = true` on `ChangeSet`, or header `X-Ghostman-Full-Resync: true`, or HTTP status `410 Gone`.
  - Guarantees `ChangeSet.FullResyncRequired` is flagged for callers.

### 3. Client-Side Reconciliation (`CollectionSync.cs`)
When `pulled.FullResyncRequired` is true (or when server cursor is behind local cursor):
1. **Pull Complete Snapshot**: Client issues `PullAsync(id, 0)` to retrieve the complete current state of the collection from revision 0.
2. **Prune Compacted Deletes (Invariant 3)**:
   - Client collects all active item IDs from the full snapshot (`serverActiveIds = pulled.Items.Where(i => i.Request != null || i.Folder != null).Select(i => i.Id)`).
   - Any local item that was previously synchronized (`item.Revision > 0`) but is absent from `serverActiveIds` was deleted and compacted on the server.
   - The client removes that item locally via `Remove(c, item)` to prevent it from ever resurrecting.
3. **Pending Deletes Cleanup**:
   - `c.PendingDeletes.RemoveAll(d => !serverActiveIds.Contains(d.Id))` removes queued deletes for items that no longer exist on the server.
4. **Preserve Local Unsynced Work**:
   - Local items created while offline have `Revision == 0`. These items are **never removed** during full-resync reconciliation.
   - They proceed into the normal push phase and are uploaded with `BaseRevision: 0`.
5. **Apply Remote Changes & Advance Cursor**:
   - `Pull(c, pulled)` updates all active items in place (preserving open tab bindings and updating `SyncedHash`).
   - `c.SyncRevision` advances to `pulled.Revision`.

```mermaid
flowchart TD
    Start["Client Calls PullAsync(since)"] --> Check{"since > 0 && since < compacted_revision?"}
    Check -- No --> Normal["Incremental Pull Applied"]
    Check -- Yes --> Signal["Server returns X-Ghostman-Full-Resync / FullResyncRequired"]
    Signal --> PullZero["Client pulls full state: PullAsync(0)"]
    PullZero --> Prune["Remove local items with Revision > 0 absent from server (Invariant 3)"]
    Prune --> CleanDeletes["Clean up obsolete PendingDeletes"]
    CleanDeletes --> KeepNew["Preserve local items with Revision == 0"]
    KeepNew --> Apply["Apply server items and advance SyncRevision"]
    Apply --> Push["Push local edits and new items"]
```

## Options Considered

1. **Keep Tombstones Indefinitely**:
   - *Pros*: Clients offline for arbitrarily long periods could always perform incremental delta sync.
   - *Cons*: Severe database bloat over time. Collections with high churn (e.g., automated test collections or CI pipelines) would degrade performance for all users.
2. **Client Reset vs Automatic Full Resync**:
   - *Option A (Manual Error)*: Return HTTP 410 Gone and require the user to re-clone or re-import the collection.
   - *Option B (Automated Transparent Reconciliation)*: Signal full resync and let `CollectionSync` automatically pull from 0, prune vanished items, preserve new local work, and advance the cursor without interrupting the user.
   - *Decision*: Option B. Ghostman is local-first and seamless; sync should self-heal without user friction.

## Consequences & Verification
- Database storage remains bounded; tombstone retention is capped at 90 days.
- Invariant 3 is fully upheld: deleted items never resurrect, even from devices offline past the 90-day retention window.
- Local work created offline (`Revision == 0`) is never lost or deleted during full resync.
- Verified via unit and contract tests:
  - `CollectionSyncTests`: `Full_resync_prunes_local_synced_item_absent_on_server_and_advances_cursor`, `Full_resync_preserves_local_unpushed_items_with_revision_zero`, `Full_resync_prunes_pending_deletes_for_already_compacted_items`.
  - `SharingHttpTests`: `Pull_changes_sets_header_and_flag_when_full_resync_required`.
  - `SharedStoreTests` & `PgSharedStoreTests`: `CompactTombstones` and `compacted_revision` validation.
