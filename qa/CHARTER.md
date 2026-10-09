# Ghostman QA charter

What to test, and what Postman does (the baseline). The `qa-engineer` agent reads this first, then checks `README.md`, `handover.md` and `docs/adr/` for anything newer. Keep it current: when a feature ships, add its row here.

**Classification of findings**
- **Defect** - Ghostman claims to support it (README/ADR) and it is wrong, crashes, loses data, or sends a different request than configured.
- **Deviation** - works as designed but differs from Postman in a way users will notice. Say which behaviour you expect and why (cite Postman docs if unsure).
- **Gap** - not implemented and listed as a known limitation (see the end). Do not file one defect each; record them once in the report's "Known gaps confirmed" section.

**Severity:** S1 crash, data loss, or request cannot be sent. S2 wrong request sent / wrong data shown / feature broken, no reasonable workaround. S3 minor or has a workaround. S4 cosmetic.

## Areas

Each row: *Ghostman today* -> **what to verify against Postman**.

### 1. Request line and URL
- Methods GET POST PUT PATCH DELETE HEAD OPTIONS; URL box with `{{variables}}`.
- Verify: every method really goes out as that method (check the echo-server log); URL without scheme (Postman prepends `http://`), spaces/unicode/`#`/`?` and already-encoded `%20` in the URL (must not be double-encoded), trailing spaces, very long URL (8k), invalid URL and unreachable host give a readable error and never hang the UI, Enter in the URL box sends, query typed in the URL **and** rows in Params both reach the server (Postman keeps the two in sync; Ghostman keeps them separate - record how it behaves, including duplicates).

### 2. Params and Headers grids
- Rows with an On checkbox, add/remove rows, `{{variables}}` in keys and values.
- Verify: disabled rows are not sent; empty key ignored; duplicate keys both sent in order; empty value (`a=`) vs no value; special characters are encoded exactly once (`& = + % ' " é 日本`); header names are case-insensitive; a user `Content-Type` wins over the automatic one; headers Postman sends automatically (User-Agent, Accept, Accept-Encoding, Connection, Host) - note what Ghostman sends instead; grid editing: commit on Tab/Enter, Esc cancels, delete key, paste a multi-line block, undo.

### 3. Auth
- None, Bearer, Basic, API Key (header or query), all with `{{variables}}`.
- Verify against `/auth/*` endpoints: Bearer sends `Authorization: Bearer <token>` (no double prefix if the user typed "Bearer "); Basic base64 of `user:pass` incl. unicode and `:` in the password; API key in header vs query, key name with spaces; switching type keeps the other types' fields but only the selected type is sent; empty token behaviour (Postman omits the header). Passwords are shown in clear text (Postman masks them) - record as deviation.

### 4. Body
- Raw with language Auto/Text/JSON/XML/HTML/JavaScript (sets Content-Type; a user header wins; Auto = JSON if it starts with `{`/`[`), **Beautify** (JSON/XML, keeps `{{variables}}`, reports invalid input), **coloured editor** (JSON/XML/variables; a transparent TextBox over a coloured copy), x-www-form-urlencoded, form-data (text rows, file rows, **several files = several rows with the same key**), saved per type (switching type loses nothing).
- Verify: Content-Type per language and per body type (multipart boundary present, charset); GET/HEAD send no body (Postman *does* send a body on GET - record); empty body sends nothing; unicode, CRLF vs LF, 1 MB body, tab characters; Beautify on invalid/empty/huge input, on a body with `{{id}}` outside quotes, and that it keeps number formatting (`1.50`, `12345678901234567890`); undo (Ctrl+Z) after Beautify; **editor**: type, delete, select with mouse and Shift+arrows, caret visible, text never doubled or offset from its colour layer, scrolling long lines/many lines keeps colours aligned, paste, drag-select, IME/emoji, both themes, switching language while text is present, body over 200 000 characters (not coloured, still editable); form-data: missing file shows a clear error and sends nothing, file stays unlocked after send, large file streams, MIME type from extension, file path with spaces/unicode, `{{dir}}/a.png`, Browse with multi-select, cancel changes nothing.

### 5. Sending and the response
- Status line (code, reason, time, size) coloured by class; Pretty / Raw / Tree views; Copy; Find in body (next/previous, wrap, count); Export; saved responses (save, picker, rename, delete); coloured JSON; plain fallback over 200 000 chars; tree capped at 5 000 nodes; per-tab send.
- Verify: 2xx/3xx/4xx/5xx and unusual (204 no body, 304, 418, 599) all display; redirects (Postman follows up to 10; Ghostman: record the count and whether the final URL is shown); timeout (60 s in Ghostman, none by default in Postman); connection refused / DNS failure / TLS error messages; the UI stays responsive during a slow request and **other tabs can send meanwhile**; the response lands in the tab that sent it after switching tabs; no cancel button (Postman has Cancel); response time and size correct (compare with the server log); gzip/deflate bodies decoded; binary and non-UTF-8 bodies (no corruption of the displayed text, Export writes what is shown - record); minified vs pretty JSON, invalid JSON served as application/json (no colours, no crash), XML/HTML/text bodies (Postman has a Preview tab - gap); very large (5 MB) response: time to show, memory, scrolling; Find: case sensitivity, empty term, special characters, match at the very start/end, count correct after a new response; Copy copies what is shown; Export of Pretty vs Raw; response headers tab content/order/duplicates (multiple Set-Cookie); Tree: expand/collapse all, deep nesting, keys with dots, empty arrays/objects; mouse wheel over every part of the body area.

### 6. Tabs
- Many tabs, per-tab editor/response, `+` and `x`, closing the last leaves a blank one, opening a stored request that is already open selects its tab, confirmation when closing a tab with unsaved edits, tabs restored after restart.
- Verify: title shows method + name/URL and truncates; unsaved indicator (Postman shows a dot - note how Ghostman shows it, if at all); Close prompt wording and the Cancel path; closing the selected/first/last/middle tab selects a sensible neighbour; 30 tabs; keyboard: Ctrl+S (save), Ctrl+Enter (send), Ctrl+T/Ctrl+W (Postman) - record which work; tab order of controls; restoring a tab with unsaved edits keeps them and still prompts; editing in one tab never changes another.

### 7. Collections and history
- Add/delete, rename, duplicate (deep, with saved responses), move to another collection, sort (name A-Z/Z-A, method), filter (name contains, case-insensitive, expands matches, count), Import/Export Postman v2.0/v2.1, Save (silent overwrite) and Save as dialogs, history (newest first, cap 100, opens a new tab).
- Verify: delete asks first? (Postman confirms) and what happens to open tabs of deleted requests; names with duplicates, empty, whitespace, 200 chars, unicode; rename of a request open in a tab updates the tab; an added collection appears exactly once; import: folders (flattened as `Folder / Request`), inherited auth, `{{variables}}` kept, collection variables -> environment, examples -> saved responses, scripts/binary/GraphQL/OAuth skipped **with a warning**, v1 or broken JSON gives a clear error, a name clash gets `(2)`, a 5 MB collection; export then import round-trips every field; exported JSON opens in Postman (check schema fields: `info.schema`, `item[].request`, `auth`, `body.options.raw.language`); filter with no match, with regex characters, while a tab is open; sort persists; history entry content equals what was sent (after variables?), dedupe, cap at 100, opening it never overwrites a saved request; right-click on a request opens it as well (note); context-menu items enabled/disabled correctly; keyboard (arrows, Enter, Delete, F2) in the tree.

### 8. Environments
- Add/remove/edit in a dialog, active environment picker, import/export Postman environment files, `{{var}}` everywhere (URL, params, headers, auth, bodies, file paths), unknown variables left as `{{name}}`.
- Verify: switching environment changes the next request only; disabled variable rows are ignored; duplicate variable names (last wins? first?) and duplicate environment names; variable value containing `{{other}}` (Postman resolves one level only? check and record), `$`, quotes, newlines, unicode; case sensitivity of names; whitespace inside `{{ name }}`; removing the active environment; empty name; import of a collection file by mistake gives a clear error; export/import round trip; secrets are plain text (Postman has secret type - gap); no globals or collection scope (gap) - but imported collection variables appear as `<collection> variables`.

### 9. Persistence and robustness
- `%APPDATA%\Ghostman\data.json` (collections, environments, history, active env, theme, UI state) is written when the window closes. QA runs use `GHOSTMAN_DATA` = a throw-away file.
- Verify: close and reopen restores everything (tabs with edits, selection, filter, view mode per tab, theme, window size/position/maximized); **kill the process (crash) and see what is lost** (Postman autosaves - record as deviation with severity by how much work is lost); a missing, empty, truncated or hand-corrupted data.json starts clean without a crash **and does not silently destroy a good file you can still recover** (record exactly what happens); data.json from the older format (no `Ui`, no `Theme`, no `RawLanguage`) loads; very large data (1 000 requests, 100 history entries with big bodies); two instances at once (last close wins?); read-only data file or full disk gives a message not a crash; window restored on a screen that no longer exists.

### 10. Look and feel, accessibility
- Light / Dark / System theme, flat rounded controls, underline tabs, coloured methods and status, Segoe UI Variable.
- Verify in **both** themes at 100%, 125%, 150% scale and at the minimum size (820 x 520) and maximized: no clipped text or buttons, no horizontal page scroll, readable contrast (muted text, disabled controls, placeholders, selection), hover/pressed/focus states visible, keyboard-only use (Tab order, Enter/Space on buttons, arrows in lists, Esc in dialogs), dialogs (Environments, Save, Rename) themed and centred, context menus and combo popups themed (check popup colours - they use system colours), data-grid check boxes and the tree expanders in dark, tooltips, scrollbars (thin, usable with the mouse), title bar follows the theme, screen reader names for the controls (UI Automation Name/AutomationId present and meaningful), the **Dark -> Light switch while a dialog or popup is open**, theme switch with 20 tabs open (speed), System theme follows Windows only at start/when picked (known).

### 11. Performance and stability
- Verify and time: start-up with a 50 MB data.json; 5 MB JSON response in Pretty/Tree; typing latency in a 200 000-character body; 50 rapid Send clicks (queueing, duplicates, history growth); 30 tabs sending at once; memory after 200 sends (watch the process); the window never "(Not Responding)" during any of it. Capture crashes: Windows Event Log (Application, .NET Runtime / Application Error) and `%LOCALAPPDATA%` crash dumps if present.

### 12. Security and privacy (observations, not penetration testing)
- Secrets (tokens, passwords, API keys, environment values) are stored and exported in clear text; `data.json` readable by anyone with the profile; Postman export includes auth secrets and file paths; XML Beautify refuses DTDs; invalid TLS certificates: what does the user see; file upload of a path the user typed (no sandbox) - record, severity S4/S3 as appropriate.

## Known gaps (from README/handover - confirm once, do not file individually)
No cookies tab or cookie jar; no OAuth 1/2 or other auth types (Digest, AWS, NTLM, Hawk); no binary-file or GraphQL body; no pre-request/test scripts, no chaining or test results; no collection runner, no mock server, no WebSocket/gRPC/SSE; no folders (flattened), no drag-and-drop in the tree, no globals/collection variable scopes, no secret/initial-vs-current variable values; no response Preview/Visualize tab, no cancel for an in-flight request, no proxy/SSL/redirect/timeout settings, no cloud sync/accounts; Windows only; the data file is saved on close, not continuously.
