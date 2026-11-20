-- ADR 0055: support kind in ('environment', 'globals') in items table
alter table items drop constraint if exists items_kind_check;
alter table items add constraint items_kind_check check (kind in ('request', 'folder', 'collection', 'environment', 'globals', 'deleted'));
