# ADR 0082: Sync strips auth secrets and saved responses

Status: accepted (2026-12-09; security issue #228)

## Context
Collection sync (ADR 0020, 0021) and personal workspace sync (ADR 0054) sent every request as a full copy: its
`AuthDef` with the Bearer token, Basic / Digest / NTLM password, API key, OAuth 1 and 2 secrets and tokens, AWS secret
and session token and Hawk key, and its saved responses (headers and bodies, which often hold tokens). The server
stored them and pushed them to every collaborator. `Secrets` (ADR 0031) only protects `data.json` at rest, and the
token-leak warning (ADR 0057) let the upload through when no prompt was wired. Variables marked Secret were already
kept off the wire (ADR 0054).

## Decision
- **One list.** `Secrets.AuthFields` stays the single list of secret auth fields; `Sharing.SyncSecrets` reuses it.
- **Upload.** A request goes up as `SyncSecrets.ForUpload(r)`: a copy with every secret auth field blank and no saved
  responses. A folder goes up as its snapshot with a blanked auth. Collection-level auth was already local only.
- **Pull.** Before a pulled request or folder replaces the local one, it takes over the local non-empty secret values
  and, for a request, the local saved responses (`SyncSecrets.KeepLocal`), as secret variables already did.
- **Hash.** `RequestDef.ContentHash` and `Folder.ContentHash` hash this upload form, so editing a secret or saving a
  response is not a change to sync, and a pulled item that kept local secrets is not dirty. A request or folder
  without secrets or saved responses hashes exactly as before.
- **Token scan.** The pre-upload scan looks at the upload form, so it no longer warns about auth secrets that stay
  local. With no prompt wired it fails closed (the sync is skipped), and `NullWorkspacePrompts` answers No.

## Consequences
- Secrets no longer reach the server or collaborators; each member keeps their own credentials, best held in secret
  variables (`{{token}}`), which already travel as names only.
- Saved responses (examples) are personal: teammates do not see each other's examples, and a teammate's mock server
  (ADR 0081) serves only their own. Sharing examples needs a later, opt-in, scanned path.
- One-time effect of the new hash: shared and workspace requests or folders that hold a secret or a saved response
  look edited once after the upgrade and are pushed again in the stripped form, which also overwrites the copies with
  secrets that earlier versions left on the server. Older server revisions and audit history still hold them.
- A request that arrives new from the server takes whatever the server holds (an older client may still have sent
  secrets there until it upgrades).
