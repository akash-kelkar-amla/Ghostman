# ADR 0077: Cookies that persist between runs

Status: proposed (2026-12-09; product gaps #60; amends ADR 0023)

## Context
ADR 0023 keeps the cookie jar (`RequestExecutor.Cookies`, a `CookieContainer`) in memory only, so a login cookie is
lost every time the app closes. That was deliberate: `data.json` is clear text and session cookies are credentials.
Postman keeps its jar across runs. Since ADR 0023 the app has a device key and encrypts secrets at rest
(`Secrets.Transform`, ADR 0031; key stores per OS, ADR 0063), so the original objection can be met.

## Options considered
- **A separate encrypted `cookies.json` per profile / account folder** (chosen). Keeps cookies out of `data.json`, out
  of backups and out of sync, and lets "delete all" or a sign-out remove one file.
- Store the jar inside `AppData`: every cookie change would rewrite `data.json` and enter its backups
  (ADR 0028); cookies would sit next to collections that are synced. Rejected.
- Persist only cookies with an expiry date (drop session cookies): many login flows set session cookies, so the
  feature would not do what users ask for. Rejected as the default; a user can still clear the jar.
- Keep it in memory (status quo): the gap this ADR closes.

## Decision
- **Core (`Ghostman.Core.Storage`):** `CookieJarStore` loads and saves a `CookieContainer` as a list of
  `{ Name, Value, Domain, Path, Expires, Secure, HttpOnly }` records (`CookieContainer.GetAllCookies`, `Add`). The file
  is `cookies.json` in the active data root (the local profile, or the account folder of ADR 0034), and its whole
  content goes through `Secrets.Transform`. Expired cookies are dropped on load and save. A file that cannot be read
  or decrypted (new device key, corruption) is renamed `cookies.bad.json` and the jar starts empty; it never stops
  the app from starting.
- **Saving:** the executor raises a `CookiesChanged` event after a response that set cookies and after a delete; the
  shell saves with the same debounced autosave used for `data.json` (ADR 0022), and once more on exit.
- **Setting:** `RequestSettings.PersistCookies` (default `true`). Off: the jar is memory-only as in ADR 0023 and the
  file is deleted. The Cookies tab (ADR 0026 / 0061) says "Kept between runs" or "Cleared when Ghostman closes".
- **Lifecycle:** switching profile or account loads that root's jar into a fresh container; signing out of an account
  deletes that account's `cookies.json`. The file is never synced, exported or included in
  account export (ADR 0052) — it is device state, like UI state.
- **Browser engine:** the bot-check engine's own cookies (ADR 0043) are unchanged and not merged.

## Invariants
1. Cookies are never written in clear text and never leave the device.
2. A bad cookie file never blocks start-up or loses other data.
3. With `PersistCookies = false`, behaviour is exactly ADR 0023's.

## Consequences
- Login sessions survive a restart, as in Postman.
- On a new device key (OS reinstall) the old jar is unreadable and is set aside, not migrated.
- Tests (Core.Tests): round-trip with all cookie fields; expired cookies dropped; unreadable file set aside; setting
  off deletes the file. (Presentation.Tests): Cookies tab text per setting.
