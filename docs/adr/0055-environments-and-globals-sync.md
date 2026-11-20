# ADR 0055: Environment and globals synchronization in personal workspaces with zero-knowledge secret isolation

Status: accepted (2026-11-20; plan Phase 4, step 4.5)

## Context
In Ghostman, API requests depend on variables defined in Environments (`EnvironmentSet`) and workspace-wide Globals (`Globals`) (ADR 0024). In multi-device personal sync (Phase 4, step 4.5), developers expect their environments and global variables to synchronize across their devices alongside collections.

However, synchronizing variables introduces fundamental security and architectural constraints:
1. **Zero-Knowledge Secrets Hygiene (Principle 3, Invariant 15)**:
   > "Secrets never touch the server: in wire payload, server store, log or export." (*cloud-sync-accounts.md*, section 1 & 9, Invariant 15; ADR 0031).
   Environment and global variables often store API tokens, bearer keys, and private passphrases marked with `Secret: true`. These values must remain strictly encrypted on the local machine (via DPAPI, Keychain, or Secret Service). Wire payloads and server databases must strictly carry secret variables with blanked values (`""`).
2. **Local Secret Preservation on Pull**:
   When an environment or global list is updated on device A (e.g. adding a new variable or renaming an existing non-secret variable) and pulled by device B, device B must apply the remote structure while preserving its own locally configured secret values.
3. **Personal Scope Isolation**:
   Environments and globals represent account-wide developer configuration, not shared team assets. They must only exist within a user's personal workspace scope (`kind = 'personal'`). Pushing environments or globals to a shared collection scope must be strictly forbidden and rejected.

---

## Decision

### 1. Environments as Sync Items (`EnvironmentSet`, `EnvironmentDef`)
- `Ghostman.Core.Models.EnvironmentSet` implements `ISyncItem`:
  - `Revision`, `SyncedHash`, `ChangedBy` tracking sync state.
  - `ContentHash()`: Computes SHA256 over `Id`, `Name`, and non-secret variables (`v => !v.Secret`). Local secret values do not affect the content hash, preventing secret edits from being broadcast as public content changes.
  - `Snapshot()`: Returns an `EnvironmentDef(Id, Name, Variables)` where all secret variables have their values blanked:
    ```csharp
    Value = v.Secret ? "" : v.Value
    ```
  - `CopyFrom(EnvironmentDef def)`: Replaces local non-secret variables with server values, while checking existing local secrets. If a secret variable already has a local value on this device, that local secret value is preserved. If newly introduced from the server, it is initialized with `""`, signaling that the user can set a device-local secret value.

### 2. Globals Synchronization (`GlobalsDef`)
- Workspace-wide global variables in `AppData.Globals` are modeled as a singleton sync item with fixed identity `"globals"`.
- `AppData` tracks `GlobalsRevision` and `GlobalsSyncedHash`.
- `GlobalsSnapshot()` blanks all secret variable values prior to transmission.
- `CopyGlobalsFrom(GlobalsDef def)` preserves local secret global variable values during remote pulls.

### 3. Server-Side Scope Isolation
- PostgreSQL migration `006_environment_kind.sql` updates `items_kind_check` to permit `kind IN ('request', 'folder', 'collection', 'environment', 'globals')`.
- Server-side stores (`SharedStore`, `PgSharedStore`) enforce that `environment` and `globals` items can only be created or modified within scopes of `kind = 'personal'`. Any push containing an environment or globals item directed to a shared collection scope is rejected with HTTP `400 Bad Request`.

```mermaid
flowchart TD
    Client[Client Device] -- "Push ItemChange (Value = '')" --> Server[Personal Workspace Scope]
    Server -- "Store Environment / Globals (Kind = personal)" --> DB[(PostgreSQL / SharedStore)]
    Server -- "Push to Shared Collection" --> Error[HTTP 400 Bad Request]
    Server -- "Pull EnvironmentDef (Value = '')" --> Client2[Second Device]
    Client2 -- "Merge & Preserve Local Secrets" --> LocalStore[Device Key Store]
```

---

## Consequences & Verification
- Environments and global variables synchronize seamlessly across a user's machines.
- Invariant 15 is rigorously upheld: secret values never traverse network wires or persist in server storage.
- Multi-member shared collections remain strictly isolated from personal environments and global variables.
- Verified via automated tests:
  - `WorkspaceSyncTests.cs`:
    - `WorkspaceSync_SyncsEnvironmentsAndGlobalsAcrossDevices`
    - `WorkspaceSync_PreservesLocalSecretsWhenPullingUpdatedEnvironment`
    - `Invariant15_SecretCanary_SecretsAreNeverPresentInWirePayload`
  - `SharedStoreTests.cs`:
    - `Push_environment_or_globals_to_shared_collection_is_refused`
