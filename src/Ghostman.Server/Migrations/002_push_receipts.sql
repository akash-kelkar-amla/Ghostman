-- ADR 0046 / ADR 0049: persistent push receipts table for idempotent pushes (Step 3.2).

create table push_receipts (
    scope_id   uuid not null references scopes on delete cascade,
    key        text not null,
    result     jsonb not null,
    created_at timestamptz not null default now(),
    primary key (scope_id, key)
);
create index push_receipts_created on push_receipts (scope_id, created_at);
