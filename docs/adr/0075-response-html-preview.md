# ADR 0075: Response Preview tab for HTML

Status: proposed (2026-12-09; product gaps #60)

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
  and opens it with the OS. The notice says scripts in the page will run there. Files are deleted when the app exits.
- **Accessibility:** the WebView2 host has `AutomationProperties.Name = "Response preview"`; the notice and button
  are reachable by keyboard.

## Invariants
1. Preview never runs scripts inside the app and never shares cookies or storage with the bot-check engine.
2. No network request is made from Preview unless the user turns on external resources for that response.
3. Pretty / Raw / Tree behave exactly as today; Preview is additive.

## Consequences
- No new package. Windows users get an in-app preview; other OSes get a one-click path to their browser.
- Pages that need scripts to draw (single-page apps) look blank in-app; that matches the safety goal and the notice
  says to use "Open in browser".
- Image / PDF preview needs the raw response bytes, which `ResponseResult` does not keep; a later ADR if asked for.
- Tests: `ResponseViewModel` `CanPreview` rules (Presentation.Tests); the hardening settings and navigation cancel
  (Desktop.Tests on Windows); the temp-file path and cleanup (Desktop.Tests, all OSes).
