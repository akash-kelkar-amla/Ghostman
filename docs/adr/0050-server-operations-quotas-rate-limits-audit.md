# ADR 0050: Server operations: quotas, rate limits, audit trail and zero-body logging

Status: accepted (2026-11-19; plan step 3.3)

## Context
Operating Ghostman's hosted sync service (ADR 0027, step 3.3) requires production guardrails against abuse, noisy neighbors, and accidental data exposure:

- **Quotas & Storage Caps**: Without resource limits, a malicious or malfunctioning client can exhaust server disk and memory by sending massive payloads or creating unbounded collections and requests (#68).
- **Rate Limiting**: Without rate limiting, rapid burst requests (e.g. tight retry loops, sync storms, or denial of service) can degrade performance and starve database connections for all users.
- **Audit Trail**: Security and compliance require an immutable record of sensitive operations (pushes, invitations, accepts, declines, membership removals, and collection creation/deletion) without relying on ephemeral logs.
- **Zero-Body Logging**: Sync payloads can contain sensitive user tokens, authorization headers, request bodies, and personal data. Server access and error logs must never log request or response bodies.
- **Health Checks & Observability**: Load balancers, orchestrators, and monitoring probes need a lightweight endpoint to ascertain database and service readiness without authenticating as a user.

## Decision
1. **Quotas & Storage Caps**:
   - Size caps defined in `StoreLimits` (defaults `MaxRequestBytes` 5 MB, `MaxCollectionBytes` 50 MB, `MaxStoreBytes` 1 GB, `MaxOwnerBytes` 200 MB; each configurable as `Data:<name>`).
   - Per-user count caps in `StoreLimits` (#230), refused with HTTP 400 and a message saying what to remove: `MaxOwnedCollections` 50 shared collections per owner (the personal workspace does not count), `MaxSeatsPerCollection` 50 members and open invites per collection, `MaxOpenInvitesPerAddress` 20 unanswered invites to one address across the server. Inviting an address that already has a seat is never refused.
   - Field lengths fixed in `StoreRules` (#230), HTTP 400: collection name 200 characters, invite address 254, `Idempotency-Key` 128, item id 64.
   - Request bodies (#230): 64 KB on every `/v1` (and unversioned) route, except a push, which takes `MaxCollectionBytes` + 1 MB because a first share sends the whole collection at once. Over it Kestrel answers 413 before the body is read.
   - Enforced atomically during `Push`, `Create` and `Invite`, with the same rules in both stores through `StoreRules`:
     - Individual request/folder size checked before writing (`TooLargeException` -> HTTP 413 Payload Too Large).
     - Cumulative scope bytes tracked in `scopes.bytes` and validated against `MaxCollectionBytes`.
     - Overall store bytes checked against `MaxStoreBytes`, and the bytes of every collection the scope's owner owns against `MaxOwnerBytes`, so one account cannot fill the store for everyone.
     - A push that shrinks or leaves unchanged a collection that is already over quota is allowed (repair without deadlocking).
2. **Rate Limiting (In-box ASP.NET Core)**:
   - Built on `Microsoft.AspNetCore.RateLimiting` introduced in ASP.NET Core (.NET 7+).
   - Applied to `/v1` API endpoints: fixed or sliding window rate limiter (e.g. 100 requests per minute partitioned by caller identity/bearer subject, with IP fallback for anonymous attempts).
   - Since #233 the limiter runs after authentication and before authorization, so refused tokens are throttled by IP, and a global per-IP limit (`RateLimit:IpPermitLimit`, default 600 per window) covers every route, `/health` included (ADR 0070 amendment).
   - Exceeded rate limits answer HTTP `429 Too Many Requests` with a standard `Retry-After` header indicating wait seconds.
   - Client handling: `HttpSharingClient` catches HTTP 429, parses the `Retry-After` header (handling both delta seconds and HTTP date format) into `SharingException.RetryAfter`, and exposes `SharingException.IsRateLimited` so callers can implement backoff.
3. **Append-Only Audit Trail**:
   - PostgreSQL table `audit` per ADR 0046:
     ```sql
     create table audit (
         id bigint generated always as identity primary key,
         at timestamptz not null default now(),
         user_id uuid null,
         scope_id uuid null,
         action text not null,
         detail jsonb null
     );
     ```
   - Events audited: `push` (summarizing revision, accepted count, conflict count), `create` (scope created), `delete` (scope deleted), `invite` (invited email), `accept` (invitation accepted), `decline` (invitation declined), `remove_member` (member removed or left).
   - The server database role requires only `INSERT` privileges on `audit`; no `UPDATE` or `DELETE` is permitted.
   - Retention (#230): the maintenance command `Ghostman.Server prune-audit [--days N]` (default 365), run with a role that may delete, removes rows older than N days.
4. **Zero-Body Logging & Secrets Hygiene**:
   - Structured logging (via ASP.NET Core / Microsoft.Extensions.Logging) logs route, HTTP method, status code, latency, user ID, and scope ID, but strictly omits request and response bodies.
   - Query string and URL parameters are sanitized; tokens in the `Authorization` header are never logged.
5. **Health Check Endpoint**:
   - Unauthenticated `GET /health` endpoint mapped outside authenticated groups.
   - Probes PostgreSQL connectivity (executes a trivial query `SELECT 1`) and returns HTTP 200 `healthy` (or 503 `unhealthy`).

## Options considered
- **Reverse Proxy / Gateway Rate Limiting vs In-box ASP.NET Core**: Reverse proxies (Nginx/Cloudflare) can shed load at the perimeter, but lack application-level tenant awareness (e.g., distinguishing user ID from bearer token vs IP). Using ASP.NET Core in-box rate limiting provides granular per-user partition keys while remaining self-contained across hosting models (Docker, Kubernetes, VM). A gateway can still provide coarse IP protection in front.
- **External Audit Log (e.g. SIEM / CloudWatch / Datadog) vs Database Table**: Streaming to an external SIEM is useful in enterprise deployments, but coupling audit records into the transactional database guarantees transactional integrity and allows audit entries to accompany relational mutations.
- **Client exponential backoff vs explicit Retry-After**: Hardcoding exponential backoff on the client without server coordination leads to stampeding herds or unnecessary latency. Parsing `Retry-After` provides deterministic pacing dictated by the server's limiter.

## Trade-offs
- The audit table grows until `prune-audit` runs; schedule it (e.g. monthly) next to `compact-tombstones`.
- PostgreSQL counts a collection's seats under its row lock and a user's collections under their user row lock, so those caps are exact; open invites to one address across collections are not locked, so concurrent invites can overshoot that cap by one each. The owner byte cap shares the store cap's overshoot (other collections are not locked).
- In-memory rate limiting state in ASP.NET Core is local to each server instance. When horizontal multi-instance scaling is introduced (Step 3.4), distributed rate limiting (e.g. Redis-backed partitioner) or gateway-level rate limiting may supplement it.

## How it is verified
- Unit and integration tests in `SharingHttpTests.cs`:
  - Rapid bursts trigger HTTP 429 and return `Retry-After`.
  - `HttpSharingClient` catches 429 and exposes `IsRateLimited` and `RetryAfter`.
  - `/health` responds with 200 OK.
  - Quota tests verify HTTP 413 on oversized payloads, and on a large body to a non-push route while a large push still goes through.
- Store contract tests in `SharedStoreTests.cs` (JSON store, and PostgreSQL through `PgSharedStoreTests`) cover every field length, count cap and the owner byte cap; `PgSharedStoreTests` covers `PruneAudit`.
- Database tests in `PgSharedStoreTests.cs`:
  - Verifies rows are inserted into `audit` upon collection creation, push, invite, accept, decline, member removal, and deletion.
  - Verifies audit details contain structured JSON summaries and correct user and scope IDs.
