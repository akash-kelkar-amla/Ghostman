-- ADR 0046: one row per sync item, document bodies in jsonb. Applied by PgSharedStore at startup.

create table users (
    id         uuid primary key,
    issuer     text not null,
    subject    text not null,
    email      text not null default '',
    created_at timestamptz not null default now(),
    unique (issuer, subject)
);

create table scopes (
    id         uuid primary key,
    kind       text not null default 'shared' check (kind in ('shared', 'personal')),
    name       text not null,
    revision   bigint not null default 0,
    bytes      bigint not null default 0,              -- sum of items.bytes, for the collection cap
    created_at timestamptz not null default clock_timestamp()
);

-- A seat: user_id null while it is an open invite to email (ADR 0033, point 9).
create table members (
    scope_id   uuid not null references scopes on delete cascade,
    email      text not null,
    role       text not null check (role in ('owner', 'editor')),
    user_id    uuid null references users,
    invited_by text null,
    added_at   timestamptz not null default clock_timestamp(),
    primary key (scope_id, email)
);
create unique index members_user on members (scope_id, user_id) where user_id is not null;

create table items (
    scope_id   uuid not null references scopes on delete cascade,
    id         text not null,
    kind       text not null check (kind in ('request', 'folder', 'deleted')),
    revision   bigint not null,
    body       jsonb null,                              -- null: a tombstone
    bytes      int not null,                            -- the item's JSON size, as the caps count it
    updated_by text null,                               -- the pusher's seat address, shown as "changed by" (#65)
    updated_at timestamptz not null default now(),
    primary key (scope_id, id)
);
create index items_changes on items (scope_id, revision);
