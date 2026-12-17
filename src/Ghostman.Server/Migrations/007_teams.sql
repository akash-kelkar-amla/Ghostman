-- ADR 0071, 0072, 0073, 0074: Teams, membership, invitations, collection-team shares, and custom roles.

create table if not exists teams (
    id         uuid primary key,
    name       text not null,
    created_by text not null,
    created_at timestamptz not null default clock_timestamp()
);

create table if not exists team_members (
    team_id   uuid not null references teams on delete cascade,
    user_id   uuid not null references users on delete cascade,
    user_key  text not null,
    email     text not null,
    role      text not null,
    joined_at timestamptz not null default clock_timestamp(),
    primary key (team_id, user_id)
);
create index if not exists team_members_user on team_members (user_id);

create table if not exists team_invitations (
    team_id    uuid not null references teams on delete cascade,
    email      text not null,
    invited_by text not null,
    invited_at timestamptz not null default clock_timestamp(),
    primary key (team_id, email)
);
create index if not exists team_invitations_email on team_invitations (email);

create table if not exists collection_team_shares (
    collection_id uuid not null references scopes on delete cascade,
    team_id       uuid not null references teams on delete cascade,
    role          text not null check (role in ('editor', 'viewer')),
    shared_by     text not null,
    shared_at     timestamptz not null default clock_timestamp(),
    primary key (collection_id, team_id)
);
create index if not exists collection_team_shares_team on collection_team_shares (team_id);

create table if not exists team_roles (
    team_id     uuid not null references teams on delete cascade,
    role_name   text not null,
    permissions jsonb not null default '[]'::jsonb,
    created_at  timestamptz not null default clock_timestamp(),
    primary key (team_id, role_name)
);
