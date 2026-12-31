# ADR 0074: Casbin.NET for Custom Roles and Team RBAC

Status: accepted (2026-12-18; proposed 2026-12-07); decisions 1, 2 and 4 superseded by ADR 0098 (2026-12-31)

## Context

ADRs 0071–0073 define fixed team roles (`owner`, `admin`, `member`, `invited`) and collection roles (`editor`, with `viewer` planned for Phase 4). However, teams with elevated privileges (`owner` / `admin`) also need the ability to **create custom roles**, **assign granular permissions** to those roles, and have both `Ghostman.Server` and `Ghostman.Desktop` enforce and reflect those permissions dynamically.

Hand-rolling hierarchical role inheritance, domain-scoped role assignments, and custom permission evaluation across teams and collections is error-prone. Per `CLAUDE.md`, adding an external NuGet package to `src/` requires an ADR.

## Decision

1. **Approved Package (`Ghostman.Server` only)**:
   - Approve **`Casbin.NET`** (`Casbin.NET` NuGet package) in `src/Ghostman.Server` only.
   - `Ghostman.Core`, `Ghostman.Presentation`, and `Ghostman.Desktop` take **no** dependency on `Casbin.NET`; the server returns resolved capability/permission sets to clients.

2. **Casbin Model (RBAC with Domains)**:
   - Use Casbin's RBAC-with-domains model:
     - `request_definition`: `(sub, dom, obj, act)` where `sub` is `UserKey` (`"{NormIssuer(Issuer)}|{Subject}"`), `dom` is a team ID or collection ID, `obj` is a resource (`team`, `collection`, `role`, `member`), and `act` is an action (`read`, `push`, `share`, `invite`, `remove_member`, `manage_roles`, `delete`).
     - `role_definition`: `g = _, _, _` (assigning user `sub` to `role` in domain `dom`) and `g2 = _, _, _` (optional role inheritance within a domain).
   - Built-in roles (`owner`, `admin`, `editor`, `viewer`, `member`) are seeded as default policies; elevated users (`owner`, or `admin` with `manage_roles`) can define custom roles per team and assign any subset of supported permissions.

3. **Policy Storage & Store Parity (`ISharedStore`)**:
   - Store custom role definitions and permission mappings inside `ISharedStore` (`PgSharedStore` PostgreSQL table `team_roles` / `role_permissions` + `SharedStore` JSON parity) rather than a separate Casbin database adapter.
   - A lightweight `ISharedStore`-backed Casbin adapter loads and refreshes policies in `Ghostman.Server`, ensuring `PgSharedStore` and `SharedStore` behave identically in tests and production.

4. **Query vs. Enforcement Split**:
   - **List/discovery queries** (`ISharedStore.List`) continue to use relational SQL joins (`team_members`, `collection_team_shares`) for efficient filtering.
   - **Action authorization** (`Push`, `Invite`, `RemoveMember`, `ShareWithTeam`, `Delete`, `ManageRoles`) is enforced via Casbin `Enforce(sub, dom, obj, act)` before mutating state.

5. **Client Capabilities**:
   - `SharedCollectionInfo` and `TeamInfo` include the caller's resolved `Permissions` (`IReadOnlyList<string>`), allowing `Ghostman.Presentation` and `Ghostman.Desktop` to enable/disable actions (e.g., Push, Share, Invite, Delete) without duplicating policy logic on the client.

## Invariants

1. **Core/Desktop stay Casbin-free**: Only `Ghostman.Server` references `Casbin.NET`.
2. **Owner floor**: Built-in `owner` permissions cannot be revoked or overridden by custom roles.
3. **Store parity**: `SharedStore` and `PgSharedStore` produce identical `Enforce` results for all built-in and custom roles.
4. **Fail-closed**: Unknown roles or missing policies default to deny (`false` → `403 Forbidden`).
