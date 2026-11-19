# ADR 0052: Account export, GDPR erasure, ownership transfer, and privacy policy

Status: accepted (2026-11-19; plan step 3.5)

## Context
As Ghostman introduces cloud synchronization and shared collections (ADR 0027, ADR 0046, ADR 0049), users register accounts using federated OpenID Connect (OIDC) identities (ADR 0033). Operating a multi-tenant cloud sync service in compliance with global data privacy regulations (notably GDPR Articles 17 and 20, and CCPA/CPRA) requires clear mechanisms for:
1. **Data Portability (GDPR Article 20)**: Users must be able to export all their cloud-stored collections, folders, and request definitions in a structured, commonly used, and machine-readable format.
2. **Right to Erasure / Hard Delete (GDPR Article 17)**: Users must have the self-service capability to permanently delete their account and all associated personal data from server storage.
3. **Collaborative Data Continuity & Ownership Transfer**: Collections in Ghostman can be shared with team members (ADR 0020). When an account that owns a shared collection is deleted, teammates relying on that collection must not experience unexpected data loss or orphaned state. Ownership must transfer cleanly to an active editor. Conversely, collections with no remaining editors or members must be pruned permanently.
4. **Local Data & Profile Cleanup**: Local-first principles (ADR 0027) dictate that deleting an account in the client application must cleanly terminate active sessions, remove the authenticated local profile directory, and transition the user back to the default local profile without disrupting local offline files.
5. **Transparency & Legal Framework**: Hosted cloud services require transparent, publicly accessible Terms of Service and Privacy Policy detailing data residency, secrets isolation, quotas, abuse rules, and data handling practices.

## Decision

### 1. Account Export (`GET /v1/account/export`)
- Authenticated endpoint accessible to any active signed-in user.
- Queries all scopes owned by the authenticated user across PostgreSQL (`PgSharedStore`) or in-memory store (`SharedStore`).
- Returns JSON conforming to `AccountExport`:
  ```json
  {
    "email": "user@example.com",
    "exportedAt": "2026-11-19T14:30:00Z",
    "collections": [
      {
        "id": "c-guid",
        "name": "Production APIs",
        "folders": [ ... ],
        "requests": [ ... ]
      }
    ]
  }
  ```
- Secrets invariant: In strict accordance with Ghostman Principle 3, secrets (such as private environment variables, auth tokens marked secret, and device keys) never touch the server wire payload or server database (ADR 0031). The export faithfully represents the synchronized cloud collection data.

### 2. Account Deletion & GDPR Erasure (`DELETE /v1/account`)
- Authenticated endpoint that executes transactional hard deletion of the caller's identity and owned data.
- **Ownership Transfer Rule**:
  - For each scope owned by the deleting user:
    - If other members exist in the scope, the system searches for an editor (prioritizing registered users with non-null `user_id`, followed by invited editors with matching email).
    - If an editor is found, their role is promoted to `owner`, the deleting user is removed from `members`, and an audit event `transfer_ownership` is recorded with `new_owner: <email>`.
    - If no eligible editor exists (or the deleting user was the sole member), the entire scope, its items, tombstones, and push receipts are deleted, and an audit event `delete_orphan_scope` is recorded.
- **Membership & Invitation Purge**:
  - The deleting user is removed from `members` across all other collections where they held non-owner roles (e.g. editor, viewer).
  - Any pending invitations targeting the user's normalized email address are deleted.
- **Identity Removal & Audit**:
  - The user's record in the `users` table is permanently deleted.
  - An append-only audit entry is recorded:
    ```json
    {
      "action": "account_delete",
      "detail": {
        "email": "user@example.com",
        "issuer": "https://accounts.google.com",
        "subject": "sub-12345"
      }
    }
    ```

### 3. Client-Side Presentation & Profile Handling
- `ISharingClient` and `HttpSharingClient`:
  - `Task<string> ExportAccountAsync()`: Calls `GET /v1/account/export` and returns the formatted JSON payload.
  - `Task DeleteAccountAsync()`: Issues `DELETE /v1/account` against the server.
- `AccountViewModel`:
  - `ExportAccountCommand`: Prompts the user for a save destination via delegate `AskExportAccountPath(suggestedFileName)` (defaulting to `ghostman-account-export-{yyyyMMdd}.json`). On path confirmation, retrieves the export payload via `client.ExportAccountAsync()` and writes it to disk.
  - `DeleteAccountCommand`: Prompts for explicit confirmation via delegate `ConfirmDeleteAccount(email)` warning that server-synced collections and account access will be permanently destroyed. Upon confirmation:
    1. Executes `client.DeleteAccountAsync()`.
    2. Executes `SignOutCommand` (which deletes `session.json` and revokes tokens where applicable).
    3. Invokes `profiles.Leave(current, remove: true)` to delete the profile data directory and local account metadata.
    4. Invokes `profiles.Restart()` to switch into the clean default local profile.

### 4. Published Legal Documentation
- `docs/legal/terms.md`: Published hosted service terms outlining service tiers, storage quotas (`MaxRequestBytes: 1MB`, `MaxCollectionBytes: 100MB`, `MaxStoreBytes: 10GB`), rate limiting policies, acceptable use, abuse reporting, and limitation of liability.
- `docs/legal/privacy.md`: Published privacy policy specifying data residency, data classification, secrets protection, third-party authentication brokers, and user rights under GDPR (Articles 15, 17, 20).

## Options Considered
1. **Soft Delete vs Hard Delete**:
   - *Soft Delete*: Setting a `deleted_at` flag allows easy recovery if a user changes their mind.
   - *Hard Delete*: Required for true GDPR compliance (right to erasure). Personal identifiers (email, subject, name) must not persist in the active database. Ghostman adopts hard deletion for user records and orphan scopes, accompanied solely by an audit event tracking that deletion occurred.
2. **Deleting All Owned Shared Collections vs Transferring Ownership**:
   - Deleting shared team collections when an individual member departs disrupts the entire team's workflow. Transferring ownership to the oldest or active editor ensures continuity for team projects while freeing the departing user from ownership liability.
3. **Client-side zip export vs single structured JSON**:
   - Single structured JSON provides immediate machine readability, portability, and compatibility with standard JSON processing pipelines without requiring native zip packaging dependencies.

## Consequences & Verification
- Users have full sovereign control over their data in compliance with international privacy mandates.
- Multi-member collections survive owner account departure without human intervention from server administrators.
- Orphan collections and unmaintained scopes are automatically reclaimed, preventing database bloat.
- Verified via automated unit and integration tests across `Ghostman.Server.Tests` (`PgSharedStoreTests`, `SharingHttpTests`) and `Ghostman.Presentation.Tests` (`AccountViewModelTests`).
