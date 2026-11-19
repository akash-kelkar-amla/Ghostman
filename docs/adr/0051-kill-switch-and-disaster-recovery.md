# ADR 0051: Kill switch, client maintenance mode, and disaster recovery restore drill

Status: accepted (2026-11-19; plan step 3.4)

## Context
Operating a cloud synchronization service (ADR 0027, step 3.4) requires emergency controls and recovery mechanisms:
- **Emergency Halt (Kill Switch)**: If a critical bug, data corruption bug, or zero-day vulnerability is discovered in the sync protocol or server logic, operators must be able to stop all syncing immediately across all active clients without shutting down the entire server or interfering with non-sync operations.
- **Client Resiliency & Local-First Invariants (Principles 1 & 2)**:
  Ghostman is local-first. When sync is halted or maintenance is underway, client machines must never hang, crash, or lose local work. Users must be able to continue creating, editing, running, and saving requests and collections locally to `data.json`.
- **Client Version Gating**:
  When protocol changes or critical client-side bug fixes require a minimum client version, older clients must be cleanly told to upgrade rather than proceeding with mismatched sync logic or corrupting state.
- **Disaster Recovery (Restore Drill)**:
  Backups are only as good as the restore process. Operating the service requires programmatic backup and restore capability (`Ghostman.Server backup <file>` and `Ghostman.Server restore <file>`) and regular, automated restore drill verification to guarantee that recovered stores preserve scope metadata, item revisions, push receipts, and audit history.

## Decision

1. **Server Kill Switch & Maintenance Mode**:
   - Controlled via server configuration `Sync:KillSwitch` (boolean, default `false`) or environment variable `GHOSTMAN_SYNC_KILLSWITCH`.
   - When enabled, sync endpoints under `/v1/collections/...` immediately return HTTP `503 Service Unavailable` with:
     - Header: `X-Ghostman-KillSwitch: true`
     - Body: `"Sync is temporarily disabled for maintenance."`
   - Non-sync endpoints (such as `GET /health` and `GET /v1/status`) remain reachable so load balancers, orchestrators, and monitoring probes understand the server is alive.

2. **Minimum Client Version Gating**:
   - Controlled via server configuration `Sync:MinClientVersion` (semantic version string, e.g. `1.0.0`).
   - Clients send their version in the `X-Ghostman-Client-Version` header on every request.
   - If a client's version is lower than `Sync:MinClientVersion`, the server answers HTTP `426 Upgrade Required` with header `X-Ghostman-Upgrade-Required: true` and message `"App update required to sync."`.

3. **Client-Side Handling (`HttpSharingClient` and `SharingViewModel`)**:
   - `HttpSharingClient` detects `X-Ghostman-KillSwitch` or 503 maintenance responses and marks `SharingException.IsKillSwitchActive = true`.
   - `HttpSharingClient` detects 426 Upgrade Required or min-version mismatches and marks `SharingException.IsClientOutdated = true`.
   - `SharingViewModel` handles these errors gracefully:
     - When `IsKillSwitchActive` is true: updates UI status to `"Sync temporarily paused for maintenance."`.
     - When `IsClientOutdated` is true: updates UI status to `"App update required to sync."`.
     - Sync stops without executing rapid retry loops.
     - Local edits, additions, deletions, tab operations, and saves to `data.json` remain fully functional.

4. **Service Status Endpoint (`GET /v1/status`)**:
   - Provides public operational status:
     ```json
     {
       "status": "ok",
       "maintenance": false,
       "minClientVersion": "1.0.0"
     }
     ```
   - Allows monitoring dashboards and pre-flight client checks to inspect service status.

5. **Disaster Recovery & Programmatic Restore Tooling**:
   - `Ghostman.Server` provides CLI commands:
     - `dotnet run --project src/Ghostman.Server -- backup <file>`
     - `dotnet run --project src/Ghostman.Server -- restore <file>`
   - Backs up and restores:
     - `scopes` (including current revision and cumulative byte counts)
     - `items` (requests, folders, tombstones, and revision history)
     - `members` and `users` (membership roles and identities)
     - `push_receipts` (idempotency keys and results within the retention window)
     - `audit` log entries
   - Cursors rollback handling: If the server is restored to an earlier point-in-time backup, client cursors (`Collection.SyncRevision`) may be ahead of the restored server revision. `CollectionSync.cs` handles this automatically: when `pulled.Revision < c.SyncRevision`, the client resets its cursor to 0 and pulls the complete current server state, preventing stuck sync states.

## Options considered
- **Hard TCP/HTTP Gateway Shutdown vs Application-Level Kill Switch**: Dropping connections or returning generic 502/504 at the gateway leaves clients assuming network failure and continuously attempting retries. Returning a structured 503 with `X-Ghostman-KillSwitch: true` explicitly informs the client to suspend syncing and notify the user without alarm.
- **Automatic Client Silent Self-Update**: Automatically forcing an update on the client is unsafe for desktop developer tools (may interrupt active debugging or test runs). Prompting via status message `"App update required to sync"` respects user control while halting incompatible sync operations.
- **Full Database Re-sync on Recovery vs Resetting Cursor to 0**: When server revision rewinds due to restore from backup, resetting client sync cursor to 0 allows `CollectionSync` to rebuild state using existing merge and conflict rules without needing a distinct protocol command.

## Trade-offs
- Setting `Sync:KillSwitch` pauses sync for all users across the deployment. Finer-grained per-scope kill switches can be added later if single-collection quarantine is needed.
- Restoring from an older backup rewinds revisions, which forces clients to do a full pull from revision 0; this is a safe, tested, and correct self-healing path under disaster recovery.

## How it is verified
- Unit and integration tests in `SharingHttpTests.cs`:
  - Enabling `Sync:KillSwitch` returns 503 with `X-Ghostman-KillSwitch: true`.
  - Disabling it resumes normal 200 OK operations.
  - Sending `X-Ghostman-Client-Version` below `Sync:MinClientVersion` returns 426 with upgrade message.
  - `GET /v1/status` returns operational status and version requirements.
- ViewModel tests in `SharingViewModelTests.cs`:
  - Kill switch response updates status to `"Sync temporarily paused for maintenance."` without retry storms.
  - Outdated client response updates status to `"App update required to sync."`.
  - Local collections remain editable, saveable, and responsive during sync pause.
- Disaster recovery restore drill tests in `PgSharedStoreTests.cs`:
  - Executes a backup on a populated store.
  - Restores into an empty store.
  - Verifies all collections, items, revisions, members, and receipts match pre-backup state and invariants hold.
