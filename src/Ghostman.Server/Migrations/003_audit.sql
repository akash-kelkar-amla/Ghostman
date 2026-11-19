-- ADR 0046: append-only audit table (Step 3.3).

create table audit (
    id         bigint generated always as identity primary key,
    at         timestamptz not null default now(),
    user_id    uuid null,
    scope_id   uuid null,
    action     text not null,
    detail     jsonb null
);
create index audit_scope on audit (scope_id, at);
create index audit_user on audit (user_id, at);
