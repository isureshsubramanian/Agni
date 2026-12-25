pragma journal_mode = wal;

pragma foreign_keys = on;

begin;

create table item (
    id integer not null primary key,
    name text not null,
    price bigint not null check (price >= 0)
);

create table agni_changes (
    at_ms bigint not null,
    command text not null,
    rows_changed bigint not null,
    changed_by text not null
);

create trigger agni_changes_keep before delete on agni_changes
begin
    select raise(abort, 'kept');
end;

create trigger agni_changes_same before update on agni_changes
begin
    select raise(abort, 'kept');
end;

insert into item (id, name, price)
values (1, 'Tea', 450), (2, 'Coffee', 650), (3, 'Cake', 300);

commit;
