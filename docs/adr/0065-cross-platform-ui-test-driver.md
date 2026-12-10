# ADR 0065: Cross-Platform UI Test Driver

Status: accepted (2026-11-25; plan Phase 5, step 5.4)

## Context

`qa/tools/ui.ps1`, `qa/tools/verify-real-window.ps1`, `qa/CHARTER.md`, and `.claude/agents/qa-engineer.md` drove Ghostman through Windows UI Automation (`UIAutomationClient`, `System.Windows.Forms.SendKeys`, `System.Drawing`, and `user32.dll` `PrintWindow`). That stack only runs on Windows and cannot drive `Ghostman.Desktop` on macOS or Linux.

Plan step 5.4 (`RQ-5.4`) requires a UI test driver that runs on Windows, macOS, and Linux, and moves the QA charter and `qa-engineer` agent tooling off Windows UI Automation.

OS-native accessibility bridges (macOS `NSAccessibility`, Linux `AT-SPI2`, Windows `UIA`) have incompatible APIs, require OS-level accessibility permissions on macOS, and do not capture window-only screenshots portably.

## Decision

### 1. Opt-in in-process UI driver in `Ghostman.Desktop`
Add `Ghostman.Desktop.Automation.UiDriverServer` inside `src/Ghostman.Desktop`:
- **Opt-in only**: started in `App.OnFrameworkInitializationCompleted` **only** when `GHOSTMAN_UI_PORT` is set to a valid port **and** `GHOSTMAN_UI_TOKEN` is set (`1..65535`, or `0` to bind an ephemeral port and write it to `GHOSTMAN_UI_PORT_FILE` if set). When `GHOSTMAN_UI_PORT` is unset, no socket is opened and no driver code runs.
- **Loopback-only HTTP/JSON**: uses .NET's built-in `TcpListener` bound strictly to `IPAddress.Loopback` (`127.0.0.1`) with `System.Text.Json`. No new NuGet packages are added. Every request must include `X-Ghostman-Ui-Token: <token>` (see the amendment below).
- **UI-thread dispatch**: inspects and drives `IClassicDesktopStyleApplicationLifetime.Windows` (main window and any owned dialogs) and open `Popup` roots on `Dispatcher.UIThread`.

### 2. Driver endpoints
- `GET /health` — readiness check.
- `GET /windows` — list open windows (title, width, height, x, y, active).
- `GET /tree` — dump controls (`id` from `Control.Name` or `AutomationProperties.AutomationId`, `type`, `name` from `AutomationProperties.Name` / `AccessibleTreeViewItem.NameOf` / visible text, `value`, `enabled`, `visible`, `bounds`).
- `GET /find` — find the first matching control (`id`, `name`, `type`, `window`).
- `GET /text` and `GET /state` — read text/value and state (`enabled`, `visible`, `checked`, `selected`, `expanded`).
- `POST /set-text` — set `TextBox.Text`, `CodeEditor.Text` (when not read-only), or `PasswordTextBox.Text`.
- `POST /invoke` — invoke a `Button` (executing its `Command` or raising `ClickEvent`), select a `TabItem`, toggle a `ToggleButton`/`CheckBox`, select a `TreeViewItem`/`ListBoxItem`, or invoke a `MenuItem`.
- `POST /select` — select an item in a `ComboBox` by text or index, or select a `TabItem`/`TreeViewItem`.
- `POST /expand` — expand or collapse a `TreeViewItem`, `Expander`, or `ComboBox`.
- `POST /focus` — focus a control.
- `POST /keys` — send keystrokes and shortcuts (SendKeys-compatible syntax: `^` Ctrl, `+` Shift, `%` Alt, `{ENTER}`, `{ESC}`, `{TAB}`, etc.) to the focused element / active window using Avalonia input events.
- `POST /resize` — resize/move the main window (e.g. `820x520` minimum-size verification).
- `GET /screenshot` — render **only** the target window to PNG via Avalonia's `RenderTargetBitmap`.
- `POST /close` — close the main window gracefully (`window.Close()`).

### 3. Cross-platform PowerShell client (`qa/tools/ui.ps1`)
Rewrite `qa/tools/ui.ps1` for PowerShell 7 (`pwsh`) using `Invoke-RestMethod` against `127.0.0.1:$port`, removing all Windows-only assemblies (`UIAutomationClient`, `System.Windows.Forms`, `System.Drawing`, `user32.dll`). Keep the existing cmdlet names (`Start-Ghostman`, `Stop-Ghostman`, `Find-Ui`, `Wait-Ui`, `Get-UiText`, `Set-UiText`, `Invoke-Ui`, `Select-Combo`, `Focus-Ui`, `Send-Keys`, `Save-Screenshot`, `Dump-Ui`) and add `Expand-Ui`, `Resize-Ghostman`, `Get-UiState`, and `Get-GhostmanWindows`.

### 4. QA charter and agent tooling
Update `qa/tools/verify-real-window.ps1`, `qa/CHARTER.md`, and `.claude/agents/qa-engineer.md` to use the cross-platform driver against `Ghostman.Desktop`.

## Invariants
1. **Zero overhead when off**: when `GHOSTMAN_UI_PORT` is unset, `Ghostman.Desktop` opens no port and starts no background listener.
2. **Secret protection**: `PasswordTextBox` never exposes its text via `GET /text` or `GET /tree` (returns `""`, matching `PasswordTextBox.Peer`).
3. **Window-only screenshots**: `GET /screenshot` renders only the Avalonia `Window` visual via `RenderTargetBitmap`, never capturing the user's desktop.
4. **No new packages**: `Ghostman.Core`, `Ghostman.Presentation`, and `Ghostman.Desktop` add no NuGet dependencies.
5. **Token always required**: the driver never serves a request without the token (see the amendment).

## Amendment (2026-12-09, issue #234: CSRF and DNS rebinding)
Bound to loopback is not enough: any web page the user visits can POST `text/plain` JSON to `127.0.0.1` without a preflight (CSRF), and DNS rebinding lets a page read `/text`, `/tree` and `/screenshot`. So:
- **Token required.** `GHOSTMAN_UI_PORT` without `GHOSTMAN_UI_TOKEN` starts no driver (a line on stderr says why); `UiDriverServer` refuses an empty token. A wrong or missing `X-Ghostman-Ui-Token` gets **401**; tokens are compared with `CryptographicOperations.FixedTimeEquals`. `qa/tools/ui.ps1` (`Start-Ghostman`) already generates a fresh token per launch and sends it.
- **Host and Origin.** A request whose `Host` is not exactly `127.0.0.1:<port>`, or that carries any `Origin` header, gets **403** before the token is checked. Browsers always send `Origin` on cross-origin POSTs and send the attacker's host name after rebinding; `Invoke-RestMethod` and `HttpClient` send neither. Clients must therefore use `http://127.0.0.1:<port>`, not `localhost`.
- **Limits.** A `Content-Length` over 1 MB gets **413** without reading the body; a client that has not sent a whole request within 10 seconds is disconnected.
