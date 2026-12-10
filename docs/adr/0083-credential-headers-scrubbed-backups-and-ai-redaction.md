# ADR 0083: Credential headers are secrets at rest, backups never hold plain-text secrets, AI prompts are redacted

Status: accepted (issue #236)

## Context
A security scan (#236) found three places where a secret leaves its protected storage:

1. ADR 0031, point 7, kept the backups made when upgrading a pre-version-4 file byte for byte, so up to five
   `data.json.v3.*.bak` files held every password, token and secret variable in plain text.
2. Gemini "explain" and "generate tests" (ADR 0069) redacted only a fixed list of header names. A token in the URL,
   a request body (a login form) or a response body (an `access_token` in a login response) went to Google as is.
3. ADR 0031, point 9, left "literal tokens typed into a URL, header or body" out of the secret fields. Pasting a
   token into an `Authorization` header row, as most users coming from other clients do, kept it in plain text in
   `data.json`, while the same token in the Auth tab was encrypted.

## Decision
1. **The value of a credential header is a secret field** (adds to ADR 0031, point 4). A header row of any
   request (collections, history, tab working copies) whose name is, case-insensitively and trimmed,
   `Authorization`, `Proxy-Authorization`, `Cookie`, `X-API-Key`, `Api-Key` or `X-Auth-Token` has its `Value`
   encrypted with the device key like `Auth.Token`. The list is `Secrets.CredentialHeaders` in Core. Other headers,
   and literal tokens in URLs and bodies, stay readable (still the point 9 trade-off; ADR 0057 warns about them
   before upload).
2. **This is schema version 20.** At version 20 a non-empty credential header value is always cipher text. Step
   `19 -> 20` changes nothing: an older file's header values are plain text, load as they are (they are skipped
   by the decrypt pass) and are encrypted by the next save. The bump makes an older build refuse the file instead
   of sending cipher text as an `Authorization` header (ADR 0028).
3. **A backup never holds a secret in plain text** (replaces ADR 0031, point 7). When an upgrade backs up a file
   older than version 20, every secret value in the copy that is not cipher text is blanked; cipher text is kept
   so a returning key still opens it. The rest of the file is unchanged, so an older Ghostman still opens it and
   asks for the secrets again (they are still in `data.json`, encrypted). A version-20 or newer file, backed up
   because its secrets could not be decrypted, is still copied byte for byte (ADR 0031, point 6).
   Backups left by earlier builds are blanked the same way once, after the first successful save of each start.
   A backup that cannot be read or parsed is left as it is.
4. **Everything sent to an AI service is redacted first.** The request/response context Gemini receives goes
   through `TokenScanner.Redact`, which reuses the scanner's known token prefixes, JWT and PEM patterns (ADR 0057)
   and adds `Bearer`/`Basic` credentials and the value of a token, key, secret, password or session field in JSON,
   query strings, form bodies and cookies. The header-name list in `GeminiClient` stays as the first line.

## Options considered
- **Delete old plain-text backups after the first save.** Simplest, but removes the way back that ADR 0028
  promises. Rejected: blanking keeps the way back and removes the leak.
- **Encrypt the backups.** An older build cannot decrypt them, so they would be useless for what they exist for.
  Rejected (as in ADR 0031).
- **Ask the user before touching the backups.** Needs a dialog for a choice where one answer is a leak. Rejected.
- **Treat every header value as secret.** Hides `Accept` and `Content-Type` from anyone repairing the file and
  costs a nonce per header. Rejected for a fixed list.
- **No version bump: treat a header value that does not decrypt as plain text.** Avoids a migration but guesses;
  a user value that starts with `v1:` would be lost, and an older build would send cipher text. Rejected.
- **Warn instead of redacting the AI prompt.** The user asked for an explanation, not a decision; a redacted
  value rarely matters for one. Rejected.

## Trade-offs
- Going back to an older Ghostman from a backup means typing secrets again.
- The redaction is pattern based: an opaque token in an unusually named field still reaches the AI service.
  Redaction also hides `{{variable}}` references in those fields, which the model does not need.
- Sibling security changes may also bump the schema version; whichever merges second renumbers its step.

## How it is verified
`SecretsTests` (credential headers encrypted and restored, history and tab headers, a version-18 file (older than 20) with a
plain header loads and is saved encrypted, upgrade backups and old backups keep no plain-text secret but keep
cipher text, an unreadable backup is left alone), `TokenScannerTests` (`Redact`), `GeminiClientTests` (URL, body,
other-header and response tokens never reach the request body), and Corpus `42-credential-headers.json`.
