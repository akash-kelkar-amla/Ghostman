# ADR 0054: Scopes, personal workspace cloud sync, collections as sync items, and the anti-wipe guard

Status: accepted (2026-11-20; plan Phase 4, steps 4.1, 4.2, 4.4)

## Context
Phase 3 established the server and client foundation for cloud synchronization of shared collections (ADR 0046, ADR 0049, ADR 0050, ADR 0051, ADR 0053). Phase 4 expands this architecture into **Personal Cloud Sync**: when a user signs into their account, their personal API workspace (collections, folders, request definitions, non-secret variables, and collection ordering) seamlessly synchronizes across all their devices.

To achieve this without duplicating sync logic or risking catastrophic data loss, three key requirements must be satisfied:

1. **Unified Scope Model (Step 4.1)**:
   - Rather than inventing a disparate protocol for workspace sync, every sync domain is modeled as a **Scope** with its own revision sequence, item store, and membership.
   - Each account has one personal workspace scope (`kind = 'personal'`) provisioned on first sign-in (`GET /v1/workspace/personal` / `EnsurePersonalScope`).
   - Shared collections continue to operate as multi-member scopes with access control.
   - Uniform `/v1/scopes/{scopeId}` endpoints serve both personal workspaces and shared collections.

2. **Collections as Sync Items (Step 4.2)**:
   - In a personal workspace scope, collections themselves are syncable items alongside requests and folders (`ISyncItem`, `CollectionDef`).
   - Synced attributes: `Id`, `Name`, `OrderKey` (fractional ordinal sorting key, e.g. `"a0"`, `"a1"`), and non-secret `Variables`.
   - Local-first & secrets hygiene (Principle 3): Secret variables, authorization credentials, and device keys are excluded from `ContentHash()` and wire payloads; they remain encrypted solely on local client devices (ADR 0031).

3. **Anti-Wipe Guard (Step 4.4)**:
   > "Guard: an empty or quarantined local store never deletes server data" (*cloud-sync-accounts.md*, step 4.4; section 9, Invariant 8).
   - When a user signs in on a new device, restarts after data quarantine, or starts with an empty local store (`data.Collections.Count == 0`), naive sync could mistake the absence of local collections as intentional user deletions, pushing mass deletes to the cloud and wiping out the user's server workspace.
   - An absolute client-side and server-side safety guard is required to ensure that an unhydrated or empty local store only pulls remote items and never propagates deletions of existing server collections.

---

## Decision

### 1. Scope Architecture & Personal Workspace Provisioning
- **Server Endpoints**:
  - `GET /v1/workspace/personal`: Authenticated route returning `{ id, name, revision }` for the caller's personal scope. If no personal scope exists, it is created transactionally (`EnsurePersonalScope`).
  - `/v1/scopes/{scopeId}/changes` (GET / POST) and `/v1/scopes/{scopeId}/receipts/{key}` (GET): Generalized scope endpoints providing identical semantics for delta pulls, idempotent pushes, and receipt recovery.
- **Client Client Methods**:
  - `ISharingClient` / `HttpSharingClient`:
    - `Task<ScopeInfo> GetPersonalWorkspaceAsync()`
    - `Task<ChangeSet> PullScopeAsync(string scopeId, long since)`
    - `Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key)`
    - `Task<PushResult?> ReceiptScopeAsync(string scopeId, string key)`

### 2. Collection as a Sync Item (`CollectionDef`, `ISyncItem`)
- `Ghostman.Core.Models.Collection` implements `ISyncItem`:
  - `OrderKey`: String property providing fractional ordering for collection sorting in the sidebar tree.
  - `Revision`: Monotonically increasing revision number for the collection item.
  - `SyncedHash`: Content hash snapshot from the last successful sync.
  - `ContentHash()`: Computes SHA256 of `Id`, `Name`, `OrderKey`, and non-secret variables (`v => !v.Secret`).
  - `Snapshot()`: Returns a `CollectionDef(Id, Name, OrderKey, Variables)` containing only shared, non-secret data.
  - `CopyFrom(CollectionDef def)`: Applies server updates to the local collection while preserving local secret variables.
- `RemoteItem` and `ItemChange` records extended with optional `CollectionDef? Collection = null` parameter, ensuring backward compatibility.

### 3. Hierarchy Linking (`CollectionId`)
- `RequestDef` and `Folder` include `public string? CollectionId { get; set; }` (omitted from JSON when null).
- In a personal workspace scope, items explicitly identify their owning collection, allowing requests and folders to be routed to their target collection upon pull.

### 4. Workspace Sync Engine (`WorkspaceSync.cs`)
- `WorkspaceSync.SyncAsync(AppData data, ISharingClient client, bool isQuarantined = false)`:
  - Pulls workspace changes from `data.WorkspaceRevision`.
  - Reconciles full-resync situations (ADR 0053): if tombstones were compacted on the server, local items with `Revision > 0` absent from server active items are purged.
  - Applies remote collections, folders, and requests into `data.Collections`.
  - Advances `data.WorkspaceRevision = pulled.Revision`.

- Deletes (added 2026-12-31; until then the app queued none, so nothing deleted here left the cloud):
  - Deleting a request or folder, or moving a request to another collection, is remembered in its collection's `PendingDeletes`; a sync takes those of personal collections over into `data.PendingDeletes`. Those of a shared collection stay with `CollectionSync`.
  - Deleting a collection or environment calls `WorkspaceSync.QueueDelete`. A collection's delete covers every folder and request in it: the server knows no nesting, so they would stay there as orphans.
  - Cleared globals are sent as an empty list, not as a delete.
  - A collection deleted elsewhere stays here while something in it has unsynced edits; the push then reports the conflict.

### 5. The Anti-Wipe Guard
- Before assembling the push payload, `WorkspaceSync` evaluates the wipe condition:
  ```csharp
  var isUnhydrated = data.Collections.Count == 0 && data.WorkspaceRevision == 0 && data.PendingPush == null; // before the pull
  var wipeDetected = isQuarantined || (isUnhydrated && (pulled.Revision > 0 || pulled.Items.Count > 0));
  ```
- When `wipeDetected` is true:
  - All pending collection/item deletions in `data.PendingDeletes` are cleared.
  - No delete changes (`new ItemChange(id, rev, null, null, null)`) are included in the push payload.
  - The local store is hydrated with the server collections without risking cloud data loss.
- Changed 2026-12-31: an empty store counts as lost only if it has never synced (cursor 0, no push waiting for its answer). Before, any store without collections did, so deleting the last collection was never sent, nor was anything else deleted while there was none. A lost or quarantined `data.json` starts at cursor 0 with no queued deletes, so it is still covered; a synced store only has deletes the user made.

```mermaid
flowchart TD
    Start["WorkspaceSync.SyncAsync"] --> CheckWS{"data.WorkspaceId known?"}
    CheckWS -- No --> FetchWS["GetPersonalWorkspaceAsync()"]
    CheckWS -- Yes --> SettleReceipts["Settle pending receipts"]
    FetchWS --> SettleReceipts
    SettleReceipts --> Pull["PullScopeAsync(workspaceId, revision)"]
    Pull --> Apply["Apply remote collections, folders, requests"]
    Apply --> Guard{"Empty and never synced, or Quarantined?"}
    Guard -- Yes --> AbortDeletes["Discard pending deletes; do not send wipe changes"]
    Guard -- No --> NormalDeletes["Include verified local pending deletes"]
    AbortDeletes --> Push["Push local dirty items only"]
    NormalDeletes --> Push
    Push --> Finish["Update WorkspaceRevision"]
```

---

## Consequences & Verification
- Personal workspaces sync transparently across machines without manual collection sharing.
- Invariant 8 & Step 4.4 are strictly guaranteed: logging in on a new device with empty data or recovering from a quarantined file can never delete cloud collections.
- Secrets are never uploaded or compromised during collection sync.
- Verification:
  - `WorkspaceSyncTests.cs`:
    - Full sync of collections, folders, and requests in a personal workspace.
    - Anti-wipe guard: empty local store hydrated from server without pushing deletes.
    - Quarantined store guard: deletes suppressed when `isQuarantined: true`.
    - Variable secret masking: secret variables excluded from `ContentHash` and `CollectionDef`.
  - `SharedStoreTests.cs` & `PgSharedStoreTests.cs`: `EnsurePersonalScope` provisioning and `kind = 'collection'` item persistence.
