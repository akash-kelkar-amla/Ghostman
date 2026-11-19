-- ADR 0046 / ADR 0053: tombstone compaction and compacted revision watermark on scopes (Step 3.6).

alter table scopes add column if not exists compacted_revision bigint not null default 0;
