# ADR 0068: Server-Side Personal Sync Feature Flag

Status: accepted (2026-11-27)

## Context

Phase 4 (Personal Sync, ADRs 0054–0057) is implemented in `Ghostman.Core`, `Ghostman.Presentation`, `Ghostman.Server`, `Ghostman.App`, and `Ghostman.Desktop`. Requirement `RQ-4.4` specifies that personal sync must sit behind a feature flag that is **off by default**, while shared collections continue to work when it is off, so the team can dogfood and run an opt-in beta before enabling it for all users.

Three options were considered (OQ2):
1. A local setting in `Settings` (`data.json`).
2. A field in `sharing.json`.
3. A server-side per-account flag.

## Decision

Personal sync is gated **server-side per account** (with an optional global server override), **off by default**:

1. **Server configuration (`Ghostman.Server`)**:
   - `SyncState` gains `PersonalSyncEnabled` (`bool`, default `false`, configurable via `Sync:PersonalSyncEnabled`) and `PersonalSyncUsers` (`HashSet<string>`, case-insensitive, configurable via `Sync:PersonalSyncUsers` array or comma/semicolon-separated string).
   - `SyncState.IsPersonalSyncEnabledFor(User user)` returns `true` when `PersonalSyncEnabled` is `true`, or when `PersonalSyncUsers` contains `"*"`, `user.Key`, or (if `user.EmailVerified`) `user.Email`. Otherwise it returns `false`.
2. **Protocol (`GET /v1/workspace/personal`)**:
   - `ScopeInfo` adds `bool Enabled = true` (defaulting to `true` for backward-compatibility with existing in-memory test fakes).
   - When `IsPersonalSyncEnabledFor(user)` is `false`, `GET /v1/workspace/personal` (and `/workspace/personal`) returns `200 OK` with `{ id: "", name: "Personal Workspace", revision: 0, enabled: false }` without creating a personal scope in the store.
   - When enabled, it ensures the personal scope and returns `{ id, name, revision, enabled: true }`.
3. **Client gating (`Ghostman.Presentation.ViewModels.SharingViewModel`)**:
   - During `SyncAsync()`, when `data != null`, `SharingViewModel` queries `client.GetPersonalWorkspaceAsync()`.
   - If `Enabled` is `false`, personal workspace sync (including first-sync onboarding, `WorkspaceSync.SyncAsync`, and pre-upload personal-workspace token-leak scanning) is skipped; shared collection sync and invitations continue normally.

## Invariants
1. **Off by default**: A freshly configured `Ghostman.Server` with no `Sync:PersonalSync*` settings keeps personal sync disabled for all users.
2. **Shared collections unaffected**: Disabling personal sync never blocks shared collection sync, invitations, or conflict resolution.
3. **Zero side effects when off**: Disabled accounts do not trigger `EnsurePersonalScope` on the server or `AskFirstSyncAction` on the client.
