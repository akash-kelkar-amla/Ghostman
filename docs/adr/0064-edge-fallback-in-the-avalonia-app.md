# ADR 0064: Edge fallback in the Avalonia app

Status: accepted (2026-11-24; plan Phase 5, step 5.3; RQ-5.3.9.1–2; extends ADR 0043)

## Context
ADR 0043 sends a request that a bot check (Cloudflare) blocks again through Edge's engine (WebView2), with
`Ghostman.App/Http/BrowserEngineHandler`: a hidden engine opens the request's origin, waits for the check to clear (or
shows it to the user in a "Bot check" window after ~10 s), then sends the request as a same-origin `fetch`. The
Avalonia app had no fallback: a blocked request showed Cloudflare's challenge page as if it were the API's answer.
WebView2 exists on Windows only. Packages in `src` need an ADR.

## Options considered
- **WebView2 on Windows, a clear notice elsewhere** (chosen).
- A cross-platform web view package for Avalonia (CefGlue, a WebKitGTK / WKWebView wrapper): a large native
  dependency per OS to pass a check a minority of APIs have; rejected for now.
- No fallback in Desktop until WPF is retired: would make Desktop a regression for those hosts on Windows.

## Decision
- `Ghostman.Desktop` references **`Microsoft.Web.WebView2`** (same version as `Ghostman.App`, 1.0.4314.35) and uses only
  its `Microsoft.Web.WebView2.Core` API. It is created only when `OperatingSystem.IsWindows()`; on macOS and Linux the
  assembly is never loaded.
- `Ghostman.Desktop/Http/BrowserEngineHandler` is a copy of the WPF handler until WPF is retired (as `DpapiKeyStore`
  is): the same origin rule, fetch script, message checks, TLS setting and process-failure handling. Only the
  WPF-specific parts differ: the hidden parent is a plain Win32 popup (`CreateWindowEx`, class `Static`, never shown),
  calls are marshalled with Avalonia's dispatcher, and the "Bot check: host" window is an Avalonia window whose native
  handle (`TryGetPlatformHandle`) becomes the engine's parent while the user completes the check.
- **Elsewhere, a notice instead of a silent challenge page**: `RequestExecutor` marks a response that is a bot-check
  challenge it could not resend (`ResponseResult.BotCheckBlocked`: no browser engine, or the setting is off), and the
  response view says so (`ResponseViewModel.BotCheckNotice`), in WPF too when the setting is off.

## Consequences
- Desktop on Windows passes bot checks like WPF; the WebView2 Runtime is needed, with the same install message.
- Two copies of the handler until 5.6 retires WPF; a fix to one is made to both.
- Verified (2026-11-24): `BrowserFallbackTests` (the blocked flag), `BrowserHostsViewModelTests` (the notice), the
  shell wiring per OS; in the real Avalonia window on Windows against a local stand-in for Cloudflare: a check that
  clears itself is resent through the engine ("200 OK ... via Edge", no window), a check that does not clear opens
  "Bot check: localhost" with the page inside it, and closing it ends the request with the "not completed" error.
  Not run against real Cloudflare, nor on macOS / Linux (where only the notice applies).
