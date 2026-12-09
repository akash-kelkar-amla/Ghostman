# ADR 0078: Server-Sent Events (SSE)

Status: proposed (2026-12-09; product gaps #60)

## Context
An SSE endpoint answers an ordinary HTTP request with `Content-Type: text/event-stream` and keeps the response open,
writing `event:` / `data:` / `id:` / `retry:` blocks. Ghostman reads the whole body before it shows anything
(`RequestExecutor` buffers the content), so an SSE request either times out or shows nothing until the server closes
the stream. LLM and notification APIs use SSE widely. SSE is plain HTTP, so it fits the existing request model; it
needs no new protocol stack.

## Options considered
- **Detect the stream on an ordinary HTTP request and show events live** (chosen). No new request type, no new
  model; the request is saved, shared and imported like any other.
- A separate "SSE request" type (as WebSocket will need, ADR 0079): extra model and UI for something HTTP already
  describes. Rejected.
- Leave as is and tell users to raise the timeout: they still see nothing until the stream ends. Rejected.

## Decision
- **Core (`Ghostman.Core.Http`):**
  - `RequestExecutor` sends with `HttpCompletionOption.ResponseHeadersRead`. When the response's media type is
    `text/event-stream`, it does not buffer: it returns the status and headers at once and hands the body stream to an
    `SseReader`. Every other response is read as today.
  - `SseReader` parses the stream per the WHATWG rules (lines, blank-line dispatch, `data` joining, `id`, `retry`,
    comments) into `SseEvent(Id, Event, Data, ReceivedAt)` and exposes them as `IAsyncEnumerable<SseEvent>`.
  - The timeout of ADR 0023 applies until the headers arrive; after that the stream stays open until the server
    closes it or the user presses Cancel. No automatic reconnect (the user sends again; `Last-Event-ID` can be added
    as a header).
  - `ResponseResult.Body` is filled when the stream ends with the raw text received, capped like other large bodies,
    so Save response, tests and Copy keep working.
- **Scripting:** post-response scripts run once, after the stream ends, against the full body; no per-event script
  hook for now.
- **Presentation:** `ResponseViewModel` gets `IsStreaming` and an `Events` collection (capped at 10,000, oldest
  dropped with a notice). The Body tab shows an "Events" view (time, event, data; JSON data coloured as in ADR 0010)
  while streaming; Pretty / Raw show the accumulated text. The status line shows "Streaming…" and the Send button
  becomes Cancel, as for any request in flight. New events are announced politely to screen readers in batches,
  not one per event.
- **Code generation:** cURL adds `-N` (no buffering) when the request has `Accept: text/event-stream`.

## Invariants
1. Non-SSE responses are read, timed and shown exactly as today.
2. Cancel always closes the stream and the connection.
3. Memory stays bounded however long a stream runs.

## Consequences
- No new package, model field or file format.
- The executor's read path gets a branch on content type; the browser-engine fallback (ADR 0043) does not stream and
  keeps buffering.
- Tests (Core.Tests): `SseReader` against the spec examples (multi-line data, comments, CRLF, `retry`); executor
  returns headers before the body ends using a test handler that writes slowly; cancel closes the stream.
  (Presentation.Tests): event list cap and status text.
