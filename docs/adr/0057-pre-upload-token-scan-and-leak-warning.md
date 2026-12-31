# ADR 0057: Pre-Upload Token Scan and Credential Leak Warning

Status: accepted (2026-11-20; plan Phase 4, step 4.7)

## Context
Personal cloud sync and team sharing allow developers to sync collections, requests, environments, and global variables to the cloud (ADR 0020, ADR 0054, ADR 0055). While secret variables (`Secret == true`) are stripped locally before wire transmission and never stored in cloud storage or logs, developers frequently paste live production credentials directly into request URLs, query parameters, authorization headers, or request bodies during testing.

Syncing such hardcoded credentials to remote storage creates severe security risks:
1. Accidental leaks of live payment keys, cloud provider access keys, or personal access tokens to shared team workspaces.
2. Exposure of persistent JWTs and private keys in cloud databases.
3. Violation of zero-knowledge and least-privilege security guarantees.

Ghostman requires a client-side pre-upload scanner to detect literal credentials before wire transmission, warn the user with masked summaries, and provide safe abort capabilities without losing queued local edits.

---

## Decision

### 1. Pre-Upload Token Scanner (`TokenScanner`)
Implemented in `Ghostman.Core.Security.TokenScanner`:
- Scans each `RequestDef` and the dirty items of an `AppData` (requests, and collection, environment and global variables) prior to upload. Separate scans of a `Collection` and an `ItemChange` had no caller and were removed 2026-12-24.
- Detects the following credential signatures:
  - **Well-known Token Prefixes**:
    - Stripe: `sk_live_`, `rk_live_`
    - GitHub: `ghp_`, `github_pat_`, `gho_`
    - AWS: `AKIA...`
    - Slack: `xoxb-`, `xoxp-`, `xapp-`
    - GitLab: `glpat-`
  - **JSON Web Tokens (JWT)**: `\beyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]+\b`
  - **Hardcoded Authorization Headers**: `Authorization: Bearer <token>` or `Proxy-Authorization: Bearer <token>` containing literal tokens.
  - **PEM Private Key Blocks**: `-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----` (e.g. RSA, EC, OpenSSH, DSA, Encrypted).
  - **Sensitive Query Parameters & Params**: Parameters named `api_key`, `apikey`, `access_token`, `token`, `secret`, `client_secret`, `key`, or `auth_token` with literal values >= 8 characters.
  - **Auth Definitions**: `AuthDef` configurations with literal `Bearer`, `ApiKey`, `Basic`, `OAuth1`, `OAuth2`, `Digest`, `Aws`, `Ntlm`, or `Hawk` credentials.

### 2. Variable References Are Protected
Ghostman supports environment and collection variables via `{{variable_name}}` syntax.
Values wrapped in `{{...}}` (such as `{{stripe_live_key}}` or `Bearer {{token}}`) refer to managed environment variables (where sensitive values can be stored as local secrets). The scanner treats all `{{...}}` references as safe and ignores them to avoid false positives.

### 3. Masking & Sensitive Data Protection
When a potential leak is detected:
- The raw secret is never stored in scan results or exposed to logs.
- `TokenScanner.Mask(value)` formats the match:
  - Short secrets (<= 8 chars): `***`
  - Longer secrets: `sk_l...cdef` (first 4 and last 4 characters preserved)
  - PEM headers: `-----BEGIN RSA PRIVATE KEY-----...`
- Returns a list of `TokenScanMatch` records containing `ItemName`, `Location`, `MaskedValue`, and `Description`.

### 4. Presentation & User Warning (`AskTokenLeakWarning`)
In `SharingViewModel.SyncAsync()`:
1. Before invoking `WorkspaceSync.SyncAsync` or `CollectionSync.SyncAsync`, Ghostman scans all dirty requests and non-secret collection variables about to be uploaded.
2. If any leaks are found and `AskTokenLeakWarning` is configured:
   - The UI prompts the user with the masked list of detected credentials.
   - **Accept (`true`)**: The user acknowledges the warning and proceeds with the upload.
   - **Cancel (`false`)**: Sync is aborted immediately.
     - `Status` is set to `"Sync cancelled: potential credential leak detected."`.
     - Local changes are NOT marked as synced and remain queued with dirty flags intact.
     - No network push is made.

```mermaid
flowchart TD
    Start["SyncAsync()"] --> Scan["TokenScanner.ScanDirty(...)"]
    Scan --> Check{"Leaks detected?"}
    Check -- "No" --> Push["Proceed with WorkspaceSync & CollectionSync"]
    Check -- "Yes" --> Prompt{"AskTokenLeakWarning delegate?"}
    Prompt -- "Null" --> Push
    Prompt -- "Set" --> UserPrompt["Prompt User with Masked Leaks"]
    UserPrompt --> Decision{"User Decision"}
    Decision -- "Accept (true)" --> Push
    Decision -- "Cancel (false)" --> Abort["Abort Sync"]
    Abort --> Status["Status = 'Sync cancelled: potential credential leak detected.'"]
    Abort --> Queue["Local dirty changes remain queued"]
```

---

## Invariants

1. **Zero Raw Secret Exposure**: Pre-upload scan matches always mask raw secrets (`TokenScanner.Mask`), preventing accidental exposure in UI dialogs, bug reports, or error logs.
2. **Safe Cancellation**: Rejecting a token leak warning never loses local data. The items remain dirty locally and can be edited or replaced with variable references before retrying sync.
3. **No False Positives on Variables**: Valid variable references (`{{...}}`) are never flagged as credential leaks.
4. **Zero-Knowledge Wire Hygiene**: Local secrets (`Secret == true`) are stripped by `Snapshot()` before scanning and wire transmission.

---

## Consequences

- Developers are protected against accidental credential leaks to team and cloud repositories.
- Transparent workflow encourages using Ghostman's secret variables rather than hardcoded credentials.
- Test suites can reliably verify security behavior via mock delegates and canary secret assertions.
