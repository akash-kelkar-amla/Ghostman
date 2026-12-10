# ADR 0035: Pre-request and post-response scripts run in a sandboxed Jint engine in Core

Status: accepted (steps 1 to 3 built)

## Context
Postman runs a JavaScript **pre-request script** before a request is sent and a **post-response script** (the
Tests tab) after the response arrives. People use them to copy a token from a login response into a variable, to
compute a timestamp or an HMAC signature, to assert on the response, and to log. Ghostman has no scripts: the
Postman importer counts a request's `event` array and drops it with "scripts in N item(s) not imported"
(ADR 0005), and the QA charter lists "no pre-request/test scripts" as a known gap.

A team review (PM, architect, developer, QA) agreed on four things before any code:
- the supported part of Postman's `pm.*` API is decided up front, and anything outside it fails loudly;
- scripts are untrusted code: they arrive with imported and shared collections;
- the engine is a new package in `src`, which needs this ADR;
- it is several pull requests, not one.

Constraints:
- `Ghostman.Core` has no packages so far and must run on Windows, macOS and Linux. Its tests run on all three in CI.
- `RequestExecutor.ExecuteAsync(request, scope, settings, ct)` reports failures as a result, never as an exception,
  and is used by one caller (`MainViewModel.SendAsync`).
- Variables come from three lists (environment, collection, globals). `VariableScope.Merge` returns a **new** set
  over those lists. A script can therefore change an existing variable through it, but cannot add one to the right
  scope.
- Every change to what is saved adds a migration step (ADR 0028). A change to what `RequestDef.ContentHash` covers
  makes shared requests look edited (ADR 0029, point 6).

### Spike
A throwaway console app (not committed) ran Jint 4.17.0 with a hand-written `pm` object over a few host functions.
Results on .NET 8, Release build:

| Check | Result |
| --- | --- |
| `pm.environment.set('token', pm.response.json().access_token)` | written to the environment list |
| writes to `collectionVariables` and `globals`; `pm.variables.get` reads environment, then collection, then globals | each write in its own list, precedence right |
| three `pm.test` calls, the middle one failing | pass, fail ("expected 1 to deeply equal 2"), pass; the script went on |
| `while (true) {}` | stopped: statement limit after 227 ms; with a time limit only, `TimeoutException` after 1002 ms |
| unbounded array growth | stopped: `MemoryLimitExceededException` after 127 ms (32 MB limit) |
| unbounded recursion | stopped: `RecursionDepthOverflowException` after 5 ms (depth 256) |
| `typeof System, importNamespace, require, fetch, XMLHttpRequest, setTimeout` | all `undefined` |
| `Function('return this')().System`; `GetType` on a host object | `undefined`: no route to .NET types |
| runtime error / syntax error | `JavaScriptException` with the message and line number, for both (a syntax error is a JS `SyntaxError`, not a separate exception) |
| pre-request script adds a header computed by a host HMAC-SHA256 function | header set, value correct |
| cancellation token cancelled after 300 ms | `ExecutionCanceledException` after 394 ms |
| `pm.response.json()` on a 1.5 MB body | 94 ms, within the limits |
| 200 runs, each on a new engine | 47 ms in total, 0.23 ms per run |

Package facts: Jint 4.17.0 (BSD-2-Clause) pulls in only Acornima 1.7.0 (BSD-3-Clause), the parser. Both are pure
managed code with a `net8.0` build. Together they add about 3 MB.

## Decision
1. **Engine: Jint, pinned to 4.17.0, referenced by `Ghostman.Core` only.** This is the first package in `src`.
   It is acceptable because it is pure managed code (one build for all three systems, the Core tests keep running
   everywhere), permissively licensed, has no native parts and has one small dependency. Version upgrades are
   ordinary pull requests that must keep the sandbox tests green.
2. **The sandbox is the engine's default, kept closed, and checked by tests.**
   - `AllowClr` is never called. No .NET object is handed to a script. `pm` is plain JavaScript over a few host
     functions that take and return strings, numbers and booleans.
   - Each run gets a new engine (0.23 ms), so nothing leaks from one run to the next.
   - Limits per run: 5 s, 64 MB, call depth 256, and the Send button's cancellation token. Hitting a limit is
     reported like a script error ("Script stopped: took longer than 5 s").
   - There is no file access, network, timer, `require` or `eval` of outside code. `pm.sendRequest` is not in v1
     (point 6).
3. **What scripts can do is no more than a request can already do, and that is the trust model.** A stored request
   can already send `{{any secret}}` to any URL, and a teammate's change to a shared request already runs when you
   press Send. A script can read the same variables and change the same request, so it adds no new way to leak
   data. It only makes a leak harder to spot by eye. v1 therefore adds no trust prompt. When a pull changes a
   script, the change is shown like any other edit. Revisit when scripts gain `pm.sendRequest`, which can reach a
   second host without the URL showing it. **Superseded in part by ADR 0082 (2026-12-09):** scripts no longer see
   secret variables or read files, and a request uploads only files chosen on this computer.
4. **Where scripts are stored: on the request, in v1.** `RequestDef` gets `PreRequestScript` and
   `PostResponseScript` (strings), stored only when not empty, like `PathVariables`. Requests without scripts then
   serialize and hash exactly as before, and shared collections do not look edited. Scripts are part of the shared
   content, so they sync with the request. Schema version 6: an empty step, because an older file has no scripts.
   **Folder and collection scripts are not in v1.** They need a change to `Folder.ContentHash` and a run order
   (collection, then folder, then request, as in Postman). The importer keeps warning about them.
5. **Where it runs: a Core `ScriptRunner` and one Core method that sends with scripts.**
   `Ghostman.Core/Scripting/ScriptRunner` runs one script against a context and returns a `ScriptReport` (test
   results, console lines, error, variable writes). `RequestExecutor` is not changed. A Core method that sends a
   request with its scripts does this, in order:
   1. run the pre-request script on a copy of the request;
   2. resolve variables against the scopes as the script left them;
   3. send through `RequestExecutor`;
   4. run the post-response script.

   `MainViewModel.SendAsync` calls that method instead of the executor. The collection runner and any other front
   end can use it later. Script changes to the request (URL, method, headers, raw body) apply to the copy being
   sent, never to the tab or the saved request. History keeps the tab's request, as today, so the script runs
   again on resend.
6. **API: a named part of Postman's `pm` API, so imported scripts run unchanged where they use only that part.**
   v1 has:
   - `pm.environment`, `pm.collectionVariables`, `pm.globals`: `get`, `set`, `unset`, `has`.
   - `pm.variables.get` and `pm.variables.replaceIn`.
   - `pm.request`: `url`, `method`, and `headers` (`add`, `upsert`, `remove`, `get`), plus the raw `body`.
   - `pm.response`: `code`, `status`, `responseTime`, `headers.get`, `text()`, `json()`.
   - `pm.info`: `eventName`, `requestName`.
   - `pm.test` and `pm.expect`, with the Chai chains Postman snippets use: `to`, `be`, `have`, `not`, `equal`,
     `eql`, `include`, `ok`, `true`, `false`, `a`/`an`, `above`, `below`, `property`, `lengthOf`, and
     `have.status`, `have.header`, `have.jsonBody`.
   - `console.log`, `info`, `warn`, `error`.
   - `btoa`, `atob`.
   - A host-backed `CryptoJS` subset: `MD5`, `SHA1`, `SHA256`, `SHA512`, `HmacSHA1`, `HmacSHA256`, `HmacSHA512`,
     and `enc.Hex`, `enc.Base64`, `enc.Utf8`. Computed with `System.Security.Cryptography`, not a bundled
     library.

   Anything else on `pm` (`sendRequest`, `cookies`, `vault`, `visualizer`, `execution`, `require`,
   `postman.setNextRequest`, timers) throws "`pm.sendRequest` is not supported by Ghostman yet". It never returns
   `undefined` silently. The list lives in one place in Core, and the import notice and the docs both read it.

   **Amended 2026-11-12: the object is named `gm` (Ghostman).** The editor hints, completion list, error messages
   and docs say `gm`. `pm` stays as a second name for the same object (`pm === gm`), and completion follows it
   too, so the promise above holds: a Postman script runs unchanged. The rest of this ADR still writes `pm`; read
   it as `gm`.

   **Amended 2026-11-17 by ADR 0047:** `gm.expect` and `pm.expect` use real `chai.js` (MIT) in Jint; response assertions are provided by a Chai plugin. See [ADR 0047](0047-real-chai-assertions-in-jint.md).
7. **Variable writes go to the scope the script names, are applied when the script ends, and are saved like hand
   edits.**
   - A script works on copies of the three lists. When it ends, its writes are applied to the real lists on the
     UI thread. The model never changes while a request is being sent, and autosave picks up the change.
   - A write to a variable that exists keeps its `Secret` flag, so the value is still encrypted on save
     (ADR 0031). A new variable is enabled and not secret.
   - `pm.environment.set` with no active environment is dropped with a console warning.
   - `pm.collectionVariables.set` for a request not saved in a collection is dropped with a console warning.
   - Writes made before an error still apply, as in Postman.
   - Scripts can read secret values. Signing needs them, and a request can already send them.
8. **Failures:**
   - A failing pre-request script stops the send, as in Postman. The response pane shows the error and the line,
     and no request leaves the machine.
   - A failing post-response script keeps the response. The error shows under Test results, and the tests that
     ran before it keep their result.
   - Neither ever ends the app: Jint exceptions are caught at the `ScriptRunner` boundary, the same way
     `RequestExecutor` does it.
9. **Output is not saved.** Test results and console lines live with the response in memory, like the response
   itself. They are not written to `data.json`, history or saved responses (a saved response keeps what it keeps
   today). Console output is capped at 1,000 lines per run.
10. **Postman import and export carry request scripts.** Import fills the two fields from a request's `prerequest`
    and `test` events (`exec` lines joined). The notice counts imported scripts and names calls outside point 6.
    Folder and collection events are still skipped with a warning. Export writes the two fields back as events.
11. **UI (WPF, thin views):** a **Scripts** tab in the request editor with a Pre-request and a Post-response editor,
    and **Test results** (passed/failed count, each test with its message) and **Console** tabs beside Body,
    Headers and Cookies in the response. The editors have no colouring in v1, but they do have **completion**:
    - **Core decides what to offer.** `ScriptCompletion` (Core, UI-free, tested on all three systems) reads the
      script up to the caret, skipping strings and comments, and offers:
      - the members of the `pm` object being typed (after `pm.`, `pm.environment.`, `pm.response.` and so on);
      - the top-level names `pm`, `console` and `JSON`;
      - inside the quotes of `pm.environment.get('…')`, `set`, `unset` and `has`: the variable names of that
        scope. `pm.variables` offers every scope.
    - **One source of truth.** What `ScriptCompletion` offers is exactly what `ScriptRunner` provides. A test runs
      every offered member through the runner and fails if one is missing, so completion never suggests something
      that throws "not supported".
    - **The view works like the `{{variable}}` popup (ADR 0019).** `ScriptTextBox` (Views) shows a popup under
      the caret as you type and on Ctrl+Space. Up and Down move through it, Enter or Tab inserts, Esc closes it, and
      a click picks an item. Each item shows its signature (`get(name)`). Picking one is an edit of the box, so
      Ctrl+Z still works. Variable names come from the inherited `VariablesViewModel` that the `{{` popup already
      uses.

    **Amended 2026-11-12: the editors are coloured, and completion offers the script's own names.**
    - `ScriptSyntax` (Core, beside `ScriptCompletion`) is a small scanner, not a parser. It gives the colour tokens
      (comments, strings, numbers, keywords, the API objects, declared names) and the names a script declares:
      `var`/`let`/`const` (a destructuring pattern too), function names and `function (...)` parameters.
    - `ScriptCompletion` offers those names where it offers the top-level names, before them, except the name
      being typed at the caret. There are no scopes: a name declared anywhere in the script is offered everywhere.
    - The view colours the way the raw body does: the box turns transparent over a read-only coloured copy
      (`ColouredTextBehavior`), scrolled in step. Scripts over 200,000 characters are not coloured.

## Options considered
- **ClearScript (V8).** The fastest engine with full modern JavaScript, but it ships native V8 binaries per system
  (tens of MB) and its host-object bridge exposes .NET unless it is configured carefully. Rejected: native parts
  break "one build everywhere" for Core, and the speed is not needed for scripts that run in under a millisecond.
- **Other managed engines (NiL.JS, YantraJS).** Smaller communities and weaker sandbox limits (no memory limit
  built in). Rejected.
- **C# scripts through Roslyn.** No package-free route either, it has full .NET access by default, and no Postman
  script would run. Rejected.
- **No scripts: declarative "save this JSON path to a variable" and assertion rows**, as other clients do. Safe and
  simple, but imported collections still lose their scripts, and signing cannot be expressed. Kept in mind as a
  UI shortcut that could generate script lines later. Rejected as the answer.
- **Full Postman compatibility in v1** (`sendRequest`, `require` of bundled libraries, folder and collection
  scripts, `setNextRequest`). This is where the cost is: an async host for `sendRequest`, a run order, a runner for
  `setNextRequest`, and bundled third-party JavaScript. Rejected for v1. Each item can follow on its own.
- **A trust prompt before running scripts from an import or a pull.** Rejected for v1 by point 3. Revisit with
  `pm.sendRequest`.
- **Running on the merged scope and writing back through it.** It cannot add a new variable to the right scope,
  and it changes the model during the send. Rejected for point 7.

## Trade-offs
- `src` gets its first package, about 3 MB, and its update cadence becomes ours to follow.
- Imported collections that use folder or collection scripts, `pm.sendRequest`, Chai chains outside the list, or
  libraries through `require` stay partly broken. The import notice says which calls, so the next step can be
  chosen from real counts.
- The `CryptoJS` subset is a lookalike, not the library. Scripts that use `WordArray` methods beyond the listed
  encoders fail with a clear error.
- Scripts can read every secret in scope. That is the same power a request has, and it is accepted (point 3).
- A pull can change a script you run without a prompt. It is shown as an edit, like a URL change.
- Colouring and declared names come from a scanner (amendment to point 11). It misses arrow-function and `catch`
  parameters and second declarators (`let a, b`), and a quote inside a regex literal colours the rest of its line
  as a string. A parser (Acornima is already referenced through Jint) is the step up if that starts to matter.
- Completion understands member chains that start at a known name. It does not infer types: after
  `var r = pm.response.json(); r.` nothing is offered. That needs a JavaScript type model, which is not worth it for
  scripts this short.

## Delivery
One pull request per step, each with its tests:
1. Core: the package, `ScriptRunner`, the sandbox and limits, variables (with `pm.variables.replaceIn`), tests and
   console, `pm.response` and `pm.info` (so the headline use, a token from a login response, works end to end), the
   send-with-scripts method (`ScriptedRequest.SendAsync`); `RequestDef` fields; schema 6.
   Found while building it: Jint records stack frames for function calls only, so an unsupported `pm.x`, which fails
   on the property read, is reported without a line. Its message names the member.
2. Core: `pm.request` (on a copy of the request), the `expect` chains, `CryptoJS`, `btoa`/`atob`.
   Settled while building it:
   - `pm.request.url` is the address as text, before variables are filled in (not Postman's `Url` object), and the
     Params rows are still appended to it. The raw body is `pm.request.body.raw`; setting it makes the body raw.
   - `pm.response.to.be.ok` means status 200, as in Postman. Chains outside point 6 (`deep`, `oneOf`, ...) throw
     "`pm.expect().oneOf` is not supported by Ghostman yet".
   - Jint drops the caller's stack frame for a call in tail position (`return check(...)`), so the prelude never
     throws from one; otherwise the error loses its line.
3. Presentation and App: the Scripts tab, Test results and Console tabs; `SendAsync` uses the new method.
4. Postman import and export of request scripts; the QA charter updated.

## How it is verified
- Sandbox tests in `Ghostman.Core.Tests` (Windows, macOS, Linux):
  - the hostile scripts from the spike (endless loop, unbounded allocation, unbounded recursion) and a cancel;
  - `typeof` probes for `System`, `importNamespace`, `require`, `fetch`, `XMLHttpRequest` and `setTimeout`;
  - the `Function`-constructor probe.

  Each of these must stop or report, never hang or throw out of `ScriptRunner`.
- One acceptance case per item in point 6, and one per unsupported member showing the "not supported" message.
  The cases also cover failures: a throw, a syntax error with its line, too much console output, and a pre-request
  error that means no request is sent (checked with a fake `HttpMessageHandler`).
- Variable tests:
  - each scope gets its own writes;
  - precedence on read;
  - the `Secret` flag is kept;
  - with no environment, the write is dropped with a warning;
  - writes before an error apply;
  - the model is unchanged until the run ends.
- Corpus: a version 5 file loads at version 6 unchanged. A request without scripts has the same `ContentHash` as
  before.
- Import and export: a Postman collection with request, folder and collection scripts imports the request scripts
  and warns about the rest. Exporting and re-importing keeps them.
- Real window, through `GHOSTMAN_DATA`:
  - a login request whose post-response script stores the token, then a second request that sends
    `{{token}}`;
  - a failing test shows in Test results;
  - `console.log` shows in Console;
  - a pre-request error blocks the send.

## Amendment 2026-12-09: what has shipped since v1

Points 2 and 6 describe v1. Since then `gm.sendRequest` / `pm.sendRequest` (string or object request, callback
`(err, res)`), the collection runner and `gm.execution.setNextRequest` have shipped, so they no longer throw.
Two Postman forms were added after the 2026-12-08 QA pass:

- **`await pm.sendRequest(url)` (#217).** Without a callback `sendRequest` returns a promise. A script that contains
  `await` runs as the body of an async function, opened on its first line so error lines stay true; the runner
  delivers each response and runs the continuations until nothing is pending. A failed request rejects with the
  line that sent it. Rejected: parsing with Acornima's `AllowAwaitOutsideFunction`, which Jint 4.17 cannot execute
  as a script.
- **`postman.setNextRequest(name)` (#218)**, the legacy form imported collections still use, does what
  `pm.execution.setNextRequest` does. Other `postman.*` members still throw.
