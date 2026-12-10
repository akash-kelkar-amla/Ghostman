# ADR 0075: Response Preview tab for HTML

Status: accepted (2026-12-09; product gaps #60)

## Context
Postman's response pane has a Preview view that renders an HTML answer as a page. Ghostman shows HTML only as text
(Pretty / Raw, ADR 0061), which makes error pages from proxies, gateways and frameworks hard to read. Avalonia 11 has no
built-in web view. The only browser engine in the app is WebView2 (`Microsoft.Web.WebView2`, ADR 0064), Windows only.
`ResponseResult.Body` is the decoded text of the response, so this ADR covers HTML, not images or PDFs.

A response is untrusted content. Rendering it must not run its scripts with any access to the app, reach the local
file system, or send the user's cookies or tokens anywhere.

## Options considered
- **WebView2 on Windows, "Open in browser" elsewhere** (chosen). Reuses the package Desktop already has; no new ADR
  for a dependency. macOS / Linux get a working, if less integrated, path.
- A cross-platform web view (CefGlue, a WebKitGTK / WKWebView wrapper, Avalonia's commercial `NativeWebView`): a large
  native dependency per OS, or a licence, for one view. Rejected for now, as in ADR 0064.
- A simplified HTML-to-Avalonia renderer (strip tags, show text with headings): looks nothing like the page, which is
  the whole point of Preview. Rejected.

## Decision
- **Presentation:** `ResponseViewModel` gets `CanPreview` (the response's `Content-Type` is `text/html` or
  `application/xhtml+xml`, or the body starts with `<!DOCTYPE html` / `<html`) and `PreviewHtml` (the body). Preview is
  a fourth body view next to Pretty / Raw / Tree; it is offered only when `CanPreview` is true. The view sets an
  `OpenInBrowser` delegate.
- **Desktop, Windows:** a `ResponsePreview` control hosts a WebView2 in its own user-data folder under the profile's
  temp folder (not the bot-check engine's, so no cookies are shared). It is created lazily the first time Preview is
  opened. Hardening, all set before `NavigateToString`:
  - `IsScriptEnabled = false`, `AreDefaultScriptDialogsEnabled = false`, `IsWebMessageEnabled = false`,
    `AreDevToolsEnabled = false`, `AreHostObjectsAllowed = false`, `IsStatusBarEnabled = false`.
  - `NavigationStarting` cancels everything except the initial string navigation; a clicked link opens in the
    system browser only after the user confirms the URL.
  - `WebResourceRequested` for `*` blocks every sub-request (images, CSS, fonts) by default, so viewing a response does
    not call out to the network. A "Load external resources" toggle on the Preview toolbar lifts this for the current
    response only; it is off on every new response.
  - `NewWindowRequested` is handled and cancelled.
- **Desktop, macOS / Linux (and Windows without the WebView2 runtime):** Preview shows a notice and an "Open in browser"
  button. It writes the body to a new file in a fresh folder under the profile's temp folder (`preview-<guid>.html`)
  and opens it with the OS. The notice said scripts in the page would run there; since the #235 amendment they are blocked there too. Files are deleted when the app exits.
- **Accessibility:** the WebView2 host has `AutomationProperties.Name = "Response preview"`; the notice and button
  are reachable by keyboard.
- **App manifest (amendment, 2026-12-09):** Avalonia hosts the engine through `NativeControlHost`, whose Win32 child
  window cannot be created unless the executable declares Windows 10/11 support. `Ghostman.Desktop` gets an
  `app.manifest` with only that `supportedOS` entry (as Avalonia's own templates have). Without it, opening Preview
  ended the app.
- The "Find in body" box is hidden in Preview, which has no text to search.
- **URL and content rules (amendment, 2026-12-09, issue #235):**
  - Every URL handed to the OS shell goes through `Ghostman.Core.Security.WebLinks` first: `Web` accepts only absolute
    `http` / `https` URLs, so `file:`, UNC paths, `javascript:` and custom protocols are never opened. This covers sign-in
    and terms / privacy links (`Shell.cs`) and links clicked in the preview. The update link uses `UpdatePage`: `https`
    on `github.com` only, whatever the update endpoint (or `GHOSTMAN_UPDATE_URL`) returns.
  - With "Load external resources" on, the in-app preview loads only `http` / `https` sub-resources (plus the page's own
    `data:` / `about:`); `file:`, UNC and other schemes stay blocked, so a `file://attacker/share/a.png` image cannot
    make Windows send the user's credentials.
  - Every "Open in browser" file starts with
    `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data: https:; style-src 'unsafe-inline' https:">`
    (after a leading doctype, else first, so it is in the head before anything else). Scripts in the page no longer run
    in the browser and cannot probe local services; https images and styles still draw. A policy of the page's own
    can only narrow this. Pages that need scripts to draw look blank there too.

## Invariants
1. Preview never runs scripts inside the app and never shares cookies or storage with the bot-check engine.
2. No network request is made from Preview unless the user turns on external resources for that response, and then
   only over http / https.
4. Nothing reaches the OS shell but an http / https URL that passed `WebLinks`, or the app's own preview file.
5. No script of a response runs, in the app or in the browser.
3. Pretty / Raw / Tree behave exactly as today; Preview is additive.

## Consequences
- No new package. Windows users get an in-app preview; other OSes get a one-click path to their browser.
- Pages that need scripts to draw (single-page apps) look blank in-app; that matches the safety goal and the notice
  says to use "Open in browser".
- Chromium's private-network rule blocks a page loaded from a string from fetching `localhost` / private addresses,
  so a page's resources on a local server do not load even with "Load external resources" on. Public resources do.
  Relative URLs do not resolve either (the page has no base URL). "Open in browser" is the way to see those.
- Image / PDF preview needs the raw response bytes, which `ResponseResult` does not keep; a later ADR if asked for.
- Tests for the amendment: `WebLinksTests` in Core.Tests (schemes, UNC, the github.com rule) and
  `ResponsePreviewTests` in Desktop.Tests (`AllowsResource` with external resources on, the CSP in the browser file).
- Tests: `ResponsePreviewTests` in Presentation.Tests (when Preview is offered, the fall back to Pretty, the toggle
  reset, Open in browser) and in Desktop.Tests (the navigation / resource / link rules, the notice without an engine,
  the temp files and their cleanup). The engine settings need a real WebView2, so they are checked in the real window.
- Verified (2026-12-09) in the real Avalonia window on Windows against a local 502 HTML page with a script, a
  stylesheet and images on other hosts, and a link: the page renders, its script does not run, no request reaches the
  other hosts until the toggle is on (then the public image loads; the local ones stay blocked, see above), a new
  response turns the toggle off, a clicked link is cancelled and offered in a "Open this link in your browser?"
  dialog, Open in browser writes `Temp/preview-<guid>/preview-<guid>.html` next to the data and the folder is gone
  after the app closes, the engine keeps its profile in `Temp/PreviewEngine` (not the bot-check engine's `WebView2`),
  and a JSON response puts the view back to Pretty without Preview in the list. Not run on macOS / Linux.
