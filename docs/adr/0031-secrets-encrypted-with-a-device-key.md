# ADR 0031: Secret values are encrypted in data.json with a key the operating system protects

Status: accepted (plan step 1.6)

## Context
`data.json` holds every secret as plain text (#58): the value of a variable marked `Secret`, a Basic/Digest/NTLM password
(`Auth.Pass`), a Bearer token (`Auth.Token`), an API key (`Auth.KeyValue`), and OAuth 1.0/2.0, AWS Signature, and Hawk secret fields. They sit in stored requests,
history entries and the working copies of open tabs, and in collection, environment and global variables.
Whoever can read the file, a copy of it, a cloud-drive mirror of the profile folder or one of the `.bak` files of
ADR 0028 can read them.

The plan (`docs/plans/cloud-sync-accounts.md`, section 6) says secret values "move out of `data.json` into the OS
secret store (DPAPI, Keychain, libsecret) behind a Core interface", and that without a store the app keeps
secrets for the session only. Step 2.1 wants the same store for the sign-in refresh token. ADR 0028 left one
question for this ADR: what happens to backups that still hold plain-text secrets.

Constraints:
- `Ghostman.Core` has no packages and must run on Windows, macOS and Linux.
- The data file is written whole and atomically; a secret must never be saved in one place while the item it
  belongs to is saved in another and one of the two writes fails.
- Variables have no id (ADR 0029, point 4), so a secret variable has no stable name to file it under.
- Everything that uses a secret today (building the request, the UI, sharing, content hashes) reads it from the
  model in memory. None of that should have to change for a storage decision.

## Decision
1. **Secret values stay in their place in `data.json` but are written encrypted.** On save, each secret value is
   replaced by `v1:<base64>` (AES-256-GCM, a fresh random nonce per value, from `System.Security.Cryptography`).
   On load it is decrypted back into the same property. In memory the model is unchanged, so nothing outside
   `Ghostman.Core/Storage` changes. An empty value stays empty.
2. **The key is a random 256-bit device key that only the operating system's secret store can release.**
   Core defines the one thing that differs per system, `IDeviceKeyStore` (load the key, creating it on first
   use; or report that there is no store).
   - Windows: the key is kept in `<data file>.key`, protected with DPAPI for the current user.
   - macOS (Keychain) and Linux (libsecret) implementations arrive with the port (phase 5). Until then, and on
     any system without a store, the next point applies.
3. **Without a key, a secret is never written.** Secret values are saved as empty and live for the session only.
   The app says so once at start. Plain text is never the fallback.
4. **What counts as secret** is fixed in one place in Core: the `Value` of a variable with `Secret` set
   (collection variables, environment variables, globals), and `Auth.Pass`, `Auth.Token` and `Auth.KeyValue` of
   every request in the file (collections, history, tab working copies). The whole field is encrypted even when
   it only holds a `{{variable}}` reference.
5. **This is schema version 4.** At version 4 a non-empty secret field is always cipher text, so there is no
   guessing whether a value is encrypted. Step `3 -> 4` changes nothing in the JSON: values of an older file are
   plain text, load as they are and are encrypted by the next save. The bump exists so that an older build
   refuses the file (ADR 0028) instead of sending cipher text as a token.
6. **A value that cannot be decrypted is shown as not set, and the file is backed up before it is overwritten.**
   This happens when the file is copied to another device or user, or the key is lost. The app starts with those
   values empty, says how many could not be read, and before its first save copies the file byte for byte to a
   `.bak` (the mechanism of ADR 0028), so the cipher text is still there if the key comes back.
7. **Backups made before this step keep their plain-text secrets and are not rewritten.** They are the only way
   back to an older build. On the load that upgrades a file holding at least one secret, the start-up message
   names the backup just written and says it still contains the secrets in plain text and can be deleted once
   going back is no longer needed. They also age out: only the five newest backups are kept.
8. **The refresh token of step 2.1 is stored the same way**: encrypted with the device key, in the profile
   folder. No second mechanism.
9. **Not in this step:** what is sent when a collection is shared or synced (secrets are blanked on the wire in
   steps 4.2 and 4.5), the Postman export (still writes auth values as they are), masking the password box
   (the other half of #58), and literal tokens typed into a URL, header or body, which are not secret fields.

## Options considered
- **One entry per secret in the OS store** (Windows Credential Manager, Keychain items), with `data.json` holding
  only a reference. This is the plan's wording. Rejected because:
  - every secret needs a stable name, and variables have none;
  - the entry and the data file are two writes that can disagree after a crash, leaving orphans or dangling
    references that need a clean-up pass;
  - Credential Manager limits an entry to about 2.5 KB and Keychain may prompt per item;
  - restoring a `.bak` would restore references but not the values they pointed at.
  Encrypting in place keeps one atomic file and needs the OS store for exactly one small key.
- **A separate encrypted secrets file next to `data.json`.** Still two files that must agree, and still needs a
  name per secret. Rejected.
- **DPAPI on each value directly, no key of our own.** No key file to lose, but Windows-only by construction;
  macOS and Linux would need a different file format. Rejected for one format everywhere.
- **Encrypt the whole `data.json`.** Hides more, but the file can no longer be inspected, diffed or repaired by
  hand, every corpus and migration test would need the key, and a lost key would lose everything instead of
  only the secrets. Rejected.
- **A password the user types at start.** Protects against other programs running as the same user, which this
  ADR does not, but adds a prompt on every launch and a "forgot password" problem. Rejected for v1.
- **Plain text when there is no store.** Rejected: a silent downgrade is the failure this ADR exists to prevent.
- **Delete or re-encrypt the old backups.** Deleting removes the way back that ADR 0028 promises; re-encrypting
  makes them unreadable for the old build they exist for. Rejected for telling the user.

## Trade-offs
- This departs from the plan's wording: cipher text stays in `data.json`, and only the key lives in the OS
  store. Against someone who reads the file, a copy or a backup, the protection is the same. Section 6 of the
  plan is updated to say this.
- It does not protect against a program running as the same user on the same machine: that program can ask the
  OS for the key as Ghostman does. Neither does the plan's wording.
- `<data file>.key` is a single point of failure. If it is deleted or the Windows profile is rebuilt, every
  secret must be typed again (point 6 keeps the cipher text in a backup, in case the key is recoverable).
- Copying the profile folder to another machine brings everything except usable secrets. That is intended, and
  is what sync will do as well.
- Encryption uses a random nonce, so a saved secret looks different on every save even when unchanged. The
  "nothing changed, skip the write" check is therefore made before encryption.
- Saved responses can contain tokens (a `Set-Cookie` header, a login response body). They are not secret fields
  and stay readable.
- Until the port, macOS and Linux have no key store, so on those systems secrets would not survive a restart.
  Only the Windows app exists today.
- The upgrade shows a message to everyone who has a secret saved. It is shown once.

## How it is verified
- Canary: a marker string is put in every secret field of point 4; after a save it appears nowhere in
  `data.json`, and after a restart every field holds it again. The same test fails if a new secret field is
  added to the model without being added to point 4's list.
- Every corpus file loads, ends at version 4, loses nothing, and its secret values read back equal.
- Without a key store: secret values are saved empty, non-secret values are saved, and the warning is set.
- With a different key: values load as empty, the count is reported, and the file is backed up byte for byte
  before the first save; with the original key back, the backup opens with all values.
- A changed character in a cipher text is detected (treated as undecryptable), not decrypted to garbage.
- Saving twice without a change writes the file once.
- Encryption round-trips on Windows, macOS and Linux in CI.
- Real window: started on a version 3 file with secrets through `GHOSTMAN_DATA`, the saved file has no secret
  in plain text, the message names the backup, and a restart shows the values and sends them.
