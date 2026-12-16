# ADR 0086: Per-request settings

Status: accepted (2026-12-16; issue #241; amends ADR 0023)

## Context
ADR 0023 made the timeout, following redirects and TLS certificate verification one global set (Settings > General)
and rejected per-request overrides as more surface than the problem needed. Postman lets each request override them
in its Settings tab, so one slow endpoint or one self-signed test server forces a global change that then affects every
other request. Postman collections carry the overrides as `protocolProfileBehavior` (`followRedirects`, `strictSSL`),
which Ghostman's importer drops today.

## Decision
- **Model (Core).** `RequestDef` gets `TimeoutSeconds` (`int?`), `FollowRedirects` (`bool?`) and `VerifyTls`
  (`bool?`). Null means "use the global setting". Each is left out of `data.json` while null, so a request without
  overrides saves and hashes (`ContentHash`) exactly as before and a shared collection does not look edited.
  `Clone` and `CopyFrom` carry them. Schema step 22 -> 23 (empty step; older files have none).
- **One place applies them.** `RequestExecutor.ExecuteAsync` replaces the global settings with
  `RequestSettings.For(request)`: a shallow copy with the request's values over the global ones, or the same instance
  when the request has none. Every send (tab, runner, retries, the browser-engine fallback) goes through it, and the
  existing client pool, keyed by (follow redirects, verify TLS, network, credentials), already hands out the right
  `HttpClient`, so no handler code changes. The shallow copy shares `BrowserHosts`, so a host that challenges is still
  remembered globally.
- **Shared like the rest of the request.** The overrides are request content: they sync to teammates and travel in
  exports, as in Postman. A request that turns TLS verification off shows it in its Settings tab (the tab gets the
  "has content" dot), so a pulled or imported override is visible before Send.
- **Postman.** Import maps `protocolProfileBehavior.followRedirects` -> `FollowRedirects` and `strictSSL` ->
  `VerifyTls`; export writes them back when set. Postman has no per-request timeout, so `TimeoutSeconds` is
  Ghostman-only and is not exported.
- **UI (Presentation + Desktop).** A Settings tab on the request editor with three rows, each a choice of
  "Use global (<value>)" or an explicit value, editing the working copy like any other field (dirty dot, Save).

## Options considered
- A nested `RequestOverrides` object on `RequestDef`: one more type and clone path for three fields. Rejected.
- Applying the overrides in each caller (tab send, runner): three places to keep in step. Rejected for the single
  point in `ExecuteAsync`.
- Keeping TLS overrides local (not synced), like `ChosenFiles` (ADR 0084): safer against a teammate turning
  verification off, but it breaks Postman parity and round trips. The override only weakens checks for the request's
  own URL, which the sender already controls, and it is visible in the tab. Accepted as shared.
- More of Postman's settings (max redirects, HTTP version, cookie jar off, referer): no reported need. Deferred.

## Consequences
- Requests with overrides are unreadable as such by builds before this one; they keep the fields through
  `[JsonExtensionData]` and send them back unchanged (ADR 0049), but send with the global settings.
- The timeout message names the request's Settings tab when the request set the timeout.

## How it is verified
- Core tests: `RequestSettings.For`, the executor honouring each override against a local server, `ContentHash`
  unchanged without overrides, Postman import/export round trip, corpus file `45-per-request-settings.json`.
- Presentation tests: the Settings tab view model edits the working copy and marks it dirty.
- Real window: a request with "Follow redirects: off" shows the 3xx while the global setting is on.
