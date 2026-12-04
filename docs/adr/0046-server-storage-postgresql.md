# ADR 0046: Server storage engine: PostgreSQL

Status: accepted (2026-11-18; plan step 3.1)

## Context
`Ghostman.Server` keeps every shared collection in one JSON file (`SharedStore`): the whole store lives in memory under
one lock, and every change is made on a copy, serialized whole, written to a temp file and swapped in (ADR 0020,
amendments). That suits a small self-hosted server. It does not suit the hosted public service of ADR 0027:

- every push rewrites the whole store, so write cost grows with every user, not with the change;
- the whole store must fit in memory, and there is one lock for all tenants;
- no point-in-time backup, no encryption at rest beyond the disk, no audit trail, no way to run more than one
  server process (#68).

The cloud-sync plan (`docs/plans/cloud-sync-accounts.md`, phase 3.1) proposed "a database-backed store, one row per
item" with PostgreSQL, and reserved ADR 0039 for this decision. ADR numbers have moved on since then, so this is 0046.
SQL Server and MongoDB were raised as alternatives and are compared below.

What the store has to guarantee, from ADR 0020 and the sync invariants (plan section 9):
- **Revisions per scope increase strictly and are never reused (I7).** A push applies its accepted items and moves
  the scope revision as one atomic step; each accepted item gets the next revision.
- **Optimistic concurrency per item.** A change is applied only if its base revision is still the server's; otherwise
  it comes back as a conflict carrying the server's version.
- **Membership on every read and write (I6).** A scope the caller is not a member of answers 404; owner-only actions 403.
  An invited address is pinned to the first account that claims it; with ADR 0033 the user key is `(issuer, subject)`.
- **Tombstones.** A delete leaves a row so other clients learn about it; compaction comes with plan step 3.6.
- **Size caps (#68)** per item, per scope and overall; a push that does not grow what is over a cap always goes through.
- **A refused or failed push changes nothing (I8, I13).**
- **Idempotent pushes** (plan step 3.2) and an append-only audit (step 3.3).

The data is relational metadata (users, scopes, members, revisions, audit) around document bodies (requests, folders,
later collections, environments and globals) that Core already serializes as JSON.

## Decision
1. **Engine: PostgreSQL**, managed, in one region (plan Q3). Minimum major version 16. The server talks to it
   through **Npgsql** (PostgreSQL License), the only new package, referenced by `Ghostman.Server` only. The exact
   version is pinned in the implementing PR and recorded here as an amendment. No ORM: no EF Core, no Dapper. The store
   is one class of plain SQL, as `SharedStore` is one class today.
2. **The desktop app is unaffected.** No database server ever runs on a user's machine. The local store stays
   `data.json` per profile (ADRs 0022, 0028, 0030); SQLite for it remains deferred (plan R5) and is decided on its
   own measurement, not by this ADR.
3. **Schema: one row per sync item, document bodies in `jsonb`.**

   ```sql
   users    (id uuid pk, issuer text, subject text, email text, created_at timestamptz,
             unique (issuer, subject))
   scopes   (id uuid pk, kind text check (kind in ('shared', 'personal')), name text,
             revision bigint not null default 0, bytes bigint not null default 0, created_at timestamptz)
   members  (scope_id uuid references scopes on delete cascade, email text, role text, user_id uuid null references users,
             primary key (scope_id, email))            -- user_id null until the invite is claimed (the pin)
   items    (scope_id uuid references scopes on delete cascade, id text, kind text, revision bigint not null,
             body jsonb null, bytes int not null, updated_by uuid null, updated_at timestamptz,
             primary key (scope_id, id))               -- body null = tombstone
   index items_changes on items (scope_id, revision)   -- pull: revision > since
   push_receipts (scope_id uuid, key text, result jsonb, created_at timestamptz, primary key (scope_id, key))
   audit    (id bigint generated always as identity pk, at timestamptz, user_id uuid null, scope_id uuid null,
             action text, detail jsonb)                -- insert only; the app's role has no update/delete on it
   schema_version (version int)
   ```

   Bodies are stored, never queried into: the server does not interpret request content. `jsonb` keeps fields a newer
   client wrote (I14). Content hashes are computed by clients on their own models, never on the stored text, so
   `jsonb` reordering keys changes nothing.
4. **A push is one transaction.** `select ... from scopes where id = $1 for update` takes a per-scope row lock, which
   serialises pushes to one scope and keeps revisions strict across any number of server processes. Pushes to
   different scopes run in parallel. Inside it: check membership, check every base revision, apply accepted items
   with `revision = scope.revision + n`, update `scopes.revision` and `scopes.bytes`, check the caps, write the audit
   row and the push receipt, commit. Any failure rolls back everything, which replaces the copy-and-swap of today.
   Isolation level: read committed is enough because of the row lock.
5. **A pull is one query** joining `items` with `members` on the caller, filtered by `revision > since`. Membership is
   checked by the same statement that reads the data, so there is no window between check and read.
6. **Tenancy is enforced in the store class, not by row-level security, in v1.** Every statement takes the scope id
   and the caller's user id, and invariant tests I6 run against the PostgreSQL store. Row-level security stays an
   option for defence in depth (plan step 3.3) once a second code path reads the database.
7. **Schema migrations are numbered SQL files embedded in `Ghostman.Server`**, applied at startup in one transaction
   each, recorded in `schema_version`. A server refuses to start against a schema newer than it knows. No migration
   tool or package.
8. **Two stores, one contract.** `SharedStore` (memory and JSON file) stays for local development, self-hosting and
   fast tests. With a second implementation, the `ISharedStore` interface that ADR 0020's amendment deferred is now
   justified. The PostgreSQL store is `PgSharedStore`; `Program.cs` picks it when a connection string is configured.
9. **Moving existing data:** a one-off `Ghostman.Server import <store.json>` command copies the JSON store into
   PostgreSQL in one transaction, keeping ids and revisions, and leaves the file untouched. Running it twice changes
   nothing. Members pinned by Entra object id map to `(issuer, subject)` users as ADR 0033 (step 2.2) describes.
10. **Tests.** The existing store tests and `SyncInvariantsTests` (I01 to I14) run against both stores. The PostgreSQL
    run needs a database: it uses `GHOSTMAN_TEST_PG` (a connection string) and is skipped when it is not set, so
    `dotnet test` still passes on a machine without PostgreSQL. CI, once it is back (December 2026), runs a
    `postgres` service container on Linux so the PostgreSQL run is never skipped there. Concurrency tests run parallel
    pushes to one scope and check that revisions stay strict and nothing is lost.

## Options considered
- **SQL Server.** Transactions, row locks and JSON functions would serve the workload just as well. Rejected because it
  is not open source; Express (free) caps a database at 10 GB and limits CPU and memory, and beyond that licences are
  per core. The hosted service would carry that cost and be tied to one vendor for no capability PostgreSQL lacks.
- **MongoDB.** Its strength, a flexible document schema, is the part we already handle ourselves (item schema
  versions, `DataMigrations`). The parts that matter most here are weaker: a push that touches several items and the
  scope revision needs a multi-document transaction, which needs a replica set and is not the default path;
  membership and quota checks become `$lookup` joins or duplicated data. SSPL licence, not OSI open source. Rejected.
- **SQLite on the server.** One writer per file, so one server process. Fine for self-hosting, which the JSON store
  already covers. Rejected for the hosted service.
- **Keep the JSON file.** Rewrites the whole store per push and holds everything in memory under one lock. It's what
  this ADR replaces; it stays only for development and self-hosting.
- **Marten (document store on PostgreSQL, MIT).** Gives documents and events on PostgreSQL, but brings its own
  framework, migrations and event-sourcing model for a store that needs five tables. Rejected.
- **EF Core or Dapper.** The store has about ten statements, all hand-written for locking and caps. A mapping layer
  would hide the locking that correctness depends on. Rejected.

## Trade-offs
- Running a database is now part of operating the service: backups with tested restores, point-in-time recovery,
  encryption at rest, upgrades and monitoring. These are decided in the operations ADR (plan steps 3.3 and 3.4).
- Development and full test runs need a PostgreSQL instance; without `GHOSTMAN_TEST_PG` the PostgreSQL half of the
  tests is skipped and only the CI run covers it.
- One more package in `src` (Npgsql), in the server only; the desktop app and Core gain nothing.
- Two store implementations must stay equivalent; the shared invariant tests are what keep them so.
- Pushes to one scope are serialised by the row lock. That matches today's behaviour (one global lock) and is far
  less contention; a very busy shared collection would need batching before it needs anything else.

## Delivery plan (separate PRs)
1. `ISharedStore` extracted from `SharedStore`; tests and invariants run through the interface. No behaviour change. **Done:** `ISharedStore.cs` holds the interface and the types both stores share (`User`, the store exceptions, `StoreLimits`).
2. `PgSharedStore` with the schema, migrations, push and pull transactions, caps and pinning; invariant tests green
   against both stores. **Done** (see the amendment below).
3. Import command for the JSON store; audit and push receipts land with plan steps 3.2 and 3.3. **Done** (see the
   amendment of 2026-11-30).

## Amendment (2026-11-19): delivery step 2 as built
- **Package:** Npgsql **10.0.3**, referenced by `Ghostman.Server` only.
- **Store:** `PgSharedStore`, chosen by `Program.cs` when `Data:ConnectionString` is set; otherwise `SharedStore` on
  `Data:Path` as before. It reuses `SharedStore`'s checks, size measure and messages, so both stores refuse the same
  pushes with the same words. Each call is one transaction; a push locks its scope row (`for update`); a pull reads in
  `repeatable read`, so its revision and items come from one snapshot.
- **Schema (`Migrations/001_initial.sql`) differs from point 3 in four places:** `items.updated_by` is the pusher's
  seat address as text (it is what the protocol shows, `RemoteItem.UpdatedBy`, #65), not a user id; `members` has
  `invited_by` (shown with an invite, ADR 0033 amendment) and `added_at` (member order); `items.kind` is `request`,
  `folder` or `deleted`. `push_receipts` and `audit` are not created yet: they come with their own migrations in plan
  steps 3.2 (ADR 0049) and 3.3.
- **Store cap:** counted as the sum of the collections' item bytes (the JSON store counts its whole file, so names and
  members count there too). Other collections are not locked during a push, so concurrent pushes can overshoot the
  store cap by one push each.
- **Migrations:** all pending steps run in one transaction under an advisory lock, so two servers starting together do
  not both apply them; a database whose `schema_version` is newer than the server knows is refused at startup.
- **Tests:** the store tests are an abstract contract (`SharedStoreContract`) and the sync invariants an abstract class
  (`SyncInvariants`), each run by a JSON-store class and a PostgreSQL class. The PostgreSQL classes are compiled only
  when `GHOSTMAN_TEST_PG` is set or `%LOCALAPPDATA%\Ghostman\test-pg.txt` exists (where environment variables cannot be
  set); otherwise one skipped test says how to enable them. Every PostgreSQL test runs in a schema of its own, dropped
  afterwards. New contract tests: a pulled item carries its content and pusher; 40 parallel pushes from four store
  instances on one database get revisions 1..40 with nothing lost (removing the row lock fails it).

## Amendment (2026-11-30): delivery step 3 as built
- `Ghostman.Server import <store.json>`, with `Data:ConnectionString` set. It loads the file as a `SharedStore` (so seats
  from before ADR 0033 are stamped with `Auth:Issuers:0`, as on a normal start), takes `SharedStore.Snapshot()`, the
  backup format both stores already share, and `PgSharedStore.Import` inserts it in one transaction. Collection ids,
  revisions, members (open invites included), item bodies, pushers, push receipts and tombstone ages are kept; users get
  new ids, which nothing outside the database sees.
- **"Running it twice changes nothing"** is met by refusing: `Import` only runs on a database with no users and no
  collections, and otherwise says so and exits 1. Merging into a live database is not supported (it would need id and
  revision reconciliation nobody has asked for). The file is only read. To overwrite a database on purpose, run
  `backup` on the JSON store and `restore` into PostgreSQL. A collection id that is not a GUID would get a new id
  that clients do not know, so a store holding one is refused too. On success it prints the users, collections and
  items it copied.
- Tests (`PgSharedStoreTests`): a store with members, an open invite, requests and a tombstone imports with the same
  members, list, revision and items, the next push gets the next revision, and the file is byte-identical afterwards;
  a second import is refused and changes nothing; a non-GUID collection id is refused and writes nothing.
