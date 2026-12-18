# ADR 0090: Team Ownership Transfer

Status: accepted (2026-12-18)

## Context

ADR 0071 defines a single `owner` per team and enforces last-owner protection (the `owner` cannot leave the team without first transferring ownership or deleting the team). ADR 0073 defines `PATCH /v1/teams/{teamId}/members/{email}` for role updates, and `SharedStore`/`PgSharedStore` handle `role = "owner"` inside `UpdateTeamMemberRole`.

However, there is no dedicated ownership-transfer protocol endpoint or explicit `ISharingClient`/`ISharedStore` contract, pending invitations are not distinguished from missing members on transfer attempts, and in `Ghostman.Desktop` (`TeamsView` / `TeamsDialog`) ownership transfer is only reachable via a contextual `"Make owner"` button hidden until a member is selected in the **Members** tab. **Settings → Danger zone** (where `Leave team` and `Delete team` live) has no provision to transfer ownership, leaving owners with no obvious way to hand over a team or unlock leaving.

## Decision

1. **Dedicated HTTP Endpoint & Store Contract**:
   - Add `POST /v1/teams/{teamId}/transfer-ownership` accepting `{ "newOwnerEmail": "<email>" }` and returning `204 No Content`.
   - Add `Task TransferTeamOwnership(User user, string teamId, string newOwnerEmail, CancellationToken ct = default)` to `ISharedStore`, implemented in both `SharedStore` and `PgSharedStore`.
   - Keep `PATCH /v1/teams/{teamId}/members/{email}` with `{ "role": "owner" }` delegating to `TransferTeamOwnership` for backward compatibility.
   - Add `Task TransferTeamOwnershipAsync(string teamId, string newOwnerEmail)` to `ISharingClient` with a default interface implementation delegating to `UpdateTeamMemberRoleAsync(teamId, newOwnerEmail, "owner")` so existing test fakes do not break (ADR 0073), and implement it in `HttpSharingClient` calling `POST v1/teams/{teamId}/transfer-ownership`.

2. **Transfer Semantics & Preconditions**:
   - **Caller authorization**: Only the current team `owner` may transfer ownership (`403 Forbidden` for non-owners; `404 Not Found` for non-members per no-enumeration).
   - **Target eligibility**: `newOwnerEmail` (normalized) must belong to an **accepted** member of the team (`team_members`). Attempting to transfer to a pending invitation (`team_invitations`) fails with `400 Bad Request` (`"Cannot transfer ownership to a pending invitation. Wait until the member accepts."`).
   - **Self-transfer**: Transferring ownership to the current owner is an idempotent no-op (`204 No Content`).
   - **Atomic role swap**: Within a single transaction (`PgSharedStore`) or lock (`SharedStore`), the target member's role becomes `"owner"` and the previous owner's role becomes `"admin"`, immediately allowing the previous owner to leave the team if desired.
   - **Auditability**: `PgSharedStore` writes `"transfer_team_ownership"` to the append-only audit log with `{ team_id, new_owner }` and no request bodies or secrets (ADR 0050).

3. **Presentation & UI (`TeamsViewModel`, `TeamsView`, `TeamsDialog`)**:
   - Expose `TransferableMembers` (`ObservableCollection<TeamMember>` containing accepted non-owner members), `TransferTargetMember` (`TeamMember?`), `HasTransferableMembers` (`bool`), and `TransferOwnershipToTargetCommand` (`AsyncRelayCommand`) on `TeamsViewModel`.
   - Share one `TransferOwnershipToAsync(TeamMember? target)` helper between `TransferOwnershipCommand` (Members tab `"Make owner"`) and `TransferOwnershipToTargetCommand` (Settings → Danger zone `"Transfer ownership"`), confirming via `ConfirmAsync`, calling `client.TransferTeamOwnershipAsync(...)`, and refreshing team/member/capability state.
   - In `TeamsView.axaml` and `TeamsDialog.axaml`, add a **Transfer ownership** row inside **Settings → Danger zone** (visible when `CanTransferOwnership`), featuring a `ComboBox` (`TransferOwnerBox`) bound to `TransferableMembers` / `TransferTargetMember` and a `Transfer ownership` button (`TransferOwnershipSettingsButton`), plus a muted helper note when `HasTransferableMembers` is `false`.
   - Set `AutomationProperties.Name` and use dynamic theme resources across all 7 themes.

## Invariants

1. **Single owner**: Every team always has exactly one `owner` before and after transfer.
2. **Accepted-only target**: Pending invitations never receive ownership.
3. **Store parity**: `SharedStore` and `PgSharedStore` enforce identical validation, atomic role swap, and error semantics.
4. **Backward compatibility**: `PATCH /v1/teams/{teamId}/members/{email}` with `role = "owner"` and `ISharingClient` implementations without `TransferTeamOwnershipAsync` continue to work.
