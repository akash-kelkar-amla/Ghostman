# ADR 0023: Request settings, cancel and the cookie jar

Status: accepted; per-request overrides added by ADR 0086, a jar kept between runs by ADR 0077 (2026-12-16)

## Context
`App.xaml.cs` built one `HttpClient` (60 s timeout, automatic decompression) for every request. A user could not
stop a slow request, change the timeout, turn redirects off, or reach a server with a self-signed certificate. The
default `HttpClientHandler` also kept a cookie jar nobody could see: a cookie from one response went out with later
requests to that site, with no way to look at it or remove it.

## Decision
- **Settings (Core model, stored).** `RequestSettings` { `TimeoutSeconds` (60, 0 = none), `FollowRedirects` (true),
  `VerifyTls` (true) } lives in `AppData.Settings`, so it is saved with everything else and older files load with the
  defaults. One global set, edited in a Settings dialog; no per-request overrides.
- **Executor owns its clients (Core).** `RequestExecutor()` creates one `HttpClient` per (follow redirects, verify TLS)
  pair on first use, at most four, all sharing one `CookieContainer` (`RequestExecutor.Cookies`). Handler options
  cannot change once a handler has sent a request, and replacing a handler would break other tabs' in-flight requests,
  so a client per combination is the simplest correct choice. `RequestExecutor(HttpClient)` stays for tests.
- **Timeout and cancel are tokens, not `HttpClient.Timeout`.** `ExecuteAsync(request, env, settings, ct)` links the
  caller's token with a `CancelAfter(timeout)` source. A cancel reports "Request cancelled.", a timeout names the limit
  and where to change it. Each tab owns the token source of its own send, so Cancel stops only that tab's request.
- **Cookies are session-only.** The jar is in memory: the Cookies dialog lists every cookie and can delete one or all.
  It is not written to `data.json`, where session cookies would sit in clear text next to everything else.

## Options considered
- Rebuild the one `HttpClient` when settings change: breaks requests in flight in other tabs. Rejected.
- `SocketsHttpHandler` with per-request options: redirect and TLS options are still per handler. No gain.
- Persist cookies like Postman: needs a serialised jar and puts session tokens on disk. Deferred until asked for.
- Per-request settings (Postman has both): more UI and model surface than the problem needs today.

## Trade-offs
- Up to four connection pools when the user flips settings during a session; negligible for a desktop client.
- Turning TLS verification off affects every request until it is turned back on; the dialog says so. The sharing
  client has its own `HttpClient` and always verifies.
- Cookies are lost when the app closes.
