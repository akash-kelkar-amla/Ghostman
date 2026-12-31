# ADR 0080: gRPC requests

Status: accepted (2026-12-21, #249; proposed 2026-12-09, product gaps #60). Amended below under "Accepted with".

## Context
Postman can call gRPC services: pick a service and method from server reflection or a `.proto`, write the request
message as JSON, and see the response message, metadata and status. Ghostman has nothing for gRPC.

gRPC is HTTP/2 with Protocol Buffers, so a client needs (1) the service schema, (2) a way to turn JSON into protobuf
bytes for a message type known only at run time, and (3) HTTP/2 calls with gRPC framing and trailers. None of this
is in the .NET base library. `Google.Protobuf` has descriptors, `JsonParser` / `JsonFormatter` and the wire-format
streams, but **no dynamic message type**: JSON ↔ bytes for a type not compiled into the app must be written against
the descriptors. Core may reference only Jint today (ADR 0035), so any package here needs this ADR.

## Options considered
- **Schema:** (a) server reflection (`grpc.reflection.v1` / `v1alpha`) and (b) descriptor sets
  (`protoc --descriptor_set_out`, `.protoset`) — chosen for the first release, both load into `Google.Protobuf`
  `FileDescriptor`s with no parser of our own. (c) `.proto` text files need a parser (`protobuf-net.Reflection`, or
  shipping `protoc`); deferred to an amendment once (a) and (b) are in use, because it adds a second protobuf stack.
- **Calls:** `Grpc.Net.Client` with a byte-array `Marshaller` and `Method<byte[], byte[]>` (chosen) — official, runs on
  `SocketsHttpHandler` on every OS, handles framing, deadlines, metadata and trailers. Hand-written HTTP/2 framing on
  `HttpClient`: possible but re-implements status / trailer handling. Rejected.
- **Dynamic messages:** a small `DynamicProtoCodec` in Core that walks a `MessageDescriptor` and writes / reads with
  `CodedOutputStream` / `CodedInputStream` (scalars, enums, nested, repeated, packed, maps, oneof, well-known types
  via their JSON forms) (chosen). Pulling in a dynamic-message library adds an unmaintained or heavy dependency for
  ~500 lines. Rejected.
- **Where:** in `Ghostman.Core` under `Grpc/` (chosen; one place for request execution, no new project). A separate
  `Ghostman.Core.Grpc` project keeps Core's package list at one, but adds a project and a reference path for a single
  feature; revisit if a second protocol stack arrives.

## Decision
- **Packages (Core):** `Google.Protobuf`, `Grpc.Net.Client`, and `Grpc.Reflection` (for the reflection client stubs
  only). Versions pinned; `PackageIsolationTests` updated to allow exactly these in Core.
- **Model:** `RequestKind.Grpc` (ADR 0079's `Kind`), with null-when-empty fields `GrpcService`, `GrpcMethod`,
  `GrpcMessage` (JSON text), `GrpcSchemaSource` (`Reflection` | descriptor-set file path), and metadata reusing
  `Headers`. Saved responses keep the response JSON, metadata and status. Variables and auth (as metadata) work as for
  HTTP.
- **Core (`Ghostman.Core.Grpc`):** `GrpcSchemaLoader` (reflection or file → `FileDescriptor`s, cached per host and
  schema source until the user refreshes), `DynamicProtoCodec` (JSON ↔ bytes), `GrpcCaller` (unary, server-streaming,
  client-streaming and bidirectional calls; deadline from `TimeoutSeconds`; TLS, client certificates and proxy from
  ADR 0076; `http://` targets use HTTP/2 without TLS via `HttpVersionPolicy.RequestVersionExact`). Errors are reported
  as `StatusCode` + detail, never as exceptions to the UI.
- **Presentation:** `GrpcViewModel` per tab: URL, schema source, service / method pickers, a JSON message editor with
  "Generate example message" from the descriptor, Invoke / Cancel, and a response area with Message(s), Metadata,
  Trailers and status. Streaming calls show messages as a list like ADR 0079's conversation.
- **Import / export:** not in Postman v2.1; export skips with a warning, as for WebSocket.

## Invariants
1. HTTP and WebSocket requests are unaffected; the new packages are loaded only when a gRPC tab is used.
2. JSON ↔ protobuf conversion round-trips for every field kind listed above (tested against messages compiled from
   test `.proto` files).
3. No `.proto` file is executed or compiled at run time.

## Consequences
- Three new packages in Core (≈1.5 MB); the package policy in CLAUDE.md is updated to name them under this ADR.
- `.proto` text files are not supported in the first release; users export a descriptor set or enable reflection.
- Tests (Core.Tests): codec round-trips against generated types; reflection and descriptor-set loading against an
  in-process test server (ASP.NET Core test host in the test project only); status, deadline and metadata handling.

## Accepted with (2026-12-21, #249)
Reviewed against the code before accepting; these points refine the decision above.
- **Versions:** `Google.Protobuf` 3.37.1, `Grpc.Net.Client` 2.85.0, `Grpc.Reflection` 2.85.0. `PackageIsolationTests` now
  lists Core's packages exactly (Jint plus these three), so any other package fails the build's tests.
- **`RequestKind` lands here:** ADR 0079 (WebSocket) is not built, so this ADR adds `RequestKind { Http, Grpc }` and
  `RequestDef.Kind`, stored only when it is not `Http` (like the other null-when-empty fields), so HTTP requests save
  and hash exactly as before. ADR 0079 adds its value to the same enum.
- **Model fields:** `GrpcMethod` (full name, `package.Service/Method`), `GrpcMessage` (JSON text) and
  `GrpcDescriptorSet` (a `.protoset` path; null means server reflection) instead of a separate `GrpcService` and a
  `Reflection` marker string. Schema version 27 (ADR 0028) with an empty migration step.
- **One call path:** every method kind is invoked as a duplex call of `byte[]` messages; the wire format is the same
  for all four, so unary and server streaming are a duplex call that sends one message and completes.
- **Reflection:** `grpc.reflection.v1`, falling back to `v1alpha` when the server answers Unimplemented; both use the
  `v1alpha` message types from `Grpc.Reflection`, which are wire-identical. A dependency the server does not return is
  taken from the well-known types compiled into `Google.Protobuf`.
- **Codec limits:** nesting deeper than 64 is refused; `google.protobuf.Any` is refused with a clear message (it needs
  a type registry). Other well-known types go through `Google.Protobuf`'s own JSON parser and formatter.
- **Names:** the schema loader is `GrpcSchema` (`FromReflectionAsync`, `FromDescriptorSet`, `FindMethod`), not
  `GrpcSchemaLoader`; calls are `GrpcCaller.Start` (an open `GrpcCall` for
  messages sent over time). `GrpcCaller.InvokeAsync` (send all, collect all) was used only by tests and was removed
  2026-12-24.
- **Delivery:** PR 1 is Core only (model, schema loading, codec, caller, tests); PR 2 adds `GrpcViewModel`, the tab,
  the per-host schema cache, the example-message generator and the export warning. In PR 1 the Postman exporter
  leaves gRPC requests out.
- **PR 2 (the tab):** `GrpcViewModel` (Presentation) is created per gRPC tab through `TabHost.CreateGrpc`; the
  composition root gives it a `GrpcHost` (variable resolver, effective settings, file reader, `.protoset` picker, the
  per-host schema cache keyed `reflection:<url>` or `file:<path>`, and history). `GrpcView` replaces the HTTP editor
  while `RequestTabViewModel.IsGrpc`. Schema loading is bounded by the request timeout (30 s without one).
  `RequestDef.Badge` (not stored) shows `gRPC` in tabs, tree and history. Not done here: responses are not saved as
  examples, `.proto` text files are not read.
- **Auth (follow-up to PR 2):** `GrpcAuth.Metadata` turns the effective auth (`RequestParents.EffectiveAuth`, so
  Inherit works) into metadata for the header-shaped kinds only: Bearer and OAuth 2.0 as `authorization` (a typed
  prefix is not doubled), Basic, and an API key in a header under its lower-cased name. These replace a metadata row
  of the same name, as HTTP auth replaces an `Authorization` header, and go with reflection too. OAuth 1.0, AWS SigV4
  and Hawk sign an HTTP method, URL and body that a gRPC call does not have; Digest and NTLM need challenge round
  trips; query-string options have no query string to go in. Those are refused with a message in the Auth tab and
  at Invoke, rather than sent wrong.
- **Test server:** Kestrel on a loopback port with HTTP/2 without TLS, `Grpc.AspNetCore` and
  `Grpc.AspNetCore.Server.Reflection`, test `.proto` compiled by `Grpc.Tools`. These are packages of the test project
  only.

