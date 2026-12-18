# ADR 0072: Team Collection Sharing and Sync Integration

Status: accepted (2026-12-18; proposed 2026-12-07)

## Context

With Teams introduced (ADR 0071), users need to share collections with a team so that adding or removing team members automatically grants or revokes sync access to those collections. This must integrate cleanly with Ghostman's existing `CollectionSync` engine (ADR 0020, ADR 0049, ADR 0054) without breaking direct individual shares, offline edits, or secret isolation.

## Decision

1. **Collection-Team Link (`CollectionTeamShare`)**:
   - A collection can be linked to one or more teams via `(CollectionId, TeamId, Role, SharedBy, SharedAt)`.
   - **v1 Role Parity**: v1 supports `editor` (read/write) parity for team-shared collections. Read-only `viewer` support is deferred to Phase 4 (using the same `Role` column so no schema rewrite is needed later).
   - **Who can link/unlink**: A collection `owner`—or a team `owner`/`admin` for collections owned by or assigned to that team—may share or unshare the collection with that team.

2. **Effective Access Resolution**:
   - A collection can simultaneously have direct individual seats (`collection_members`) and team links (`collection_team_shares`).
   - A user's effective role on a collection is the **highest** role granted across their direct seat and all teams in which they are an accepted member (`owner > editor > viewer`).
   - Removing a team link (or removing a user from a team) revokes the user's access **only if** no other active direct seat or team link grants them access.

3. **Sync Scope (Non-Secret Collection Variables Included)**:
   - Team-shared collections sync **requests, folders** (including folder auth/scripts per ADR 0036), **and non-secret collection variables** (reusing `CollectionDef` from `WorkspaceSync`, ADR 0054).
   - **Secrets & collection-level auth/scripts stay local**: Secret variable values are blanked on the wire (ADR 0031, `CanarySecretTests`), and collection-level auth and scripts remain device-local.
   - Pushes from team members stamp `RemoteItem.UpdatedBy` with the pushing member's seat email/display, surfacing `"Changed by ..."` marks and `Keep mine / Take theirs` conflicts identically to individual sharing.

4. **Revocation & Disconnected State**:
   - When a user loses access to a team-shared collection (removed from team, left team, team deleted, or collection unshared), the server immediately returns `404` ("No such collection.") on `Pull`/`Push`.
   - The client never deletes the user's local copy; the collection enters Ghostman's existing disconnected state in the tree, allowing the user to **Disconnect** and keep a local-only copy.

## Invariants

1. **Secret isolation**: Secret values never appear in push payloads, server storage, logs, or exports (`CanarySecretTests`).
2. **Local-first saves**: Local edits and `Ctrl+S` / `Cmd+S` always succeed immediately regardless of network state or team membership changes.
3. **Deterministic union**: Effective access is always `max(direct_role, team_roles...)`; unsharing one path never drops access granted by another active path.
4. **Metadata attribution**: `SharedCollectionInfo` surfaces `SharedViaTeams` so the UI can distinguish direct shares from team shares.
