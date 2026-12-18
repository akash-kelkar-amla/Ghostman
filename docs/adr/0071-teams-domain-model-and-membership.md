# ADR 0071: Teams Domain Model and Membership

Status: accepted (2026-12-18; proposed 2026-12-07)

## Context

Ghostman currently supports individual-to-individual collection sharing (`CollectionSync`, ADR 0020, ADR 0033), where a collection owner invites collaborators one by one via verified email. For squads and organizations sharing many collections, per-collection seat management creates repetitive administration and onboarding/offboarding friction.

We need a first-class **Team** entity so users can manage team membership once and share collections with a team. This ADR defines the team domain model, roles, lifecycle rules, quotas, and feature-flag gating.

## Decision

1. **Identity & Keys**:
   - A `Team` is identified by a server-generated GUID `Id` (`string`), a trimmed non-empty `Name` (max 100 characters), `CreatedAt` (UTC), and `CreatedBy` (`UserKey = "{NormIssuer(Issuer)}|{Subject}"`, per ADR 0033).
   - Team membership uses the same identity model as collection sharing: an invite is addressed to a normalized email (`Email`) and creates an open seat (`Role = "invited"`). Only a signed-in caller whose verified email claim matches (`User.EmailVerified == true`) can accept the invite, which binds the seat to `(Issuer, Subject)`. Once bound, email changes on the IdP do not break membership.

2. **Team Roles**:
   - `owner`: Full control over the team (rename, delete, invite, remove any non-owner member, promote/demote `admin`, transfer `owner`). Exactly one `owner` exists per team.
   - `admin`: Can rename the team, invite members, remove `member` or `invited` seats, and manage team-owned collection shares (ADR 0072). Cannot delete the team or remove/demote the `owner`.
   - `member`: Can view team members and access collections shared with the team. Can leave the team at any time.
   - `invited`: Pending invitation; grants no access to team resources until accepted.

3. **Lifecycle & Safety Rules**:
   - **Last-owner protection**: The `owner` cannot leave the team without first transferring ownership to another accepted member (`admin` or `member`) or deleting the team.
   - **Account deletion (`DeleteAccount`)**: When a user deletes their Ghostman account, teams they own are transferred to the longest-standing accepted `admin`, else the longest-standing accepted `member`. If no other accepted members exist, the team (along with its pending invites and collection-team links) is deleted.
   - **Account export (`ExportAccount`)**: Includes metadata for teams the caller is a member of.

4. **Quotas**:
   - Configurable server limits with defaults: **20 teams per user** (owned or accepted membership) and **50 members per team** (including pending invites). Exceeding a quota returns `400`/`413` with a descriptive message.

5. **Feature Flag Gating (mirrors ADR 0068)**:
   - `SyncState` adds `TeamsEnabled` (`bool`, default `false`, `Sync:TeamsEnabled`) and `TeamsUsers` (`HashSet<string>`, `Sync:TeamsUsers`), evaluated via `IsTeamsEnabledFor(User)`.
   - `GET /v1/status` reports whether Teams is enabled for the caller so `Ghostman.Desktop` only surfaces Teams UI when enabled.

## Invariants

1. **No enumeration**: Callers who are not accepted members of a team receive `404` ("No such team.") on team-scoped routes; non-owners/non-admins attempting privileged actions receive `403`.
2. **Verified invite binding**: An unverified email claim never binds a team invitation.
3. **Zero orphaned teams**: Deleting an account never leaves a team without an `owner`.
4. **Local-only unaffected**: Unsigned-in local profiles make no network calls and are unaffected by Teams.
