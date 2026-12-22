# ADR 0081: Mock server

Status: accepted (2026-12-20; #250)

## Context
Postman can serve a collection's examples from a mock URL, so a front end can be built against an API that does not
exist yet. Ghostman already has the data: each saved request keeps saved responses (`RequestDef.SavedResponses`, ADR
0004), and the Postman importer maps a request's `response` examples to them. What is missing is something that
listens and answers with them.

## Options considered
- **A local mock, run by the desktop app on `127.0.0.1`** (chosen first). No server load, no public endpoint to abuse,
  works offline, and matches the most common use (a developer's own front end). `System.Net.HttpListener` is in the
  base library on every OS and needs no admin rights for `localhost` prefixes.
- **A hosted mock on `Ghostman.Server`** (Postman's model): a stable URL the team and CI can use. Needs a public,
  unauthenticated route per mock, per-mock quotas and abuse controls (ADR 0050), and the collection on the server.
  Deferred: a later ADR once the local mock proves the matching rules. The matcher below lives in Core so the server
  can reuse it.
- Kestrel inside the desktop app: a full ASP.NET Core dependency in Desktop for a few routes. Rejected.

## Decision
- **Core (`Ghostman.Core.Mock`):**
  - `MockMatcher` builds routes from a collection: for every request with at least one saved response, the method and
    URL path, where `{{var}}` in the host / base is dropped, `:name` path variables (ADR 0025) and `{{var}}` path
    segments match any one segment. Matching order, as in Postman: method + exact path, then method + wildcard path,
    then the best query-parameter match. Among a request's saved responses, pick the one named by the
    `x-mock-response-name` header, else the one whose status equals `x-mock-response-code`, else the first 2xx, else
    the first. No match → `404` with a JSON body listing the routes the mock knows.
  - `MockServer` wraps `HttpListener` on `http://127.0.0.1:<port>/` (port chosen by the user, default 4010; a busy
    port is reported, not retried). It replays the saved status, headers (minus hop-by-hop and
    `Content-Length`/`Transfer-Encoding`, which are recomputed) and body. Optional fixed delay per mock. Each hit is
    logged (time, method, path, matched route or 404) to an in-memory list capped at 1,000.
  - It rebuilds its routes when the collection changes, without restarting the listener.
- **Model:** `Collection.Mock { Port, DelayMs, AutoStart }`, null when never used; device-local in practice, but kept
  with the collection so the port is remembered. No secrets.
- **Presentation:** `MockServerViewModel`: Start / Stop per collection, the URL with Copy, the log, and "Create
  environment variable `{{mockUrl}}`" in the active environment. Collection context menu: "Mock collection…".
- **Desktop:** a status chip in the footer while any mock is running; stopped on app exit.
- **Security:** listens on loopback only — never `+`, `*` or a LAN address — and answers only what is already saved in
  the collection. No scripts run in the mock.

## Invariants
1. The mock is reachable only from the same machine.
2. A mock never sends a request to a real API and never runs collection scripts.
3. Collections without a mock serialize exactly as today.

## Amendment (2026-12-22, ADR 0094)
GraphQL requests share one path, so among routes that fit equally well by path the one with the same operation (name, then
query text, then variables) wins, before the query string is compared. A named operation never gets another named operation's answer,
and a request without a matching name never gets the answer of one that shares none of its first fields. A saved 1xx (a WebSocket
subscription has 101) is answered as 200, because a 1xx never ends a reply.

## Consequences
- No new package. Teams get local mocks now; a shared URL needs the hosted follow-up.
- Dynamic responses (templating with request values, Postman's `{{$randomX}}` in examples) are out of scope; the body
  is replayed as saved.
- Tests (Core.Tests): matcher ordering and header selection; path-variable wildcards; 404 listing; `MockServer`
  end-to-end on an ephemeral port with `HttpClient`. (Presentation.Tests): start / stop / busy-port states.
