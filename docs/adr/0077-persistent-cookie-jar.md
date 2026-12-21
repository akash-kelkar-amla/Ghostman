# ADR 0077: Cookies that persist between runs

Status: accepted (2026-12-16; #244; amends ADR 0023). Proposed 2026-12-09; see "As built" for where the build differs.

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

## As built (2026-12-16)
- The file is encrypted as a whole with the device key (`SecretCipher`, AES-GCM), not through `Secrets.Transform`, which
  walks the shape of a data.json. Without a device key nothing is written.
- No `CookiesChanged` event: `MainViewModel.Persist()`, which the autosave timer and the close already call, saves the
  jar too; the store skips the write when the jar has not changed (a fresh nonce would otherwise rewrite it every tick).
- Every profile or account switch restarts the app (ADR 0034), so the jar is loaded once at start-up. Sign-out and
  account deletion clear the jar (`AccountViewModel.ForgetSession`) before the restart, and the close then deletes the file.
- Each saved cookie records whether it is host-only (set without a `Domain` attribute). `Cookie.Domain` shows both
  kinds alike, so the store asks the jar whether it would also send the cookie to a subdomain; a host-only cookie is
  added back for its host and never reaches subdomains.
- Adding and editing cookies by hand (#244's second half, 2026-12-21): the Cookies tab's **Add** and **Edit** open an
  editor with a domain and the cookie as a Set-Cookie line (`sid=abc; Path=/; Expires=...; Secure; HttpOnly`), as in
  Postman. `Ghostman.Core.Http.ManualCookies` reads the line with the jar's own parser (`CookieContainer.SetCookies`)
  for `https://<domain>/`, first in a scratch jar so a bad line, a mismatched `Domain` or an expired date is reported and
  leaves the jar unchanged; an edit expires the old cookie and adds the new one. A line without `Domain` is host-only.
  Hand-added cookies are ordinary jar cookies, so they persist (or not) exactly like the rest. `ManualCookies.IsHostOnly`
  is shared with `CookieJarStore`.

## Consequences
- Login sessions survive a restart, as in Postman.
- On a new device key (OS reinstall) the old jar is unreadable and is set aside, not migrated.
- Tests (Core.Tests): round-trip with all cookie fields; expired cookies dropped; unreadable file set aside; setting
  off deletes the file. (Presentation.Tests): Cookies tab text per setting.
