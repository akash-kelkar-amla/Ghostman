# ADR 0056: First-Sign-In Onboarding, Sync Status UI with Backoff, and Multi-Entity Conflict Resolution

Status: accepted (2026-11-20; plan Phase 4, steps 4.3 & 4.6)

## Context
Phase 4 personal cloud sync connects local Ghostman state to a user's personal cloud workspace (ADR 0054, ADR 0055). This creates three major challenges:
1. **First-Sign-In Onboarding (Step 4.3)**:
   When an account connects to its personal workspace for the first time, both the local store and the remote cloud workspace may already contain collections (e.g. from prior work or other devices). Silently overwriting either side risks data loss or unexpected clutter. Users must be presented with clear, deliberate onboarding options, and local data must be backed up before initiating synchronization.
2. **Sync Status UI and Exponential Backoff (Step 4.6)**:
   In volatile network environments or during server rate limiting (HTTP 429), sync loops must not spam the backend. The UI needs clear, actionable statuses (`Synced`, `Syncing...`, `Offline (retrying in Xs)`, `Conflict`, `Maintenance`) with exponential backoff capping at 60s and respecting `Retry-After` headers.
3. **Multi-Entity Conflict Resolution & Recoverable Losing Versions (Step 4.6)**:
   Sync conflicts can occur not just on requests and folders, but across all sync entities: Collections, Environments, and Globals. When resolving via "Keep Mine" or "Take Theirs", discarded versions must remain fully recoverable as backup snapshots so accidental overwrites can be reversed.

---

## Decision

### 1. First-Sign-In Onboarding (`AskFirstSyncAction`)
When an account signs in and connects to its personal workspace for the first time (`string.IsNullOrEmpty(data.WorkspaceId)`):
1. Ghostman queries the personal workspace preview via `client.PullScopeAsync(personalScopeId, 0)`.
2. If both local and remote collections exist, Ghostman prompts the user via `AskFirstSyncAction`:
   - `MergeAndUpload`: Combines local and cloud collections, marking local dirty items to be uploaded. Automatically creates a local pre-sync backup via `IAppDataStore.Backup("first-sync")`.
   - `ReplaceWithCloud`: Clears local collections and hydrates state from the cloud. A safety backup is created first via `IAppDataStore.Backup("first-sync-replace")`.
   - `KeepLocalOnly`: Declines personal workspace sync, leaving local items intact and keeping `data.WorkspaceId` unlinked.
3. If only local collections exist, Ghostman automatically creates a local backup and uploads them to the personal workspace. If local is empty, cloud collections are pulled protected by the Anti-Wipe Guard (ADR 0054).

### 2. Sync Status UI & Exponential Backoff
`SharingViewModel.Status` surfaces current status with predictable states:
- `Syncing...`: Synchronization is in progress.
- `Synced {time}.`: Sync succeeded without conflicts or errors.
- `Offline (retrying in Xs)`: Network drop or HTTP 429 rate limit.
  - Backoff progression: 5s -> 10s -> 20s -> 40s -> 60s (capped).
  - On HTTP 429 with a valid `Retry-After` header, the header's duration is respected.
  - Succeeded sync resets backoff counters to 0.
- `Conflict: N conflict(s) to resolve.`: Unresolved conflicts exist.
- `Sync temporarily paused for maintenance.`: Server kill switch is active (ADR 0051).

### 3. Multi-Entity Conflicts & Recoverable Losing Versions
1. `ConflictItem` models conflicts across all entity kinds: `Collection`, `Environment`, `Globals`, `Folder`, and `Request`.
2. `WorkspaceSync.KeepMine(data, conflict)`:
   - Rebases local item onto server revision to overwrite the server version on the next sync.
   - Preserves the losing remote version as a `RecoverableVersion(LocalWon: true)`.
3. `WorkspaceSync.TakeTheirs(data, conflict)`:
   - Applies the server version locally.
   - Preserves the losing local version as a `RecoverableVersion(LocalWon: false)`.
4. `store.Backup("conflict-resolution")` is automatically triggered prior to applying conflict resolutions.
5. `SharingViewModel.RestoreVersion(RecoverableVersion)` enables restoring any previously discarded version with a `"(Restored)"` name suffix and fresh identity.

```mermaid
flowchart TD
    SignIn["Sign In / First Connect"] --> Check{"WorkspaceId set?"}
    Check -- "No" --> PullPreview["client.PullScopeAsync(id, 0)"]
    PullPreview --> Eval{"Local & Remote exist?"}
    Eval -- "Both exist" --> Ask["AskFirstSyncAction"]
    Ask -- "MergeAndUpload" --> Backup1["store.Backup()"] --> WS1["WorkspaceSync.SyncAsync()"]
    Ask -- "ReplaceWithCloud" --> Backup2["store.Backup()"] --> Clear["Clear local"] --> WS2["WorkspaceSync.SyncAsync()"]
    Ask -- "KeepLocalOnly" --> Offline["Keep local offline"]
    Eval -- "Only local" --> Backup3["store.Backup()"] --> WS3["WorkspaceSync.SyncAsync()"]
    Eval -- "Only remote / Empty" --> WS4["WorkspaceSync.SyncAsync()"]
    Check -- "Yes" --> WS5["WorkspaceSync.SyncAsync()"]
```

---

## Consequences & Verification
- Safe first-run onboarding prevents accidental overwrites or data loss when linking an existing account.
- Resilience under network instability with smooth exponential backoff up to 60 seconds.
- Granular, recoverable conflict resolution across all Ghostman data models.
- Verified by automated tests:
  - `SharingViewModelTests.cs`:
    - `FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_MergeAndUpload`
    - `FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_ReplaceWithCloud`
    - `FirstSignIn_WhenBothLocalAndRemoteExist_OffersChoice_KeepLocalOnly`
    - `FirstSignIn_WhenOnlyLocalExists_AutomaticallyBacksUpAndUploads`
    - `SyncStatus_NetworkDrops_AppliesExponentialBackoff_5_10_20_40_60`
    - `SyncStatus_RateLimited429_UsesRetryAfterHeader`
    - `MultiEntityConflict_RepresentsCollectionsEnvironmentsAndGlobals`
    - `MultiEntityConflict_KeepMine_And_TakeTheirs_PreservesRecoverableVersions`
  - `StorageSafetyTests.cs`:
    - `Backup_creates_a_backup_copy_with_reason_tag_and_timestamp`
