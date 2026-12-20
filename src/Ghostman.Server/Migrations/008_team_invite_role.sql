alter table team_invitations add column if not exists role text not null default 'member';
