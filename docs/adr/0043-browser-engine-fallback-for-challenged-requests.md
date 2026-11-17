# ADR 0043: Browser-engine fallback for requests a bot check challenges

Status: accepted

## Context
Some APIs sit behind Cloudflare bot management. A POST to `https://knoxapigateway.knoxbox.com/token` returns 200 with a token from Postman, but from Ghostman it returns a 403 "Just a moment..." page (a Cloudflare managed challenge: HTML plus JavaScript that a non-browser client cannot run). We will use Ghostman for many such APIs and cannot change their Cloudflare setup, so the fix has to be in the client.

What was measured on the same machine against the same endpoint (Nov 2026):

| Client | Result |
|---|---|
| Postman desktop (Electron, Chromium network stack), HTTP/2 | 200, token |
| Ghostman (.NET `HttpClient`, Windows SChannel TLS), HTTP/1.1 | challenge |
| `curl.exe` (SChannel) and Git curl (SChannel) | challenge |
| Node.js (OpenSSL), HTTP/1.1 and HTTP/2 | challenge |
| Node.js with Postman's exact headers and User-Agent, each header dropped in turn | challenge in every variant |
| Edge (Chromium), same-origin `fetch` from DevTools | 200, token |

There is no system proxy, no PAC script and no network agent on the machine, and Postman sent no `Cookie` header. So the request content (headers, User-Agent, body, auth, cookies) is not what Cloudflare judges, and neither is the TLS library alone (OpenSSL fails too). Only a Chromium-based engine gets through.

## Options considered
1. **Copy Postman's headers / prefer HTTP/2 in `HttpClient`.** Measured above: does not help.
2. **Managed TLS stack (BouncyCastle.Cryptography) with a tuned handshake.** A pure NuGet package, but Node's OpenSSL already fails, so a hand-tuned non-Chromium handshake is a guess, and matching Chromium's fingerprint is an arms race. Rejected.
3. **Node sidecar.** Measured above: plain Node is challenged. Rejected.
4. **libcurl / curl-impersonate.** No maintained .NET binding; ships native binaries. Rejected.
5. **Ask each API owner for a WAF exception.** Correct for a single API, but not workable across the many APIs Ghostman will be used against. Stays the recommendation to API owners; not the client's answer.
6. **WebView2 (Edge's Chromium engine, already part of Windows 11) as a fallback sender.** The only option measured to work. Chosen.

## Decision

1. **Package.** `Microsoft.Web.WebView2` 1.0.4314.35 (Microsoft, official WebView2 SDK; BSD-style licence; no NuGet dependencies), referenced by `src/Ghostman.App` **only**. `Ghostman.Core` and `Ghostman.Presentation` stay package-free and WPF-free. The Evergreen WebView2 Runtime ships with Windows 11 and current Windows 10, so nothing else is installed.

2. **Fallback, not a second default.** Every request is sent with `HttpClient` exactly as today. Only when the response is a challenge does Ghostman resend it through the browser engine. A challenge is:
   - a response header `cf-mitigated: challenge` (Cloudflare's documented marker), or
   - status 403/503 with `server: cloudflare` and a body containing `_cf_chl_opt` (the marker in the page we received).

   Resending is safe for any method, POST included: a challenged request was stopped at the edge and never reached the API.

   **Challenged hosts are saved.** `RequestSettings.BrowserHosts` (a list of host names, saved in `data.json` with the other request settings) holds every host that has challenged. Requests to a listed host go straight to the browser engine, with no direct attempt, in this and every later session. A host is added automatically on its first challenge; the user can also add one in Settings before ever sending to it, so even the first request avoids the wasted round trip. A listed host whose protection has since been switched off still works on the browser path (it only costs milliseconds), and the user can remove it in Settings to go back to direct sends. The new settings default to on and an empty list, so older data files load unchanged; the schema goes to version 10 with an empty migration step (ADR 0028) and a new corpus file.

   **Cost.** Hosts that never challenge pay nothing. The first challenged request to a host that is not yet listed pays the edge 403 (typically 100–300 ms); the first browser-path request in a session pays starting the engine (roughly 0.5–1.5 s) and, if the clearance cookie has expired, the page check (roughly what a browser takes on that page); every other request to a listed host pays only the marshalling into and out of the engine (milliseconds). The engine is created lazily on the first browser-path request, so start-up and memory are unchanged for users who never meet a challenge.

3. **Core seam is a plain `HttpMessageHandler`.** `RequestExecutor.Browser` is an optional handler, set by the composition root. On a challenge the executor builds the request again with `RequestBuilder.Build` (the first message's content was consumed) and sends it through that handler, with the request settings attached as `RequestExecutor.SettingsOption` so the handler honours redirects and TLS verification. Detection lives in `BotCheck.IsChallenge`. Core knows nothing about WebView2; tests pass a fake handler. Scripted requests (`ScriptedRequest`) go through the same executor and get the fallback for free.

4. **The browser handler (`Ghostman.App`, `BrowserEngineHandler : HttpMessageHandler`).**
   - One `CoreWebView2Controller` parented to a hidden `HwndSource` (not a `Window`, so it never keeps the app open), created on the first browser-path request; calls are marshalled to the UI thread and run one at a time.
   - For a request it first puts the page on the request's own origin (`scheme://host:port/`), so Cloudflare's script runs in a real browser and the request is then a **same-origin** `fetch` (no CORS). It waits until the page has loaded and no check is showing. While the page stays on that origin with no check, later requests skip the navigation.
   - The request runs as `fetch` with method, headers (as pairs, so repeats survive) and body (base64, so every byte survives); the response comes back over `postMessage` with status, reason, headers and body (base64), and becomes an `HttpResponseMessage`, so the response view, tests and scripts see a normal response. Headers the browser forbids page script to set are dropped by the browser itself.
   - The user data folder sits next to the data file (`<data folder>\WebView2`), so it follows `GHOSTMAN_DATA` and clearance survives restarts.

5. **The user stays in control of checks.** Ghostman never tries to answer a check itself. If the origin is still showing a challenge after about 10 seconds (an interactive check, not one the browser clears on its own), Ghostman moves the engine into a window titled with the host, with a line saying what is asked, and waits for the user to complete the check or close the window (closing gives up: the request ends with an error saying the check was not completed). When the check clears, the engine goes back to its hidden parent and the window closes. The request's own timeout and Cancel still apply.

6. **Settings.** In `RequestSettings`:
   - `BrowserFallback` (default on): "When a bot check (Cloudflare) blocks a request, resend it through the Edge engine". Off means no automatic detection or resend; listed hosts are then sent directly too.
   - `BrowserHosts`: shown in Settings (General > Bot checks) as "Hosts sent through the Edge engine", a text box with one host per line, filled automatically as hosts challenge. A pasted URL keeps only its host; blanks and repeats are dropped. A text box rather than a list with Add/Remove buttons: it does the same with no extra controls.

   No per-request setting until someone needs one.

7. **Visible in the response.** `ResponseResult` gains `ViaBrowser`; the status line ends with "via Edge" and the notice beside it says the host has a bot check and where the list lives, because timings and header behaviour differ from a direct send.

## Known limits (accepted)
- **Headers the browser controls.** `fetch` cannot set `Host`, `Cookie`, `Content-Length`, `Connection`, `Accept-Encoding` and a few others; Chromium sets them. A user-set `Cookie` header is dropped on the browser path.
- **Separate cookie jar.** The browser keeps its own cookies (which is what carries the clearance). They are not shown in Ghostman's Cookies dialog (ADR 0023), and Ghostman's jar is not sent on the browser path.
- **Response headers.** `Set-Cookie` is never visible to page script; the browser applies it.
- **Redirects.** With "Follow redirects" off, `fetch` cannot show the 3xx itself (`redirect: 'manual'` returns an opaque response); Ghostman reports this as an error on the browser path rather than inventing a status.
- **TLS verification off** is honoured through `ServerCertificateErrorDetected` for the browser path.
- **Timings** include navigation and engine overhead; the notice says the response came through Edge.
- **WebView2 Runtime missing** (old Windows 10): the request ends with an error explaining that the Edge WebView2 Runtime is needed and where to get it.
- **The interactive-check window** is checked by hand: a test cannot complete a real check, and Ghostman must not.
- **Arms race.** Cloudflare can change what it accepts. A real Chromium engine is the most durable client-side answer, but not a guarantee.

## Security
- The hidden browser loads only the target origin of a request the user sent; Ghostman injects only its own `fetch` bridge script.
- No host objects are exposed to page script; DevTools, context menus and new windows are disabled; navigation away from the request's origin is cancelled.
- Messages are accepted only from the origin being served. That origin is the API the request was going to anyway, so it gains nothing it would not get from a direct send.

## Consequences
- Requests to Cloudflare-protected APIs work in Ghostman as they do in Postman, without per-API configuration.
- Direct sends are unchanged: no extra cost, the same cookie jar and headers, unless a challenge is detected.
- One NuGet dependency in `Ghostman.App`, on a Windows component already present. The planned Avalonia port (ADR 0027) would need its own engine for this path on Linux/macOS; the Core seam (an `HttpMessageHandler`) stays the same.
- Tests: `BrowserFallbackTests` (Core: detection, rebuild, POST body resent, switched off, a listed host skips the direct send, a challenged host is listed, older settings load); `BrowserHostsViewModelTests` (Presentation: the host list text, "via Edge" and the notice); `BrowserEngineHandlerTests` (Windows: the real engine against a local `HttpListener` whose first page is a self-clearing check: method, headers, exact multi-byte body, status and reason, redirects with follow off); `SettingsDialogTests` (the switch and list in the window). The send against a real Cloudflare-protected endpoint is checked by hand.
