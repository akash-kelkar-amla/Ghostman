# ADR 0080: gRPC requests

Status: proposed (2026-12-09; product gaps #60)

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
