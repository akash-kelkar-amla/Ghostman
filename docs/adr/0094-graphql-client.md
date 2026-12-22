# ADR 0094: GraphQL client

Status: accepted (2026-12-22). Extends ADR 0067 (GraphQL request body).

## Context
ADR 0067 gave Ghostman a GraphQL body type: a plain query box and a variables box. Postman's GraphQL client also loads
the schema, completes and checks the query, builds it from an explorer and runs subscriptions. This ADR adds those, and
goes further where servers do: subscriptions over SSE, `@defer` / `@stream`, file uploads and persisted queries.

## Options considered
- **What a GraphQL request is:** (a) still an HTTP request whose `BodyType` is `GraphQL`, with its own menu entry, badge
  and editor (chosen): auth, scripts, tests, saved responses, cookies, code generation, runner, sync and Postman files
  already work for it, and requests saved or imported before need no conversion. (b) A new `RequestKind` as for gRPC
  (ADR 0080): every one of those would have to be taught the new kind. Rejected.
- **Parsing:** `GraphQL-Parser` 9.5.1 (chosen; MIT, no dependencies, maintained by graphql-dotnet): syntax tree for
  queries and SDL. Our own parser: about 800 lines to own. The full `GraphQL` package: server-side execution and many
  dependencies, for its validator only. Both rejected.
- **Streams:** `ClientWebSocket` and `System.Net.ServerSentEvents` from .NET (chosen). A GraphQL client package: brings
  its own HTTP stack beside `RequestExecutor`. Rejected.

## Decision
- **Package (Core):** `GraphQL-Parser`, pinned; `PackageIsolationTests` lists it.
- **Model:** `GraphQLOperation`, `GraphQLSchemaSource` (file or URL; null = introspection), `GraphQLFiles`,
  `GraphQLPersisted`, `GraphQLTransport`, `GraphQLSubscriptionUrl`, `GraphQLConnectionParams`. All left out of the file
  while empty, so other requests serialize and hash as before. Schema version 28 (ADR 0028), empty step.
  `RequestDef.Badge` is `GQL`.
- **Connection params are a secret** (they usually hold a token): encrypted on disk (ADR 0031), never synced and not in
  the content hash (ADR 0082).
- **Core (`Ghostman.Core.GraphQL`):** `GraphQLDocuments` (tokens, operations, layout), `GraphQLSchema` (one model from
  introspection or SDL), `GraphQLSchemaLoader`, `GraphQLValidator`, `GraphQLCompletion`, `GraphQLQueryEdits`.
- **`{{variables}}`** are not GraphQL: before parsing, each is swapped for a name of the same length, so offsets fit the
  text. Comments are blanked, because the parser stretches a node over a comment that follows it.
- **Schema files** are read only when the user picked them on this machine (ADR 0084). A schema URL is fetched without
  the request's auth and headers: it may be another host.
- **Sending:** `GET` puts the query in the URL; files use the GraphQL multipart request spec; a persisted query is sent as
  its hash and again in full when the server answers `PersistedQueryNotFound`.
- **Subscriptions** go through the same send path as any request, so parent auth and scripts apply. Both WebSocket protocols
  (`graphql-transport-ws`, legacy `graphql-ws`) and SSE. The timeout covers connecting; Stop ends the stream and keeps
  what arrived. The response body is a JSON array of the messages, which post-response scripts see once, at the end.
  In the Collection Runner nobody can press Stop, so there the timeout ends the stream. Messages are shown in rounds, at
  most 20 a second, since one screen update per message froze the window. Closing a tab cancels its request, of any kind.
  A `@defer` answer cut short keeps its parts and says "Incomplete" in a tab; in a run it is an error.
- **UI:** `GraphQLViewModel` (one per tab, made through `TabHost` like the gRPC one) and `GraphQLView`; the request's texts
  stay in `RequestEditorViewModel`. Schemas are cached for the session by address or source and shared by the tabs. The
  JSON tree's list became `TreeLineList` over `ITreeLine`, which the schema explorer reuses.
- **Rest of the app:** Postman files carry `operationName` (the settings v2.1 has no place for are named in the export
  notice); a pasted cURL command becomes a GraphQL request when nothing of its body is lost; the mock server matches by
  operation name, and unnamed ones by the fields they start with (404 when none is shared);
  code generation covers GET, uploads and SSE; AI prompts get the schema types the query uses, never stored.
- ADR 0078 (SSE) and 0079 (WebSocket) are not implemented by this: they are about requests that are not GraphQL.

## Invariants
1. A request without the new fields serializes, hashes and sends as before.
2. A problem found by the validator never stops a send: the server has the last word.
3. The explorer changes only the text it adds or removes.
4. A stream keeps at most 10,000 messages, each at most 16 MB, and 64 MB in all.

## Consequences
- The badge of existing GraphQL requests changes from their method to `GQL`.
- An older Ghostman shows these requests as HTTP requests with a GraphQL body and keeps the new fields unchanged.
- The validator covers common mistakes, not the whole spec. AWS AppSync's own subscription protocol is not supported.
