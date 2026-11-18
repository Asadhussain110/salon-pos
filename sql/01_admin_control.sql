-- =====================================================================
-- 01_ADMIN_CONTROL.sql
-- Run ONCE, in YOUR central Supabase project (the "control" project).
-- It holds: salons, licenses, payments, devices, releases, templates,
-- announcements, health stats, error logs. It holds NO salon business data
-- (no bills, cash, customers, inventory).
--
-- After running:
--   1. Create your admin login in Supabase Auth (Authentication > Users).
--   2. Run the bootstrap statement at the very bottom with that user's id.
--   3. The Next.js portal logs in with that user (RLS below protects it).
--      Edge Functions (activate / heartbeat / templates) use the service_role key.
--   4. Never put the service_role key in a browser, desktop app or mobile app.
-- =====================================================================

set search_path = public, extensions;

create extension if not exists pgcrypto with schema extensions;

-- ---------------------------------------------------------------------
-- 0. Generic helpers
-- ---------------------------------------------------------------------
create or replace function public.set_updated_at()
returns trigger language plpgsql as $$
begin
  new.updated_at := now();
  return new;
end $$;

-- ---------------------------------------------------------------------
-- 1. Admin users (people who may use the admin portal)
-- ---------------------------------------------------------------------
create table public.admin_users (
  id          uuid primary key references auth.users (id) on delete cascade,
  full_name   text not null,
  role        text not null default 'support'
              check (role in ('super_admin', 'billing', 'support')),
  is_active   boolean not null default true,
  created_at  timestamptz not null default now()
);

-- true when the caller is an active admin (optionally one of the given roles)
create or replace function public.is_admin(allowed text[] default null)
returns boolean language sql stable security definer set search_path = public as $$
  select exists (
    select 1 from public.admin_users a
    where a.id = auth.uid()
      and a.is_active
      and (allowed is null or a.role = any (allowed))
  )
$$;

-- ---------------------------------------------------------------------
-- 2. Plans
-- ---------------------------------------------------------------------
create table public.plans (
  id            uuid primary key default gen_random_uuid(),
  code          text not null unique,
  name          text not null,
  monthly_fee   numeric(12,2) not null default 0 check (monthly_fee >= 0),
  max_branches  int not null default 1 check (max_branches >= 1),
  max_devices   int not null default 3 check (max_devices >= 1),
  -- feature flags sent to the app inside the license token, e.g.
  -- {"fingerprint":true,"barcode":true,"cash_drawer":true,"inventory":false,"multi_branch":false}
  features      jsonb not null default '{}'::jsonb,
  is_active     boolean not null default true,
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);
create trigger trg_plans_updated before update on public.plans
  for each row execute function public.set_updated_at();

-- ---------------------------------------------------------------------
-- 3. Salons
-- ---------------------------------------------------------------------
create table public.salons (
  id                   uuid primary key default gen_random_uuid(),
  code                 text not null unique,            -- short slug, e.g. 'glow-saddar'
  name                 text not null,                   -- legal / internal name
  display_name         text not null,                   -- name shown inside the apps (remote branding)
  logo_url             text,
  owner_name           text,
  owner_phone          text,
  owner_email          text,                            -- also the Google account used for Drive backups
  supabase_project_ref text unique,                     -- the salon's own Supabase project
  supabase_url         text,
  supabase_anon_key    text,                            -- PUBLIC key by design (RLS protects data)
  timezone             text not null default 'Asia/Karachi',
  release_channel      text not null default 'stable' check (release_channel in ('stable', 'beta')),
  status               text not null default 'onboarding'
                       check (status in ('onboarding', 'active', 'suspended', 'terminated')),
  notes                text,
  created_at           timestamptz not null default now(),
  updated_at           timestamptz not null default now()
);
create trigger trg_salons_updated before update on public.salons
  for each row execute function public.set_updated_at();

-- Secrets for each salon project. Values must be ENCRYPTED by the Next.js
-- server (e.g. AES-256-GCM with a key kept only in server env vars) BEFORE
-- they are stored here. Only super_admin can read this table.
create table public.salon_secrets (
  salon_id                    uuid primary key references public.salons (id) on delete cascade,
  service_role_key_encrypted  text,
  db_password_encrypted       text,
  updated_at                  timestamptz not null default now()
);
create trigger trg_salon_secrets_updated before update on public.salon_secrets
  for each row execute function public.set_updated_at();

-- ---------------------------------------------------------------------
-- 4. Licenses and payments
-- ---------------------------------------------------------------------
create table public.licenses (
  salon_id      uuid primary key references public.salons (id) on delete cascade,
  plan_id       uuid references public.plans (id),
  paid_until    timestamptz not null,
  grace_days    int not null default 7 check (grace_days >= 0),      -- banner only
  readonly_days int not null default 7 check (readonly_days >= 0),   -- after grace: read-only
  suspended     boolean not null default false,                       -- manual instant block
  suspend_reason text,
  max_devices   int check (max_devices >= 1),                         -- overrides plan if set
  features      jsonb not null default '{}'::jsonb,                   -- merged over plan features
  monthly_fee_override numeric(12,2) check (monthly_fee_override >= 0),
  notes         text,
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);
create trigger trg_licenses_updated before update on public.licenses
  for each row execute function public.set_updated_at();

create table public.license_payments (
  id             uuid primary key default gen_random_uuid(),
  salon_id       uuid not null references public.salons (id) on delete cascade,
  amount         numeric(12,2) not null check (amount >= 0),
  method         text not null default 'bank_transfer'
                 check (method in ('cash', 'bank_transfer', 'easypaisa', 'jazzcash', 'other')),
  reference      text,
  paid_on        date not null default current_date,
  period_from    date,
  period_to      date,
  extended_until timestamptz,          -- if set, licenses.paid_until is pushed to at least this
  recorded_by    uuid default auth.uid(),
  notes          text,
  created_at     timestamptz not null default now()
);
create index on public.license_payments (salon_id, paid_on desc);

create or replace function public.license_payment_extends()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  if new.extended_until is not null then
    update public.licenses
       set paid_until = greatest(paid_until, new.extended_until)
     where salon_id = new.salon_id;
  end if;
  return new;
end $$;
create trigger trg_license_payment_extends after insert on public.license_payments
  for each row execute function public.license_payment_extends();

-- License state machine:
-- active -> due_soon (7 days before) -> grace -> read_only -> locked ; suspended = locked now
create or replace view public.v_license_state with (security_invoker = true) as
select
  l.salon_id,
  s.code,
  s.display_name,
  l.paid_until,
  l.paid_until + make_interval(days => l.grace_days)                          as read_only_after,
  l.paid_until + make_interval(days => l.grace_days + l.readonly_days)        as lock_after,
  case
    when l.suspended or s.status in ('suspended', 'terminated') then 'locked'
    when now() <= l.paid_until - interval '7 days'                            then 'active'
    when now() <= l.paid_until                                                then 'due_soon'
    when now() <= l.paid_until + make_interval(days => l.grace_days)          then 'grace'
    when now() <= l.paid_until + make_interval(days => l.grace_days + l.readonly_days) then 'read_only'
    else 'locked'
  end                                                                         as state,
  coalesce(l.max_devices, p.max_devices, 3)                                   as max_devices,
  coalesce(p.features, '{}'::jsonb) || l.features                             as features,
  l.suspended
from public.licenses l
join public.salons s on s.id = l.salon_id
left join public.plans p on p.id = l.plan_id;

-- ---------------------------------------------------------------------
-- 5. Devices (every PC / phone running one of your apps)
-- ---------------------------------------------------------------------
-- IMPORTANT: devices.id is the SAME uuid the salon database uses as device_id
-- in its own `devices` table and stamps on every record that PC creates.
create table public.devices (
  id                 uuid primary key default gen_random_uuid(),
  salon_id           uuid not null references public.salons (id) on delete cascade,
  name               text not null,
  machine_fingerprint text not null,
  platform           text not null default 'windows'
                     check (platform in ('windows', 'android', 'ios', 'web')),
  app_version        text,
  last_seen_at       timestamptz,
  last_sync_at       timestamptz,
  pending_sync_count int not null default 0,
  clock_drift_seconds int,
  is_revoked         boolean not null default false,
  revoked_at         timestamptz,
  created_at         timestamptz not null default now(),
  unique (salon_id, machine_fingerprint)
);
create index on public.devices (salon_id);

-- ---------------------------------------------------------------------
-- 6. Activation codes (one-time codes that connect a new PC to a salon)
-- ---------------------------------------------------------------------
create table public.activation_codes (
  id              uuid primary key default gen_random_uuid(),
  salon_id        uuid not null references public.salons (id) on delete cascade,
  code_hash       text not null unique,        -- sha256 hex of the plain code
  expires_at      timestamptz not null,
  used_at         timestamptz,
  used_by_device  uuid references public.devices (id) on delete set null,
  created_by      uuid default auth.uid(),
  created_at      timestamptz not null default now()
);

-- Creates a code and returns the PLAIN code once. Only super_admin may call it.
create or replace function public.create_activation_code(p_salon uuid, p_hours int default 72)
returns text language plpgsql security definer set search_path = public, extensions as $$
declare
  v_plain text;
begin
  if not public.is_admin(array['super_admin']) then
    raise exception 'not allowed';
  end if;
  v_plain := upper(encode(gen_random_bytes(5), 'hex'));
  v_plain := substr(v_plain, 1, 5) || '-' || substr(v_plain, 6, 5);
  insert into public.activation_codes (salon_id, code_hash, expires_at)
  values (p_salon, encode(digest(v_plain, 'sha256'), 'hex'), now() + make_interval(hours => p_hours));
  return v_plain;
end $$;

-- Called by the "activate" Edge Function (service_role only).
-- Burns the code, registers the device (respecting max_devices) and returns the salon + device.
create or replace function public.redeem_activation_code(
  p_code text, p_device_name text, p_machine_fingerprint text, p_platform text default 'windows')
returns table (r_salon_id uuid, r_device_id uuid)
language plpgsql security definer set search_path = public, extensions as $$
declare
  v_code  public.activation_codes%rowtype;
  v_dev   uuid;
  v_max   int;
  v_count int;
begin
  select * into v_code from public.activation_codes
   where code_hash = encode(digest(upper(trim(p_code)), 'sha256'), 'hex')
   for update;
  if not found or v_code.used_at is not null or v_code.expires_at < now() then
    raise exception 'invalid or expired code';
  end if;

  select v.max_devices into v_max from public.v_license_state v where v.salon_id = v_code.salon_id;
  select count(*) into v_count from public.devices d
   where d.salon_id = v_code.salon_id and not d.is_revoked
     and d.machine_fingerprint <> p_machine_fingerprint;
  if v_max is not null and v_count >= v_max then
    raise exception 'device limit reached';
  end if;

  insert into public.devices (salon_id, name, machine_fingerprint, platform)
  values (v_code.salon_id, p_device_name, p_machine_fingerprint, p_platform)
  on conflict on constraint devices_salon_id_machine_fingerprint_key
    do update set name = excluded.name, is_revoked = false, revoked_at = null
  returning id into v_dev;

  update public.activation_codes set used_at = now(), used_by_device = v_dev where id = v_code.id;
  return query select v_code.salon_id, v_dev;
end $$;

-- ---------------------------------------------------------------------
-- 7. Health, errors, reminders
-- ---------------------------------------------------------------------
-- Counts only. NEVER business content.
create table public.salon_health (
  salon_id            uuid primary key references public.salons (id) on delete cascade,
  reported_at         timestamptz not null default now(),
  app_version         text,
  db_size_mb          numeric(12,2),
  error_count_24h     int not null default 0,
  pending_sync_total  int not null default 0,
  last_backup_at      timestamptz,
  last_backup_status  text
);

create table public.error_logs (
  id          bigint generated always as identity primary key,
  salon_id    uuid references public.salons (id) on delete cascade,
  device_id   uuid references public.devices (id) on delete set null,
  level       text not null default 'error' check (level in ('info', 'warning', 'error', 'fatal')),
  message     text not null,
  stack       text,
  app_version text,
  created_at  timestamptz not null default now()
);
create index on public.error_logs (salon_id, created_at desc);

create or replace function public.purge_old_error_logs(p_days int default 60)
returns int language plpgsql security definer set search_path = public as $$
declare n int;
begin
  if not public.is_admin(array['super_admin']) and auth.uid() is not null then
    raise exception 'not allowed';
  end if;
  delete from public.error_logs where created_at < now() - make_interval(days => p_days);
  get diagnostics n = row_count;
  return n;
end $$;

create table public.reminders_log (
  id        uuid primary key default gen_random_uuid(),
  salon_id  uuid not null references public.salons (id) on delete cascade,
  kind      text not null default 'payment_due'
            check (kind in ('payment_due', 'payment_overdue', 'custom')),
  channel   text not null default 'whatsapp' check (channel in ('whatsapp', 'email', 'call', 'sms')),
  message   text,
  sent_at   timestamptz not null default now(),
  sent_by   uuid default auth.uid()
);
create index on public.reminders_log (salon_id, sent_at desc);

-- ---------------------------------------------------------------------
-- 8. App releases (desktop / mobile updates)
-- ---------------------------------------------------------------------
create table public.app_releases (
  id               uuid primary key default gen_random_uuid(),
  platform         text not null check (platform in ('windows', 'android', 'ios', 'web')),
  version          text not null,
  channel          text not null default 'stable' check (channel in ('stable', 'beta')),
  min_required     boolean not null default false,     -- true = older versions must update
  release_notes    text,
  download_url     text,
  sha256           text,
  signature        text,
  rollout_percent  int not null default 100 check (rollout_percent between 0 and 100),
  is_active        boolean not null default true,
  published_at     timestamptz not null default now(),
  created_by       uuid default auth.uid(),
  unique (platform, version, channel)
);

-- ---------------------------------------------------------------------
-- 9. Service / package templates (you publish; salons pull and copy)
-- ---------------------------------------------------------------------
create table public.service_templates (
  id               uuid primary key default gen_random_uuid(),
  category         text not null,
  name             text not null,
  default_price    numeric(12,2) not null default 0 check (default_price >= 0),
  duration_minutes int check (duration_minutes > 0),
  sort_order       int not null default 0,
  is_active        boolean not null default true,
  created_at       timestamptz not null default now(),
  updated_at       timestamptz not null default now(),
  unique (category, name)
);
create trigger trg_service_templates_updated before update on public.service_templates
  for each row execute function public.set_updated_at();

create table public.package_templates (
  id           uuid primary key default gen_random_uuid(),
  name         text not null unique,
  description  text,
  price        numeric(12,2) not null default 0 check (price >= 0),
  -- [{"service_template_id":"<uuid>","quantity":1}, ...]
  items        jsonb not null default '[]'::jsonb,
  is_active    boolean not null default true,
  created_at   timestamptz not null default now(),
  updated_at   timestamptz not null default now()
);
create trigger trg_package_templates_updated before update on public.package_templates
  for each row execute function public.set_updated_at();

-- Which template was pushed to which salon, and when
create table public.template_pushes (
  id            uuid primary key default gen_random_uuid(),
  salon_id      uuid not null references public.salons (id) on delete cascade,
  template_type text not null check (template_type in ('service', 'package')),
  template_id   uuid not null,
  pushed_at     timestamptz not null default now(),
  pushed_by     uuid default auth.uid()
);
create index on public.template_pushes (salon_id, pushed_at desc);

-- ---------------------------------------------------------------------
-- 10. Announcements
-- ---------------------------------------------------------------------
create table public.announcements (
  id               uuid primary key default gen_random_uuid(),
  title            text not null,
  body             text not null,
  target_salon_id  uuid references public.salons (id) on delete cascade,  -- null = all salons
  starts_at        timestamptz not null default now(),
  ends_at          timestamptz,
  is_active        boolean not null default true,
  created_by       uuid default auth.uid(),
  created_at       timestamptz not null default now()
);

-- ---------------------------------------------------------------------
-- 11. Support access (salon owner grants you time-limited access)
-- ---------------------------------------------------------------------
create table public.support_grants (
  id          uuid primary key default gen_random_uuid(),
  salon_id    uuid not null references public.salons (id) on delete cascade,
  reason      text,
  granted_via text,                                   -- e.g. 'owner phone call', 'in-app button'
  granted_at  timestamptz not null default now(),
  expires_at  timestamptz not null,
  revoked_at  timestamptz,
  created_by  uuid default auth.uid()
);

create table public.support_access_log (
  id          bigint generated always as identity primary key,
  salon_id    uuid not null references public.salons (id) on delete cascade,
  admin_id    uuid default auth.uid(),
  action      text not null,
  detail      text,
  accessed_at timestamptz not null default now()
);

create or replace function public.has_support_grant(p_salon uuid)
returns boolean language sql stable security definer set search_path = public as $$
  select exists (
    select 1 from public.support_grants g
    where g.salon_id = p_salon and g.revoked_at is null and g.expires_at > now()
  )
$$;

-- ---------------------------------------------------------------------
-- 12. Admin audit log
-- ---------------------------------------------------------------------
create table public.admin_audit_log (
  id         bigint generated always as identity primary key,
  at         timestamptz not null default now(),
  admin_id   uuid default auth.uid(),
  action     text not null,
  entity     text not null,
  entity_id  text,
  detail     jsonb
);

create or replace function public.audit_admin()
returns trigger language plpgsql security definer set search_path = public as $$
declare
  j jsonb := to_jsonb(coalesce(new, old));
begin
  insert into public.admin_audit_log (action, entity, entity_id, detail)
  values (tg_op, tg_table_name, coalesce(j ->> 'id', j ->> 'salon_id'),
          jsonb_build_object('old', case when tg_op <> 'INSERT' then to_jsonb(old) - 'service_role_key_encrypted' - 'db_password_encrypted' end,
                             'new', case when tg_op <> 'DELETE' then to_jsonb(new) - 'service_role_key_encrypted' - 'db_password_encrypted' end));
  return coalesce(new, old);
end $$;

create trigger trg_audit_salons           after insert or update or delete on public.salons           for each row execute function public.audit_admin();
create trigger trg_audit_licenses         after insert or update or delete on public.licenses         for each row execute function public.audit_admin();
create trigger trg_audit_license_payments after insert or update or delete on public.license_payments for each row execute function public.audit_admin();
create trigger trg_audit_plans            after insert or update or delete on public.plans            for each row execute function public.audit_admin();
create trigger trg_audit_admin_users      after insert or update or delete on public.admin_users      for each row execute function public.audit_admin();
create trigger trg_audit_app_releases     after insert or update or delete on public.app_releases     for each row execute function public.audit_admin();
create trigger trg_audit_support_grants   after insert or update or delete on public.support_grants   for each row execute function public.audit_admin();
create trigger trg_audit_devices_revoke   after update of is_revoked on public.devices                for each row execute function public.audit_admin();

-- ---------------------------------------------------------------------
-- 13. Row Level Security
--     Salon apps NEVER query this database directly: they call Edge Functions
--     (service_role). So only logged-in admins get any policy.
-- ---------------------------------------------------------------------
do $$
declare t text;
begin
  foreach t in array array[
    'admin_users','plans','salons','salon_secrets','licenses','license_payments','devices',
    'activation_codes','salon_health','error_logs','reminders_log','app_releases',
    'service_templates','package_templates','template_pushes','announcements',
    'support_grants','support_access_log','admin_audit_log'
  ] loop
    execute format('alter table public.%I enable row level security', t);
  end loop;
end $$;

-- admin_users: everyone active can read; only super_admin writes
create policy admin_users_select on public.admin_users for select to authenticated using (public.is_admin());
create policy admin_users_write  on public.admin_users for all    to authenticated
  using (public.is_admin(array['super_admin'])) with check (public.is_admin(array['super_admin']));

-- secrets: super_admin only
create policy salon_secrets_all on public.salon_secrets for all to authenticated
  using (public.is_admin(array['super_admin'])) with check (public.is_admin(array['super_admin']));

-- read-for-all-admins + write for super_admin
do $$
declare t text;
begin
  foreach t in array array['salons','devices','salon_health','error_logs','app_releases',
                           'service_templates','package_templates','template_pushes','announcements',
                           'support_grants'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.is_admin())',
                   t || '_select', t);
    execute format('create policy %I on public.%I for all to authenticated
                    using (public.is_admin(array[''super_admin'']))
                    with check (public.is_admin(array[''super_admin'']))', t || '_write', t);
  end loop;
end $$;

-- billing-related: super_admin + billing write
do $$
declare t text;
begin
  foreach t in array array['plans','licenses','license_payments','activation_codes'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.is_admin())',
                   t || '_select', t);
    execute format('create policy %I on public.%I for all to authenticated
                    using (public.is_admin(array[''super_admin'',''billing'']))
                    with check (public.is_admin(array[''super_admin'',''billing'']))', t || '_write', t);
  end loop;
end $$;

-- reminders: anyone active may log one; super_admin/billing manage
create policy reminders_select on public.reminders_log for select to authenticated using (public.is_admin());
create policy reminders_insert on public.reminders_log for insert to authenticated with check (public.is_admin());
create policy reminders_manage on public.reminders_log for update to authenticated
  using (public.is_admin(array['super_admin','billing'])) with check (public.is_admin(array['super_admin','billing']));

-- support access log: any active admin can write their own entries, super_admin reads all
create policy support_access_select on public.support_access_log for select to authenticated
  using (public.is_admin(array['super_admin']));
create policy support_access_insert on public.support_access_log for insert to authenticated
  with check (public.is_admin() and admin_id = auth.uid());

-- audit log: super_admin read only; written only by triggers
create policy admin_audit_select on public.admin_audit_log for select to authenticated
  using (public.is_admin(array['super_admin']));

-- append-only tables: nobody updates or deletes through the API
revoke update, delete on public.admin_audit_log, public.support_access_log from authenticated, anon;
revoke all on all tables in schema public from anon;

-- Functions: lock down execution
revoke execute on all functions in schema public from public, anon;
grant  execute on function public.is_admin(text[])                     to authenticated, service_role;
grant  execute on function public.create_activation_code(uuid, int)    to authenticated, service_role;
grant  execute on function public.has_support_grant(uuid)              to authenticated, service_role;
grant  execute on function public.purge_old_error_logs(int)            to service_role;
revoke execute on function public.redeem_activation_code(text, text, text, text) from authenticated;
grant  execute on function public.redeem_activation_code(text, text, text, text) to service_role;

-- ---------------------------------------------------------------------
-- 14. Starter data
-- ---------------------------------------------------------------------
insert into public.plans (code, name, monthly_fee, max_branches, max_devices, features) values
  ('basic',    'Basic',    0, 1, 2, '{"fingerprint":false,"barcode":true,"cash_drawer":true,"inventory":false,"multi_branch":false}'),
  ('standard', 'Standard', 0, 2, 4, '{"fingerprint":false,"barcode":true,"cash_drawer":true,"inventory":false,"multi_branch":true}'),
  ('pro',      'Pro',      0, 5, 10,'{"fingerprint":true,"barcode":true,"cash_drawer":true,"inventory":true,"multi_branch":true}')
on conflict (code) do nothing;

-- ---------------------------------------------------------------------
-- 15. BOOTSTRAP YOUR FIRST ADMIN (run after creating your Auth user)
--     Replace the uuid and name, then run this ONE statement:
-- ---------------------------------------------------------------------
-- insert into public.admin_users (id, full_name, role)
-- values ('00000000-0000-0000-0000-000000000000', 'Asad', 'super_admin');
