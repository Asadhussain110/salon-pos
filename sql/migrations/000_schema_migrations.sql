-- K12 / ADM-15: additive, idempotent and forward-only. Apply to central and salon.
create table if not exists public.schema_migrations (
  version    text primary key,
  applied_at timestamptz not null default now()
);
insert into public.schema_migrations(version)
values ('000_schema_migrations')
on conflict (version) do nothing;
alter table public.schema_migrations enable row level security;
revoke all on public.schema_migrations from anon, authenticated;
revoke update, delete on public.schema_migrations from service_role;
grant select, insert on public.schema_migrations to service_role;
