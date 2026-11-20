-- ADR 0054 / Phase 4: Support kind = 'collection' in items table
alter table items drop constraint if exists items_kind_check;
alter table items add constraint items_kind_check check (kind in ('request', 'folder', 'collection', 'deleted'));
