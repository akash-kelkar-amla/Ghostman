# ADR 0073: Teams Protocol, Storage Schema, and Layer Boundaries

Status: accepted (2026-12-18; proposed 2026-12-07)

## Context

Implementing Teams (ADR 0071) and team-collection sharing (ADR 0072) requires changes across `Ghostman.Core`, `Ghostman.Server` (`ISharedStore`, `PgSharedStore`, `SharedStore`, `ServerApp`), `Ghostman.Presentation`, and `Ghostman.Desktop`. Per `CLAUDE.md`, storage and protocol changes must be recorded in an ADR before implementation, with no unapproved NuGet packages.

## Decision

1. **Packages**:
   - Phases 1–3 use existing approved packages (`Jint` in Core, `CommunityToolkit.Mvvm` in Presentation, `JwtBearer` + `Npgsql` in Server, `Avalonia` in Desktop).
   - Custom roles and dynamic RBAC enforcement in `Ghostman.Server` use the role tables of **ADR 0098** (at first `Casbin.NET`, ADR 0074).

2. **Server Storage (`ISharedStore`, `PgSharedStore`, `SharedStore`)**:
   - Add a PostgreSQL migration in `Ghostman.Server/Migrations/` (run idempotently at startup, ADR 0046) creating:
     - `teams (id TEXT PRIMARY KEY, name TEXT NOT NULL, created_by TEXT NOT NULL, created_at TIMESTAMPTZ NOT NULL)`
     - `team_members (team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE, user_key TEXT NOT NULL, email TEXT NOT NULL, role TEXT NOT NULL, joined_at TIMESTAMPTZ NOT NULL, PRIMARY KEY (team_id, user_key))`
     - `team_invitations (team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE, email TEXT NOT NULL, invited_by TEXT NOT NULL, invited_at TIMESTAMPTZ NOT NULL, PRIMARY KEY (team_id, email))`
     - `collection_team_shares (collection_id TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE, team_id TEXT NOT NULL REFERENCES teams(id) ON DELETE CASCADE, role TEXT NOT NULL, shared_by TEXT NOT NULL, shared_at TIMESTAMPTZ NOT NULL, PRIMARY KEY (collection_id, team_id))`
   - `SharedStore` (in-memory / JSON file) implements the exact same `ISharedStore` contract and invariants for fast unit testing and self-hosting without PostgreSQL.
   - All team mutations (create, rename, delete, invite, accept, decline, remove, leave, role change, collection link/unlink) write append-only entries to the existing audit log without bodies or secrets (ADR 0050).

3. **HTTP API Surface (`/v1/teams` & `/v1/collections/{id}/teams`)**:
   - Team management:
     - `GET /v1/teams`, `POST /v1/teams`, `PATCH /v1/teams/{teamId}`, `DELETE /v1/teams/{teamId}`
     - `GET /v1/teams/{teamId}/members`, `POST /v1/teams/{teamId}/invites`, `PATCH /v1/teams/{teamId}/members/{email}`, `DELETE /v1/teams/{teamId}/members/{email}`
     - `GET /v1/team-invitations`, `POST /v1/teams/{teamId}/invites/accept`, `POST /v1/teams/{teamId}/invites/decline`
   - Collection-team linking:
     - `GET /v1/collections/{id}/teams`, `POST /v1/collections/{id}/teams`, `DELETE /v1/collections/{id}/teams/{teamId}`
   - All routes require valid OIDC Bearer JWT auth and apply the existing per-user ASP.NET Core rate limiter.

4. **Client Layer Boundaries**:
   - `Ghostman.Core/Sharing`: Adds `TeamInfo`, `TeamMember`, `TeamInvitation`, `CollectionTeamShare` records and extends `ISharingClient` (with default interface implementations where appropriate so existing test fakes do not break) plus `HttpSharingClient`.
   - `Ghostman.Presentation`: Adds `TeamsViewModel` (team list, create/rename/delete, member management, pending team invites) and extends `SharingViewModel` and `ShareDialogViewModel` (team picker & linked teams list). All dialogs/confirmations use existing async delegates (ADR 0059, amendment 1).
   - `Ghostman.Desktop`: Adds thin Avalonia views (`TeamsDialog` / `ShareDialog` updates) supporting all 7 themes and UI Automation / screen-reader peers (`Views/Accessibility.cs`).

## Invariants

1. **Store parity**: `PgSharedStore` and `SharedStore` pass the identical `ISharedStore` contract test suite.
2. **Backward compatibility**: Clients without Teams UI continue to sync personal and individual scopes cleanly; `ISharingClient` default methods preserve existing test fakes.
3. **Migration safety**: PostgreSQL schema migration is additive and idempotent on startup.
