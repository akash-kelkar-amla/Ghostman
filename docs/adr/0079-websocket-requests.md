# ADR 0079: WebSocket requests

Status: proposed (2026-12-09; product gaps #60)

## Context
Postman can open a WebSocket, send text or binary messages, and show the conversation. Ghostman's whole request model
is one HTTP request in, one response out (`RequestDef`, `RequestExecutor`, `ResponseResult`), so a WebSocket is a new
kind of item, not a body type. .NET has a WebSocket client in the box (`System.Net.WebSockets.ClientWebSocket`), on
every OS Ghostman runs on. Postman's v2.1 collection format has no WebSocket items (Postman keeps them outside
collections), so import / export has nothing to map.

## Options considered
- **A `Kind` on `RequestDef` (Http | WebSocket) reusing URL, headers, params, auth and variables** (chosen). The tree,
  tabs, save, sync and variables keep working with no parallel model. HTTP-only fields are ignored for WebSocket.
- A separate `WebSocketRequest` model with its own tree node: duplicates naming, ids (ADR 0029), drag and drop,
  sync and storage for little gain. Rejected.
- A third-party client (Websocket.Client and the like): reconnect helpers we do not need; `ClientWebSocket` covers
  the protocol. Rejected; no new package.

## Decision
- **Model (`Ghostman.Core.Models`):**
  - `RequestKind { Http, WebSocket }` and `RequestDef.Kind`, written only when not `Http`
    (`JsonIgnoreCondition.WhenWritingDefault`), so existing requests serialize and hash identically (sync, ADR 0067's
    invariant). `Clone` / `CopyFrom` copy it.
  - `RequestDef.WsMessages`: saved outgoing messages `{ Id, Name, Text, IsBinaryBase64 }`, null when empty. The live
    conversation is not saved.
- **Core (`Ghostman.Core.Http.WebSocketSession`):** connects with `ClientWebSocket` after the same `{{variable}}`
  resolution and auth headers as `RequestBuilder` (Basic, Bearer, API key in header or query; OAuth 2 token from the
  existing client). `Options` take the executor's cookie jar (ADR 0023 / 0077), proxy, client certificates and TLS
  setting (ADR 0076), and `Sec-WebSocket-Protocol` from a header of that name. It exposes `SendAsync(text|bytes)`,
  `CloseAsync(status, reason)` and an `IAsyncEnumerable<WsFrame(Direction, Kind, Text|Bytes, At)>` of the
  conversation, including connect, close and error lines. Incoming messages are assembled from fragments; a message
  over 16 MB is cut and marked. The connect timeout is `TimeoutSeconds`; an open socket has no timeout.
- **Scripts:** pre-request scripts run before connect (they can set variables and headers); no per-message scripts
  and no tests for now.
- **Presentation:** `WebSocketViewModel` per tab (one per feature, wired in `MainViewModel`): Connect / Disconnect,
  a message editor (Text / JSON / Binary as base64) with Send, saved messages list, and the conversation (capped at
  10,000 frames) with filter and Copy. A WebSocket tab shows Params, Headers, Auth and Settings only.
- **Desktop:** "New → WebSocket request" and a distinct tree icon; the conversation uses the virtualized list
  pattern of ADR 0061 Amendment 1. Sent / received arrows have text labels for screen readers.
- **Import / export / codegen:** Postman export skips WebSocket items and lists them in the export warnings; cURL
  codegen is disabled for them. Ghostman's own share format and sync carry them as ordinary requests.
- **Server:** no change; it stores `RequestDef` JSON it does not interpret. An older client that does not know `Kind`
  would show a WebSocket item as an HTTP GET; the field is added before the release that shows the UI, and the
  release notes say to update all devices.

## Invariants
1. HTTP requests serialize, hash and behave exactly as today.
2. Closing the tab or the app closes the socket.
3. The conversation is never written to disk unless the user exports it.

## Consequences
- No new package. Collections can mix HTTP and WebSocket items.
- Older clients mis-show WebSocket items (see Server above) — accepted.
- Tests (Core.Tests): `WebSocketSession` against an in-process Kestrel-free echo server built on `HttpListener`
  (connect, text, binary, fragments, close codes, auth header sent); `Kind` default not written. (Presentation.Tests):
  view-model state machine and frame cap. Real-window check of connect / send / close.
