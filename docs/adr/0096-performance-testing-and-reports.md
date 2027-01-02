# ADR 0096: Performance testing and reports

Status: proposed (2026-12-23; `BL-40`)

## Context
Ghostman can send one request, or run a collection one request at a time (`CollectionRunner`). Neither answers "how fast is
this API under load, and where does it start to fail?". Postman does, with virtual users, load profiles and pass/fail
limits on latency, error rate and throughput. We want that for one API or several together, and a report that can be kept,
compared with an earlier run and handed to someone who does not have Ghostman.

What the code gives us, and what stands in the way:
- `ScriptedRequest.SendAsync` already applies inherited auth, scripts, variables and tests to any HTTP or GraphQL request.
- `ScriptScopes.Apply` writes a script's variables into the live lists on the caller's thread. Users running in parallel
  would overwrite each other's tokens, and the user's own environment.
- `CollectionRunner` keeps every step, response body included, until the run ends. Under load, memory would grow with
  every request.
- `ResponseResult.ElapsedMs` is in whole milliseconds, too coarse for a fast API, and a failure is only a text, so a
  timeout cannot be told from a refused connection.

## Options considered
**Who makes the load**
- **Our own engine in Core, on the existing send path** (chosen). What passes in a tab behaves the same under load: same
  auth, scripts, proxy, certificates and per-request settings.
- k6 as an external program: a mature engine, but AGPL-3.0, a separate binary per OS, and each request, script and secret
  would have to be translated into a k6 script. Rejected as the engine; exporting to k6 can come later.
- NBomber: a .NET library, but organisations need a paid licence. Rejected.
- Load from `Ghostman.Server`: stronger and closer to production, but it would let accounts aim our server at any host.
  Rejected.

**How load is described**
- **Virtual users** (chosen): N users, each sending its next request when the last one is answered. This is Postman's model
  and easy to explain. Its weakness: when the API slows down, the users wait and send less, so the results look better than
  independent visitors would experience (coordinated omission). The report states the model used.
- A fixed arrival rate (requests per second, whatever the answers do): avoids that weakness, but needs a rule for requests
  that pile up. Later phase; the recorder and the report do not depend on the model.

**How latency is kept**
- **A fixed-size histogram of our own** (chosen): 128 steps per doubling from 1 µs to about 71 minutes, so a percentile is
  at most 0.8 % off and each histogram takes about 27 KB however long the run.
- Every sample in a list: exact, but memory grows with the run. The `HdrHistogram` package: same idea, but its last release
  is from 2017 and we need only a small part of it. Both rejected.

**Where reports are kept**
- **One file per run beside `data.json`** (chosen). Inside `data.json` they would be rewritten by every autosave and copied
  into every backup. On the server they would need quotas and access rules. Both rejected.

**Charts**
- **A small Avalonia control and an SVG writer over the same points** (chosen): line and bar charts are all we need.
- A chart package (LiveCharts, ScottPlot, OxyPlot): a new Desktop dependency, and the HTML report would still need its own
  charts. Rejected.

## Decision

### The test
`PerfTest` is saved in a new list in `AppData`. The implementation takes the next free schema version (ADR 0028).

| Field | Meaning |
|---|---|
| `Items` | One or more requests as `{ CollectionId, RequestId, Weight }`. They may come from different collections; each is sent with its own collection's auth, scripts and variables. At most 100. |
| `Flow` | `Sequence`: each user goes through all items in order, as in a user journey; `setNextRequest` works. `Mix`: each user picks the next item by weight, for APIs that do not depend on each other. |
| `Stages` | `{ Seconds, Users }` steps, with the number of users changing evenly within a step. The presets Fixed, Ramp-up, Spike and Peak only fill in this list. |
| `ThinkTimeMs` | Pause of each user between two requests; default 0. |
| `DataFile` | CSV or JSON rows (`IterationDataParser`). Users take the next row in turn and start again after the last. |
| `Limits` | Pass/fail rules, for the whole test or one item: average, p90, p95, p99, error rate, requests per second. |

Starting caps are 200 users and 60 minutes. They are estimates: phase 1 measures what the engine can really drive on each
OS and sets the final values.

A test is local. It is not synced or exported in this version, because its items can span collections that not every
teammate has. An item whose request was deleted is shown as missing and blocks the run until it is removed.

### The engine (`Ghostman.Core.Performance`)
- `PerfRunner` runs one loop per virtual user. The loop body is taken out of `CollectionRunner.RunAsync` into a shared
  "run one iteration" method, so `setNextRequest`, the 500-step cap and data rows have one implementation.
- **Users are isolated.** Each has its own copy of the environment, globals and collection variables, and its own
  `RequestExecutor`, so its own cookies and connections. The jar starts as a copy of the app's, so a request that works in
  a tab works here; a login in the script then gives each user its own session. Nothing a run writes reaches the user's
  variables, cookies or history.
- Requests and variables are copied when the run starts, so editing during a run does not change it.
- **Ending:** when the time is up no new request starts, and those in flight get up to 30 s to finish. Stop, closing the
  tab and closing the app cancel at once. Requests cancelled this way are left out of the results.
- The Edge fallback (ADR 0043) is off. A bot check counts as an error and the report names it: a browser window per user
  would measure the browser.
- OAuth 2.0 tokens are not renewed during a run. An expired one usually shows up as 401s.
- gRPC requests and GraphQL subscriptions cannot be added yet; the picker shows them disabled, with the reason.

### What is measured
- `ResponseResult` gains `Elapsed` (a high-resolution `TimeSpan`) and `Failure` (`None`, `Timeout`, `Connection`, `Tls`,
  `NotSent`, `Cancelled`), set in `RequestExecutor`. `ElapsedMs` stays as it is for every other caller.
- **Latency** runs from building the request to the last byte of the answer, connection set-up included, scripts and think
  time excluded. A timed-out request counts with the time it waited; leaving it out would make a failing API look fast. A
  request that never got a connection has no latency and counts only as an error.
- **An error** is: no answer, a 4xx or 5xx status, a script error or a failed `gm.test`. Each kind is counted separately.
- For the whole test and for each item: requests, requests per second, average, minimum, p50, p90, p95, p99, maximum,
  error rate, bytes received, and counts per status code.
- `PerfRecorder` also closes one point per interval (1 s, or longer so that a run has at most 600 points) with users,
  requests per second, average, p95 and errors. Bodies are dropped as soon as the scripts have seen them.
- **Is Ghostman itself the bottleneck?** Each interval also records the process's CPU use and how late its timer fired.
  Above 80 % CPU or 100 ms late, the interval is marked and the report opens with a warning that the numbers may show this
  computer's limit and not the API's.

### The report
`PerfReport` is one JSON file, `perf-reports/<run id>.json`, in the open profile's folder, so removing an account from the
device removes its reports too. The newest 20 runs of each test are kept, plus any the user pins.

Contents, in reading order:
1. Verdict: passed or failed, with each limit, its target and the actual value. Without limits it says "No limits set".
2. Warnings: generator overloaded, stopped early, too few samples (a p99 needs at least 100 requests), bot check met.
3. Totals, then one row per API, sortable, so the slowest or most failing one is easy to find.
4. Charts over time: latency (average and p95), requests per second with users, and errors; for all APIs or one of them.
5. Latency distribution, status codes, and up to five example messages per kind of error.
6. Set-up: flow, stages, data file name, environment **name**, Ghostman version, OS, processor count, start and end.

- **Compare:** any two runs of the same test side by side, with the change per API in p95, error rate and requests per
  second. If stages, items or environment differ, that is said first. It reports differences and gives no verdict of its
  own, since two runs of an unchanged API also differ; limits are the pass/fail tool.
- **Export:** HTML (one file, charts as inline SVG, no script and nothing loaded from the network, so it can be mailed and
  printed to PDF), JSON (the report file) and CSV (one row per API, or one per interval).

### The app
- `PerfTestViewModel` and `PerfTestView` in a new `TabKind.PerfTest` with three parts: Set-up, Live and Reports.
- Opened by **Performance test...** in the menu of a collection, folder or request (which fills in the items), or from
  **+ New**. Both entries have an icon.
- The live view refreshes once a second from a snapshot, never once per request.

### Security and fair use
- **Load is sent only by the user, on purpose.** Nothing starts a test by itself: no import, sync, script or start-up.
- Before a test's first run, and whenever its hosts change, a dialog names the hosts, the number of users and the duration,
  and asks the user to confirm that they may load-test them. Hosts come from the saved URLs with variables filled in; a
  script can still change one, and the dialog says so. The report lists the hosts actually called.
- 429 answers are counted and shown on their own, never retried.
- Reports never contain bodies, header values or variable values, apart from the host names above. URLs are stored as
  typed, with `{{variables}}` unresolved, and URLs and error messages go through `TokenScanner.Redact` (ADR 0083). That
  finds known secret shapes, not every secret, so the export dialog reminds the user to look before sharing.

## Invariants
1. A run changes nothing in the user's collections, variables, cookies or history.
2. Memory depends on the number of users and APIs, not on the length of the run or the number of requests.
3. Percentiles for a whole run come from the whole-run histogram, never from averaging the intervals' percentiles.
4. A report's results are never changed after the run, and never leave the device unless the user exports them.
5. Requests, tabs and the collection runner serialize, hash and behave as before.

## Phases
1. **Engine:** the two `ResponseResult` fields, the shared iteration method, `PerfRunner`, `PerfRecorder` and the histogram.
   Ends with a measurement against a local test server that sets the caps.
2. **Set-up, live view and report**, with limits, confirmation and HTML / JSON / CSV export. The feature ships here.
3. **Compare and pin.**
4. Later, each on demand: arrival rate, running each API on its own in turn, a command line with exit codes for CI (Core
   has no UI, so it can host the engine), k6 export, sharing tests with a team, gRPC.

## Consequences
- No new package.
- The load comes from one computer and its network. This suits comparing versions, finding slow APIs and moderate load. It
  does not replace a distributed load test, and the README must say so.
- Scripts run in Jint on the same computer, so heavy scripts lower the load that can be reached. The overload warning shows
  it; removing scripts from the tested requests is the remedy.
- One executor per user means at least one connection per user and host, which is realistic but uses more sockets than the
  shared pool.
- `CollectionRunner` is refactored. Its existing tests must pass unchanged.

## How it will be verified
- `Ghostman.Core.Tests`: histogram percentiles against a sorted list, within 0.8 %; stages to users over time; weights in
  `Mix`; two users with different tokens never see each other's; the user's variables and cookies unchanged after a run;
  timeout, refused connection, 5xx and failed test each counted as their own kind; Stop and end of time leave cancelled
  requests out; a planted token in a URL, header, variable and body never appears in any of the three exports (as in
  `CanarySecretTests`); memory stays flat while the number of requests grows tenfold.
- `Ghostman.Presentation.Tests`: set-up validation, confirmation asked again when a host changes, limits to verdict,
  keeping 20 runs and the pinned ones, comparison warnings.
- `Ghostman.Desktop.Tests`: the tab, the charts drawn in every theme, and menu icons (`MenuIconTests.AllHaveIcons`).
- Real window: a server with a known delay and error rate on `127.0.0.1`; the report must show both, and the window must
  stay responsive at the user cap. When this ships, area 11 of `qa/CHARTER.md` gets the checks.
