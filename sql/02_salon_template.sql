-- =====================================================================
-- 02_SALON_TEMPLATE.sql
-- Run ONCE per salon, in a NEW EMPTY Supabase project (SQL Editor > paste > Run).
-- Copy this exact file for every new salon. Nothing in it is salon-specific.
--
-- DESIGN NOTES
--  * One Supabase project = one salon. Branches live inside it (branch_id).
--  * Every transaction row stores: device_id (the PC that logged it),
--    created_by (staff member), created_at (device date+time of the event) and
--    synced_at (server arrival time). Rows use client-generated UUIDs so the
--    offline outbox can retry safely (insert with the same id = no duplicates).
--  * Money tables are APPEND-ONLY. Mistakes are fixed with void/reversal rows.
--  * A double-entry ledger is filled automatically by triggers, so the
--    balance sheet, income statement and cash flow always agree with the bills.
--  * Till "sessions" replace calendar days (salons have no fixed hours).
--    A record belongs to the session whose open..close window contains its
--    created_at, so records synced late from another PC still land correctly.
--  * Staff are identified internally by uuid. CNIC is stored once, unique, in
--    staff_private (manager/owner only) so it is not copied into other tables.
--  * Customer primary identity = phone (unique per salon).
--  * Salon lock / read-only / license dates live in app_state. Users can read it
--    but only YOUR service_role key (admin portal / Edge Function) can change it.
--
-- AFTER RUNNING (per salon):
--  1. Create the owner in Supabase Auth, then run the bootstrap_owner(...) call at the bottom.
--  2. Admin portal (service_role) sets app_state: names, features, license dates.
--  3. Disable "Allow new users to sign up" in Auth settings (staff are created by
--     your Edge Function using the service_role key, never by public sign-up).
-- =====================================================================

set search_path = public, extensions;

create extension if not exists pgcrypto   with schema extensions;
create extension if not exists btree_gist with schema extensions;

-- ---------------------------------------------------------------------
-- 0. Generic trigger helpers
-- ---------------------------------------------------------------------
create or replace function public.set_updated_at()
returns trigger language plpgsql as $$
begin
  new.updated_at := now();
  return new;
end $$;

-- ---------------------------------------------------------------------
-- 1. Identity helpers (plpgsql so they can be created before the tables)
-- ---------------------------------------------------------------------
create or replace function public.my_staff_id()
returns uuid language plpgsql stable security definer set search_path = public as $$
declare v uuid;
begin
  select id into v from public.staff where auth_user_id = auth.uid() and is_active limit 1;
  return v;
end $$;

create or replace function public.app_role()
returns text language plpgsql stable security definer set search_path = public as $$
declare v text;
begin
  select role into v from public.staff where auth_user_id = auth.uid() and is_active limit 1;
  return v;
end $$;

create or replace function public.is_staff()
returns boolean language plpgsql stable security definer set search_path = public as $$
begin return public.app_role() is not null; end $$;

create or replace function public.is_mgr()
returns boolean language plpgsql stable security definer set search_path = public as $$
begin return coalesce(public.app_role() in ('owner', 'manager'), false); end $$;

create or replace function public.is_owner()
returns boolean language plpgsql stable security definer set search_path = public as $$
begin return coalesce(public.app_role() = 'owner', false); end $$;

create or replace function public.can_access_branch(b uuid)
returns boolean language plpgsql stable security definer set search_path = public as $$
declare r text := public.app_role();
begin
  if r is null or b is null then return false; end if;
  if r = 'owner' then return true; end if;
  return exists (select 1 from public.staff_branches sb
                 where sb.staff_id = public.my_staff_id() and sb.branch_id = b);
end $$;

-- Lock / read-only come from app_state (set by YOU) and also trigger by date
-- on their own, so a salon that stops paying locks itself even if offline.
create or replace function public.can_read()
returns boolean language plpgsql stable security definer set search_path = public as $$
declare v_locked boolean; v_lock_after timestamptz;
begin
  select is_locked, lock_after into v_locked, v_lock_after from public.app_state where id = 1;
  if not found then return true; end if;
  return not (v_locked or (v_lock_after is not null and now() >= v_lock_after));
end $$;

create or replace function public.can_write()
returns boolean language plpgsql stable security definer set search_path = public as $$
declare v_locked boolean; v_ro boolean; v_lock_after timestamptz; v_ro_after timestamptz;
begin
  select is_locked, is_read_only, lock_after, read_only_after
    into v_locked, v_ro, v_lock_after, v_ro_after from public.app_state where id = 1;
  if not found then return true; end if;
  return not (v_locked or v_ro
              or (v_lock_after is not null and now() >= v_lock_after)
              or (v_ro_after is not null and now() >= v_ro_after));
end $$;

-- ---------------------------------------------------------------------
-- 2. Branches, staff, devices, settings
-- ---------------------------------------------------------------------
create table public.branches (
  id          uuid primary key default gen_random_uuid(),
  name        text not null unique,
  address     text,
  phone       text,
  is_active   boolean not null default true,
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now()
);
create trigger trg_branches_updated before update on public.branches
  for each row execute function public.set_updated_at();

create table public.staff (
  id            uuid primary key default gen_random_uuid(),
  auth_user_id  uuid unique references auth.users (id) on delete set null,
  full_name     text not null,
  role          text not null check (role in ('owner', 'manager', 'helper')),
  designation   text,
  phone         text,
  joined_on     date not null default current_date,
  left_on       date,
  is_active     boolean not null default true,
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);
create trigger trg_staff_updated before update on public.staff
  for each row execute function public.set_updated_at();

-- Which branches a manager/helper may work in (owner automatically sees all)
create table public.staff_branches (
  staff_id   uuid not null references public.staff (id) on delete cascade,
  branch_id  uuid not null references public.branches (id) on delete cascade,
  primary key (staff_id, branch_id)
);

-- Sensitive identity data: manager/owner only
create table public.staff_private (
  staff_id            uuid primary key references public.staff (id) on delete cascade,
  cnic                text not null unique check (cnic ~ '^[0-9]{13}$'),   -- digits only, no dashes
  pin_hash            text,                                                -- bcrypt, for PIN attendance
  pin_failed_count    int not null default 0,
  pin_locked_until    timestamptz,
  address             text,
  emergency_contact   text,
  updated_at          timestamptz not null default now()
);
create trigger trg_staff_private_updated before update on public.staff_private
  for each row execute function public.set_updated_at();

-- Salary: owner only
create table public.staff_pay (
  staff_id        uuid primary key references public.staff (id) on delete cascade,
  monthly_salary  numeric(12,2) not null default 0 check (monthly_salary >= 0),
  updated_at      timestamptz not null default now()
);
create trigger trg_staff_pay_updated before update on public.staff_pay
  for each row execute function public.set_updated_at();

-- Each PC / phone that logs data. device_id is stamped on every record.
-- Use the SAME uuid your admin portal issued at activation.
create table public.devices (
  id               uuid primary key,
  branch_id        uuid not null references public.branches (id),
  name             text not null,                       -- e.g. "Front desk PC"
  bill_prefix      text not null unique check (bill_prefix ~ '^[A-Z0-9]{1,6}$'),
  platform         text not null default 'windows' check (platform in ('windows', 'android', 'ios')),
  is_main_till_pc  boolean not null default false,      -- the PC that opens/closes the till
  is_revoked       boolean not null default false,
  created_at       timestamptz not null default now(),
  updated_at       timestamptz not null default now()
);
create unique index devices_one_main_till_per_branch
  on public.devices (branch_id) where is_main_till_pc and not is_revoked;
create trigger trg_devices_updated before update on public.devices
  for each row execute function public.set_updated_at();

-- Shown on the till-close screen ("PC2: 3 records not synced")
create table public.device_sync_status (
  device_id           uuid primary key references public.devices (id) on delete cascade,
  pending_sync_count  int not null default 0 check (pending_sync_count >= 0),
  last_sync_at        timestamptz,
  clock_drift_seconds int,
  app_version         text,
  updated_at          timestamptz not null default now()
);
create trigger trg_device_sync_status_updated before update on public.device_sync_status
  for each row execute function public.set_updated_at();

-- Controlled by YOU (service_role only). Single row.
create table public.app_state (
  id                  smallint primary key default 1 check (id = 1),
  salon_name          text not null default 'My Salon',
  app_display_name    text not null default 'Salon POS',    -- name shown in the apps
  logo_url            text,
  currency            text not null default 'PKR',
  timezone            text not null default 'Asia/Karachi',
  features            jsonb not null default
    '{"fingerprint":false,"barcode":true,"cash_drawer":true,"thermal_printer":true,"inventory":false,"multi_branch":false}'::jsonb,
  fingerprint_enabled boolean not null default false,       -- admin allows fingerprint attendance
  is_locked           boolean not null default false,       -- instant manual lock
  is_read_only        boolean not null default false,       -- instant manual read-only
  read_only_after     timestamptz,                          -- automatic read-only date
  lock_after          timestamptz,                          -- automatic lock date
  lock_message        text,
  license_paid_until  timestamptz,
  updated_at          timestamptz not null default now()
);
create trigger trg_app_state_updated before update on public.app_state
  for each row execute function public.set_updated_at();

-- Controlled by the OWNER
create table public.salon_settings (
  id                      smallint primary key default 1 check (id = 1),
  attendance_mode         text not null default 'pin' check (attendance_mode in ('pin', 'fingerprint')),
  receipt_header          text,
  receipt_footer          text default 'Thank you for visiting!',
  whatsapp_template       text not null default
    'Thank you for visiting {salon}! Bill {bill_no}: {services}. Total: PKR {total}.',
  email_enabled           boolean not null default true,
  tax_rate_pct            numeric(5,2) not null default 0 check (tax_rate_pct between 0 and 100),
  default_grace_minutes   int not null default 0 check (default_grace_minutes >= 0),
  updated_at              timestamptz not null default now()
);
create trigger trg_salon_settings_updated before update on public.salon_settings
  for each row execute function public.set_updated_at();

create or replace function public.guard_attendance_mode()
returns trigger language plpgsql as $$
begin
  if new.attendance_mode = 'fingerprint'
     and not coalesce((select fingerprint_enabled from public.app_state where id = 1), false) then
    raise exception 'fingerprint attendance is not enabled for this salon';
  end if;
  return new;
end $$;
create trigger trg_salon_settings_guard before insert or update on public.salon_settings
  for each row execute function public.guard_attendance_mode();

-- Only your service_role may change a staff member's login link
create or replace function public.guard_staff()
returns trigger language plpgsql as $$
begin
  if auth.uid() is not null and tg_op = 'UPDATE'
     and new.auth_user_id is distinct from old.auth_user_id then
    raise exception 'login link can only be changed by the system administrator';
  end if;
  if auth.uid() is not null and tg_op = 'INSERT' and new.auth_user_id is not null then
    raise exception 'login link can only be set by the system administrator';
  end if;
  return new;
end $$;
create trigger trg_staff_guard before insert or update on public.staff
  for each row execute function public.guard_staff();

-- Weekly schedule: one row per staff per weekday (0 = Sunday ... 6 = Saturday).
-- Manager/owner sets the expected arrival time; "late" is judged against it.
create table public.staff_schedule (
  staff_id           uuid not null references public.staff (id) on delete cascade,
  weekday            smallint not null check (weekday between 0 and 6),
  is_off             boolean not null default false,
  expected_arrival   time,
  expected_departure time,
  grace_minutes      int not null default 0 check (grace_minutes >= 0),
  updated_at         timestamptz not null default now(),
  primary key (staff_id, weekday)
);
create trigger trg_staff_schedule_updated before update on public.staff_schedule
  for each row execute function public.set_updated_at();

create table public.staff_leaves (
  id          uuid primary key default gen_random_uuid(),
  staff_id    uuid not null references public.staff (id) on delete cascade,
  leave_date  date not null,
  kind        text not null default 'leave' check (kind in ('leave', 'sick', 'holiday', 'other')),
  note        text,
  created_by  uuid default public.my_staff_id() references public.staff (id),
  created_at  timestamptz not null default now(),
  unique (staff_id, leave_date)
);

-- Fingerprint reader mapping ONLY (reader user id -> staff). Templates stay on the reader.
create table public.staff_fingerprint_enrolments (
  id               uuid primary key default gen_random_uuid(),
  staff_id         uuid not null references public.staff (id) on delete cascade,
  reader_serial    text not null,
  reader_user_id   text not null,
  is_active        boolean not null default true,
  enrolled_at      timestamptz not null default now(),
  enrolled_by      uuid default public.my_staff_id() references public.staff (id),
  unique (reader_serial, reader_user_id)
);

-- ---------------------------------------------------------------------
-- 3. Customers (phone = primary identity, unique per salon)
-- ---------------------------------------------------------------------
create table public.customers (
  id             uuid primary key default gen_random_uuid(),
  phone          text not null unique check (phone ~ '^[0-9]{10,15}$'),   -- digits only
  full_name      text not null,
  email          text,
  birthday       date,
  notes          text,
  credit_allowed boolean not null default true,                            -- owner only
  credit_limit   numeric(12,2) check (credit_limit is null or credit_limit >= 0),  -- null = no limit; owner only
  is_active      boolean not null default true,
  device_id      uuid references public.devices (id),
  created_by     uuid default public.my_staff_id() references public.staff (id),
  created_at     timestamptz not null default now(),
  updated_at     timestamptz not null default now()
);
create index on public.customers (full_name);
create index on public.customers (updated_at);
create trigger trg_customers_updated before update on public.customers
  for each row execute function public.set_updated_at();

create or replace function public.guard_customers()
returns trigger language plpgsql as $$
begin
  if auth.uid() is null then return new; end if;     -- service_role / admin tasks
  if tg_op = 'INSERT' then
    if public.app_role() <> 'owner' and (new.credit_limit is not null or new.credit_allowed = false) then
      raise exception 'only the owner can set credit rules';
    end if;
  else
    if (new.credit_limit is distinct from old.credit_limit or new.credit_allowed is distinct from old.credit_allowed)
       and public.app_role() <> 'owner' then
      raise exception 'only the owner can change credit rules';
    end if;
    if new.phone is distinct from old.phone and public.app_role() not in ('owner', 'manager') then
      raise exception 'only a manager or owner can change a customer phone number';
    end if;
  end if;
  return new;
end $$;
create trigger trg_customers_guard before insert or update on public.customers
  for each row execute function public.guard_customers();

-- ---------------------------------------------------------------------
-- 4. Services and packages (admin portal can push 'admin' rows with service_role)
-- ---------------------------------------------------------------------
create table public.service_categories (
  id          uuid primary key default gen_random_uuid(),
  name        text not null unique,
  sort_order  int not null default 0,
  is_active   boolean not null default true,
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now()
);
create trigger trg_service_categories_updated before update on public.service_categories
  for each row execute function public.set_updated_at();

create table public.services (
  id                 uuid primary key default gen_random_uuid(),
  category_id        uuid references public.service_categories (id),
  name               text not null,
  price              numeric(12,2) not null check (price >= 0),
  duration_minutes   int check (duration_minutes > 0),
  is_active          boolean not null default true,
  source             text not null default 'local' check (source in ('local', 'admin')),
  admin_template_id  uuid,
  created_at         timestamptz not null default now(),
  updated_at         timestamptz not null default now(),
  unique (category_id, name)
);
create index on public.services (updated_at);
create trigger trg_services_updated before update on public.services
  for each row execute function public.set_updated_at();

create table public.packages (
  id                 uuid primary key default gen_random_uuid(),
  name               text not null unique,
  description        text,
  price              numeric(12,2) not null check (price >= 0),
  is_active          boolean not null default true,
  source             text not null default 'local' check (source in ('local', 'admin')),
  admin_template_id  uuid,
  created_at         timestamptz not null default now(),
  updated_at         timestamptz not null default now()
);
create trigger trg_packages_updated before update on public.packages
  for each row execute function public.set_updated_at();

create table public.package_items (
  package_id  uuid not null references public.packages (id) on delete cascade,
  service_id  uuid not null references public.services (id),
  quantity    numeric(10,2) not null default 1 check (quantity > 0),
  primary key (package_id, service_id)
);

-- ---------------------------------------------------------------------
-- 5. Suppliers and products (inventory is a later feature, tables are ready)
-- ---------------------------------------------------------------------
create table public.suppliers (
  id          uuid primary key default gen_random_uuid(),
  name        text not null,
  phone       text,
  address     text,
  notes       text,
  is_active   boolean not null default true,
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now()
);
create trigger trg_suppliers_updated before update on public.suppliers
  for each row execute function public.set_updated_at();

create table public.products (
  id             uuid primary key default gen_random_uuid(),
  barcode        text unique,                         -- optional; typing a code by hand also works
  name           text not null,
  category       text,
  sale_price     numeric(12,2) not null default 0 check (sale_price >= 0),
  track_stock    boolean not null default true,
  reorder_level  numeric(12,2) not null default 0 check (reorder_level >= 0),
  is_active      boolean not null default true,
  created_at     timestamptz not null default now(),
  updated_at     timestamptz not null default now()
);
create index on public.products (name);
create index on public.products (updated_at);
create trigger trg_products_updated before update on public.products
  for each row execute function public.set_updated_at();

-- Cost price kept apart so helpers cannot see margins
create table public.product_costs (
  product_id  uuid primary key references public.products (id) on delete cascade,
  cost_price  numeric(12,2) not null default 0 check (cost_price >= 0),
  updated_at  timestamptz not null default now()
);
create trigger trg_product_costs_updated before update on public.product_costs
  for each row execute function public.set_updated_at();

-- ---------------------------------------------------------------------
-- 6. Commission rules (owner only; append-only history)
-- ---------------------------------------------------------------------
-- Most specific rule wins: staff+service > staff > service > default (both null).
-- To change a rate, INSERT a new row with a later effective_from. Rates are
-- applied on the server when a bill line arrives, using the rule that was
-- effective at the bill's time.
create table public.commission_rules (
  id              uuid primary key default gen_random_uuid(),
  staff_id        uuid references public.staff (id),
  service_id      uuid references public.services (id),
  rate_pct        numeric(5,2) not null check (rate_pct between 0 and 100),
  effective_from  timestamptz not null default now(),
  note            text,
  created_by      uuid default public.my_staff_id() references public.staff (id),
  created_at      timestamptz not null default now()
);
create index on public.commission_rules (staff_id, service_id, effective_from desc);

create or replace function public.commission_rate(p_staff uuid, p_service uuid, p_at timestamptz)
returns numeric language sql stable security definer set search_path = public as $$
  select coalesce((
    select r.rate_pct
      from public.commission_rules r
     where r.effective_from <= p_at
       and (r.staff_id is null or r.staff_id = p_staff)
       and (r.service_id is null or r.service_id = p_service)
     order by (r.staff_id is not null and r.service_id is not null) desc,
              (r.staff_id is not null) desc,
              (r.service_id is not null) desc,
              r.effective_from desc
     limit 1), 0)
$$;

-- ---------------------------------------------------------------------
-- 7. Ledger (double entry). Filled by triggers; never written by apps.
-- ---------------------------------------------------------------------
create table public.ledger_accounts (
  id          uuid primary key default gen_random_uuid(),
  code        text not null unique,
  name        text not null,
  type        text not null check (type in ('asset', 'liability', 'equity', 'revenue', 'expense')),
  is_system   boolean not null default true,
  is_active   boolean not null default true,
  created_at  timestamptz not null default now()
);

insert into public.ledger_accounts (code, name, type) values
  ('1000', 'Cash in Till',                 'asset'),
  ('1010', 'Bank / Other Non-cash',        'asset'),
  ('1020', 'Easypaisa Wallet',             'asset'),
  ('1030', 'JazzCash Wallet',              'asset'),
  ('1100', 'Accounts Receivable (Customer Dues)', 'asset'),
  ('1200', 'Inventory',                    'asset'),
  ('1300', 'Staff Advances',               'asset'),
  ('1500', 'Equipment and Upgrades',       'asset'),
  ('2000', 'Accounts Payable (Suppliers)', 'liability'),
  ('2100', 'Bills Payable (Utilities and Other)', 'liability'),
  ('2200', 'Sales Tax Payable',            'liability'),
  ('3000', 'Owner Capital',                'equity'),
  ('3100', 'Owner Drawings',               'equity'),
  ('4000', 'Service Revenue',              'revenue'),
  ('4100', 'Product Sales Revenue',        'revenue'),
  ('4900', 'Discounts Given',              'revenue'),
  ('5000', 'Cost of Goods Sold',           'expense'),
  ('5100', 'Rent',                         'expense'),
  ('5200', 'Utilities',                    'expense'),
  ('5300', 'Salaries',                     'expense'),
  ('5310', 'Commission',                   'expense'),
  ('5400', 'Food and Refreshments',        'expense'),
  ('5500', 'Repairs and Maintenance',      'expense'),
  ('5600', 'Miscellaneous',                'expense'),
  ('5700', 'Supplies and Consumables',     'expense'),
  ('5800', 'Cash Over / Short',            'expense'),
  ('5900', 'Bad Debt Written Off',         'expense');

-- ---------------------------------------------------------------------
-- 8. Till sessions
-- ---------------------------------------------------------------------
create table public.till_sessions (
  id                     uuid primary key default gen_random_uuid(),
  branch_id              uuid not null references public.branches (id),
  device_id              uuid not null references public.devices (id),
  opened_at              timestamptz not null default now(),
  opened_by              uuid default public.my_staff_id() references public.staff (id),
  opening_cash           numeric(12,2) not null check (opening_cash >= 0),   -- counted cash at opening
  opening_denominations  jsonb,                                              -- {"1000":2,"500":1,"100":5,...}
  closed_at              timestamptz,
  closed_by              uuid references public.staff (id),
  closing_cash_counted   numeric(12,2) check (closing_cash_counted >= 0),    -- cash left in drawer AFTER owner withdrawal
  closing_denominations  jsonb,
  approved_by            uuid references public.staff (id),
  approved_at            timestamptz,
  note                   text,
  created_at             timestamptz not null default now(),
  synced_at              timestamptz not null default now(),
  updated_at             timestamptz not null default now(),
  check ((closed_at is null) = (closing_cash_counted is null)),
  check (closed_at is null or closed_at > opened_at),
  -- a branch has ONE drawer: sessions may never overlap
  exclude using gist (
    branch_id with =,
    tstzrange(opened_at, coalesce(closed_at, 'infinity'::timestamptz), '[)') with &&
  )
);
create index on public.till_sessions (branch_id, opened_at desc);
create trigger trg_till_sessions_updated before update on public.till_sessions
  for each row execute function public.set_updated_at();

-- Server-computed results (clients cannot write this table)
create table public.till_session_results (
  session_id          uuid primary key references public.till_sessions (id) on delete cascade,
  opening_adjustment  numeric(12,2) not null default 0,   -- opening count minus what the ledger expected
  expected_cash       numeric(12,2),
  variance            numeric(12,2),                      -- counted - expected
  late_records_flag   boolean not null default false,     -- records from another PC arrived after close
  reconciled_at       timestamptz
);

create table public.journal_entries (
  id                 uuid primary key default gen_random_uuid(),
  branch_id          uuid not null references public.branches (id),
  occurred_at        timestamptz not null,
  source_type        text not null,
  source_id          uuid,
  memo               text,
  till_session_id    uuid references public.till_sessions (id) on delete set null,
  bill_id            uuid,
  customer_id        uuid references public.customers (id),
  supplier_id        uuid references public.suppliers (id),
  staff_id           uuid references public.staff (id),
  reverses_entry_id  uuid references public.journal_entries (id),
  device_id          uuid references public.devices (id),
  created_by         uuid references public.staff (id),
  created_at         timestamptz not null default now()
);
create index on public.journal_entries (branch_id, occurred_at);
create index on public.journal_entries (till_session_id);
create index on public.journal_entries (bill_id);
create index on public.journal_entries (customer_id);
create index on public.journal_entries (source_type, source_id);

create table public.journal_lines (
  id          bigint generated always as identity primary key,
  entry_id    uuid not null references public.journal_entries (id) on delete cascade,
  account_id  uuid not null references public.ledger_accounts (id),
  debit       numeric(14,2) not null default 0 check (debit >= 0),
  credit      numeric(14,2) not null default 0 check (credit >= 0),
  check (debit = 0 or credit = 0),
  check (debit + credit > 0)
);
create index on public.journal_lines (entry_id);
create index on public.journal_lines (account_id);

-- ---------------------------------------------------------------------
-- 9. Billing
-- ---------------------------------------------------------------------
create table public.bills (
  id               uuid primary key default gen_random_uuid(),
  bill_no          text not null unique,                 -- device prefix + local counter, e.g. D1-000123
  branch_id        uuid not null references public.branches (id),
  device_id        uuid not null references public.devices (id),     -- PC that logged it
  customer_id      uuid references public.customers (id),
  customer_name    text,                                 -- snapshots, so the bill never changes
  customer_phone   text,
  subtotal         numeric(12,2) not null check (subtotal >= 0),     -- sum of line totals (after line discounts)
  discount_type    text not null default 'none' check (discount_type in ('none', 'percent', 'amount')),
  discount_value   numeric(12,2) not null default 0 check (discount_value >= 0),
  discount_amount  numeric(12,2) not null default 0 check (discount_amount >= 0),   -- whole-bill discount in rupees
  tax_amount       numeric(12,2) not null default 0 check (tax_amount >= 0),
  total            numeric(12,2) not null check (total >= 0),
  status           text not null default 'completed' check (status in ('completed', 'void')),
  voided_at        timestamptz,
  voided_by        uuid references public.staff (id),
  void_reason      text,
  note             text,
  created_at       timestamptz not null default now(),   -- device date+time of checkout
  created_by       uuid default public.my_staff_id() references public.staff (id),
  synced_at        timestamptz not null default now(),
  check (discount_type <> 'none' or (discount_value = 0 and discount_amount = 0)),
  check (discount_type <> 'percent' or discount_value <= 100),
  check (discount_amount <= subtotal),
  check (total = round(subtotal - discount_amount + tax_amount, 2)),
  check (status = 'completed' or void_reason is not null)
);
create index on public.bills (branch_id, created_at desc);
create index on public.bills (customer_id, created_at desc);
create index on public.bills (created_at);
create index on public.bills (total);
create index on public.bills (synced_at);

create table public.bill_items (
  id                    uuid primary key default gen_random_uuid(),
  bill_id               uuid not null references public.bills (id),
  branch_id             uuid not null references public.branches (id),   -- filled from the bill
  device_id             uuid not null references public.devices (id),
  item_type             text not null check (item_type in ('service', 'product', 'custom')),
  service_id            uuid references public.services (id),
  product_id            uuid references public.products (id),
  package_id            uuid references public.packages (id),           -- set when the line came from a package
  description           text not null,                                  -- name snapshot
  quantity              numeric(10,2) not null default 1 check (quantity > 0),
  unit_price            numeric(12,2) not null check (unit_price >= 0),
  discount_type         text not null default 'none' check (discount_type in ('none', 'percent', 'amount')),
  discount_value        numeric(12,2) not null default 0 check (discount_value >= 0),
  discount_amount       numeric(12,2) not null default 0 check (discount_amount >= 0),
  line_total            numeric(12,2) not null check (line_total >= 0),
  staff_id              uuid references public.staff (id),               -- helper who did the service
  unit_cost             numeric(12,2) not null default 0,                -- server-set for products
  commission_rate_pct   numeric(5,2) not null default 0,                 -- server-set
  commission_amount     numeric(12,2) not null default 0,                -- server-set
  created_at            timestamptz not null default now(),
  created_by            uuid default public.my_staff_id() references public.staff (id),
  synced_at             timestamptz not null default now(),
  check ((item_type = 'service' and service_id is not null)
      or (item_type = 'product' and product_id is not null)
      or (item_type = 'custom')),
  check (discount_type <> 'none' or (discount_value = 0 and discount_amount = 0)),
  check (discount_type <> 'percent' or discount_value <= 100),
  check (line_total = round(quantity * unit_price - discount_amount, 2))
);
create index on public.bill_items (bill_id);
create index on public.bill_items (staff_id, created_at);
create index on public.bill_items (service_id, created_at);
create index on public.bill_items (branch_id, created_at);

create table public.bill_payments (
  id          uuid primary key default gen_random_uuid(),
  bill_id     uuid not null references public.bills (id),
  branch_id   uuid not null references public.branches (id),            -- filled from the bill
  device_id   uuid not null references public.devices (id),
  method      text not null check (method in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other', 'credit')),
  amount      numeric(12,2) not null check (amount > 0),
  reference   text,                                                       -- txn id, info only
  created_at  timestamptz not null default now(),
  created_by  uuid default public.my_staff_id() references public.staff (id),
  synced_at   timestamptz not null default now()
);
create index on public.bill_payments (bill_id);
create index on public.bill_payments (branch_id, created_at);

-- Customer pays old dues later
create table public.receivable_payments (
  id          uuid primary key default gen_random_uuid(),
  customer_id uuid not null references public.customers (id),
  bill_id     uuid references public.bills (id),                          -- optional: which bill it settles
  branch_id   uuid not null references public.branches (id),
  device_id   uuid not null references public.devices (id),
  method      text not null check (method in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other')),
  amount      numeric(12,2) not null check (amount > 0),
  reference   text,
  note        text,
  created_at  timestamptz not null default now(),
  created_by  uuid default public.my_staff_id() references public.staff (id),
  synced_at   timestamptz not null default now()
);
create index on public.receivable_payments (customer_id, created_at);

create table public.receivable_writeoffs (
  id          uuid primary key default gen_random_uuid(),
  customer_id uuid not null references public.customers (id),
  bill_id     uuid references public.bills (id),
  branch_id   uuid not null references public.branches (id),
  device_id   uuid references public.devices (id),
  amount      numeric(12,2) not null check (amount > 0),
  reason      text not null,
  created_at  timestamptz not null default now(),
  created_by  uuid default public.my_staff_id() references public.staff (id),
  synced_at   timestamptz not null default now()
);

-- Log of every bill sent to a customer (the wa.me link is opened by the helper)
create table public.bill_shares (
  id          uuid primary key default gen_random_uuid(),
  bill_id     uuid not null references public.bills (id),
  branch_id   uuid not null references public.branches (id),
  device_id   uuid not null references public.devices (id),
  channel     text not null check (channel in ('whatsapp', 'email', 'print')),
  to_address  text,
  created_at  timestamptz not null default now(),
  created_by  uuid default public.my_staff_id() references public.staff (id),
  synced_at   timestamptz not null default now()
);
create index on public.bill_shares (bill_id);

-- ---------------------------------------------------------------------
-- 10. Cash movements, expenses, payables, purchases, payroll
-- ---------------------------------------------------------------------
-- Owner adds small change to the till / takes cash out. Any time of day.
create table public.till_entries (
  id             uuid primary key default gen_random_uuid(),
  branch_id      uuid not null references public.branches (id),
  device_id      uuid not null references public.devices (id),
  kind           text not null check (kind in ('owner_cash_in', 'owner_withdrawal')),
  amount         numeric(12,2) not null check (amount > 0),
  denominations  jsonb,
  note           text,
  created_at     timestamptz not null default now(),
  created_by     uuid default public.my_staff_id() references public.staff (id),
  synced_at      timestamptz not null default now()
);
create index on public.till_entries (branch_id, created_at);

-- Rent, utilities, food, repairs, misc, and any helper cash payout.
create table public.expenses (
  id              uuid primary key default gen_random_uuid(),
  branch_id       uuid not null references public.branches (id),
  device_id       uuid not null references public.devices (id),
  account_code    text not null references public.ledger_accounts (code),
  description     text not null,
  amount          numeric(12,2) not null check (amount > 0),
  payment_status  text not null default 'paid' check (payment_status in ('paid', 'unpaid')),
  paid_via        text check (paid_via in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other')),
  due_date        date,
  attachment_url  text,
  created_at      timestamptz not null default now(),
  created_by      uuid default public.my_staff_id() references public.staff (id),
  synced_at       timestamptz not null default now(),
  check ((payment_status = 'paid' and paid_via is not null) or (payment_status = 'unpaid' and paid_via is null))
);
create index on public.expenses (branch_id, created_at);
create index on public.expenses (account_code, created_at);

create table public.purchases (
  id            uuid primary key default gen_random_uuid(),
  branch_id     uuid not null references public.branches (id),
  device_id     uuid not null references public.devices (id),
  supplier_id   uuid not null references public.suppliers (id),
  invoice_no    text,
  total_amount  numeric(12,2) not null check (total_amount >= 0),
  note          text,
  created_at    timestamptz not null default now(),
  created_by    uuid default public.my_staff_id() references public.staff (id),
  synced_at     timestamptz not null default now()
);
create index on public.purchases (supplier_id, created_at);

create table public.purchase_items (
  id            uuid primary key default gen_random_uuid(),
  purchase_id   uuid not null references public.purchases (id),
  branch_id     uuid not null references public.branches (id),         -- filled from the purchase
  device_id     uuid not null references public.devices (id),
  product_id    uuid references public.products (id),
  description   text not null,
  category      text not null default 'stock' check (category in ('stock', 'consumable', 'equipment')),
  quantity      numeric(12,2) not null check (quantity > 0),
  unit_cost     numeric(12,2) not null check (unit_cost >= 0),
  line_total    numeric(12,2) not null check (line_total >= 0),
  created_at    timestamptz not null default now(),
  created_by    uuid default public.my_staff_id() references public.staff (id),
  synced_at     timestamptz not null default now(),
  check (line_total = round(quantity * unit_cost, 2))
);
create index on public.purchase_items (purchase_id);

-- Paying a supplier purchase or an unpaid expense later
create table public.payable_payments (
  id            uuid primary key default gen_random_uuid(),
  expense_id    uuid references public.expenses (id),
  purchase_id   uuid references public.purchases (id),
  branch_id     uuid not null references public.branches (id),
  device_id     uuid not null references public.devices (id),
  amount        numeric(12,2) not null check (amount > 0),
  method        text not null check (method in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other')),
  reference     text,
  note          text,
  created_at    timestamptz not null default now(),
  created_by    uuid default public.my_staff_id() references public.staff (id),
  synced_at     timestamptz not null default now(),
  check ((expense_id is null) <> (purchase_id is null))
);

create table public.stock_movements (
  id               uuid primary key default gen_random_uuid(),
  branch_id        uuid not null references public.branches (id),
  device_id        uuid references public.devices (id),
  product_id       uuid not null references public.products (id),
  quantity_change  numeric(12,2) not null check (quantity_change <> 0),
  reason           text not null check (reason in ('purchase', 'sale', 'void_return', 'adjustment', 'usage', 'opening')),
  ref_type         text,
  ref_id           uuid,
  note             text,
  created_at       timestamptz not null default now(),
  created_by       uuid default public.my_staff_id() references public.staff (id),
  synced_at        timestamptz not null default now()
);
create index on public.stock_movements (product_id, branch_id);

-- Advance to a staff member: hits the till AND the staff payroll balance
create table public.staff_advances (
  id          uuid primary key default gen_random_uuid(),
  staff_id    uuid not null references public.staff (id),
  branch_id   uuid not null references public.branches (id),
  device_id   uuid not null references public.devices (id),
  amount      numeric(12,2) not null check (amount > 0),
  method      text not null default 'cash' check (method in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other')),
  note        text,
  created_at  timestamptz not null default now(),
  created_by  uuid default public.my_staff_id() references public.staff (id),
  synced_at   timestamptz not null default now()
);
create index on public.staff_advances (staff_id, created_at);

-- Salary / commission / bonus paid. Attendance does NOT feed this table.
create table public.salary_payments (
  id               uuid primary key default gen_random_uuid(),
  staff_id         uuid not null references public.staff (id),
  branch_id        uuid not null references public.branches (id),
  device_id        uuid not null references public.devices (id),
  kind             text not null default 'salary' check (kind in ('salary', 'commission', 'bonus')),
  period_from      date,
  period_to        date,
  gross_amount     numeric(12,2) not null check (gross_amount > 0),
  advance_deducted numeric(12,2) not null default 0 check (advance_deducted >= 0),
  net_paid         numeric(12,2) not null check (net_paid >= 0),
  method           text not null default 'cash' check (method in ('cash', 'easypaisa', 'jazzcash', 'bank_transfer', 'other')),
  note             text,
  created_at       timestamptz not null default now(),
  created_by       uuid default public.my_staff_id() references public.staff (id),
  synced_at        timestamptz not null default now(),
  check (gross_amount = advance_deducted + net_paid),
  check (period_to is null or period_from is null or period_to >= period_from)
);
create index on public.salary_payments (staff_id, created_at);

-- ---------------------------------------------------------------------
-- 11. Attendance (append-only; corrections are new 'manual' rows)
-- ---------------------------------------------------------------------
create table public.attendance_logs (
  id             uuid primary key default gen_random_uuid(),
  staff_id       uuid not null references public.staff (id),
  branch_id      uuid not null references public.branches (id),
  device_id      uuid not null references public.devices (id),      -- PC that recorded it
  kind           text not null check (kind in ('in', 'out')),
  method         text not null check (method in ('pin', 'fingerprint', 'manual')),
  reader_serial  text,
  note           text,
  created_at     timestamptz not null default now(),                -- device date+time of the punch
  created_by     uuid default public.my_staff_id() references public.staff (id),
  synced_at      timestamptz not null default now(),
  check (method <> 'manual' or note is not null)
);
create index on public.attendance_logs (staff_id, created_at);
create index on public.attendance_logs (branch_id, created_at);

-- ---------------------------------------------------------------------
-- 12. Audit log and backup log
-- ---------------------------------------------------------------------
create table public.audit_log (
  id               bigint generated always as identity primary key,
  at               timestamptz not null default now(),
  actor_auth_user  uuid default auth.uid(),
  actor_staff_id   uuid,
  action           text not null,
  table_name       text not null,
  record_id        text,
  old_data         jsonb,
  new_data         jsonb
);
create index on public.audit_log (table_name, at desc);

create table public.backup_log (
  id             uuid primary key default gen_random_uuid(),
  device_id      uuid references public.devices (id),
  status         text not null check (status in ('success', 'failed')),
  size_bytes     bigint,
  drive_file_id  text,
  note           text,
  created_at     timestamptz not null default now(),
  created_by     uuid default public.my_staff_id() references public.staff (id)
);

-- =====================================================================
-- 13. LEDGER POSTING ENGINE (internal; apps cannot call these)
-- =====================================================================
create or replace function public.method_account(p_method text)
returns text language sql immutable as $$
  select case p_method
           when 'cash'      then '1000'
           when 'easypaisa' then '1020'
           when 'jazzcash'  then '1030'
           else '1010'
         end
$$;

create or replace function public.session_for(p_branch uuid, p_at timestamptz)
returns uuid language plpgsql stable security definer set search_path = public as $$
declare v uuid;
begin
  select id into v from public.till_sessions
   where branch_id = p_branch and opened_at <= p_at and (closed_at is null or p_at < closed_at)
   limit 1;
  return v;
end $$;

-- p_lines: [{"code":"1000","dr":100},{"code":"1100","cr":100}, ...]  (zero lines are skipped)
create or replace function public.post_entry(
  p_branch uuid, p_at timestamptz, p_source text, p_source_id uuid, p_memo text, p_lines jsonb,
  p_bill uuid default null, p_customer uuid default null, p_supplier uuid default null,
  p_staff uuid default null, p_device uuid default null, p_by uuid default null,
  p_reverses uuid default null)
returns uuid language plpgsql security definer set search_path = public as $$
declare
  v_entry   uuid := gen_random_uuid();
  v_session uuid;
  v_dr      numeric := 0;
  v_cr      numeric := 0;
  l         jsonb;
  v_acct    uuid;
  v_cash    boolean := false;
begin
  for l in select * from jsonb_array_elements(p_lines) loop
    v_dr := v_dr + coalesce((l ->> 'dr')::numeric, 0);
    v_cr := v_cr + coalesce((l ->> 'cr')::numeric, 0);
  end loop;
  if round(v_dr, 2) <> round(v_cr, 2) then
    raise exception 'unbalanced ledger entry for % (debit %, credit %)', p_source, v_dr, v_cr;
  end if;
  if v_dr = 0 then return null; end if;

  v_session := public.session_for(p_branch, p_at);

  insert into public.journal_entries
    (id, branch_id, occurred_at, source_type, source_id, memo, till_session_id,
     bill_id, customer_id, supplier_id, staff_id, reverses_entry_id, device_id, created_by)
  values
    (v_entry, p_branch, p_at, p_source, p_source_id, p_memo, v_session,
     p_bill, p_customer, p_supplier, p_staff, p_reverses, p_device, p_by);

  for l in select * from jsonb_array_elements(p_lines) loop
    if coalesce((l ->> 'dr')::numeric, 0) = 0 and coalesce((l ->> 'cr')::numeric, 0) = 0 then
      continue;
    end if;
    select id into v_acct from public.ledger_accounts where code = l ->> 'code';
    if v_acct is null then
      raise exception 'unknown ledger account %', l ->> 'code';
    end if;
    insert into public.journal_lines (entry_id, account_id, debit, credit)
    values (v_entry, v_acct, coalesce((l ->> 'dr')::numeric, 0), coalesce((l ->> 'cr')::numeric, 0));
    if l ->> 'code' = '1000' then v_cash := true; end if;
  end loop;

  -- cash arrived for a session that is already closed (e.g. synced late from another PC)
  if v_cash and v_session is not null and p_source not in ('till_variance', 'till_opening_adjust') then
    perform public.reconcile_till_session(v_session, true);
  end if;
  return v_entry;
end $$;

-- Recomputes expected cash / variance of a CLOSED session and posts only the
-- difference to "Cash Over / Short", so the ledger cash always equals the count.
create or replace function public.reconcile_till_session(p_session uuid, p_late boolean default false)
returns void language plpgsql security definer set search_path = public as $$
declare
  s          public.till_sessions%rowtype;
  v_flows    numeric;
  v_expected numeric;
  v_var      numeric;
  v_posted   numeric;
  v_delta    numeric;
begin
  select * into s from public.till_sessions where id = p_session;
  if not found or s.closed_at is null then return; end if;

  select coalesce(sum(l.debit - l.credit), 0) into v_flows
    from public.journal_lines l
    join public.journal_entries e on e.id = l.entry_id
    join public.ledger_accounts a on a.id = l.account_id
   where e.till_session_id = p_session
     and a.code = '1000'
     and e.source_type not in ('till_variance', 'till_opening_adjust');

  v_expected := s.opening_cash + v_flows;
  v_var := s.closing_cash_counted - v_expected;

  select coalesce(sum(l.debit - l.credit), 0) into v_posted
    from public.journal_lines l
    join public.journal_entries e on e.id = l.entry_id
    join public.ledger_accounts a on a.id = l.account_id
   where e.source_type = 'till_variance' and e.source_id = p_session and a.code = '1000';

  v_delta := v_var - v_posted;
  if v_delta <> 0 then
    perform public.post_entry(
      s.branch_id, s.closed_at - interval '1 millisecond', 'till_variance', p_session, 'Cash over/short',
      jsonb_build_array(
        jsonb_build_object('code', '1000', 'dr', greatest(v_delta, 0),  'cr', greatest(-v_delta, 0)),
        jsonb_build_object('code', '5800', 'dr', greatest(-v_delta, 0), 'cr', greatest(v_delta, 0))),
      null, null, null, null, s.device_id, s.closed_by);
  end if;

  insert into public.till_session_results (session_id, expected_cash, variance, late_records_flag, reconciled_at)
  values (p_session, v_expected, v_var, p_late, now())
  on conflict (session_id) do update
     set expected_cash     = excluded.expected_cash,
         variance          = excluded.variance,
         late_records_flag = public.till_session_results.late_records_flag or p_late,
         reconciled_at     = now();
end $$;

-- Live "expected cash" for an OPEN or closed session (manager / owner only)
create or replace function public.till_expected(p_session uuid)
returns numeric language plpgsql stable security definer set search_path = public as $$
declare v numeric;
begin
  if not public.is_mgr() or not public.can_read() then return null; end if;
  select s.opening_cash + coalesce((
           select sum(l.debit - l.credit)
             from public.journal_lines l
             join public.journal_entries e on e.id = l.entry_id
             join public.ledger_accounts a on a.id = l.account_id
            where e.till_session_id = s.id and a.code = '1000'
              and e.source_type not in ('till_variance', 'till_opening_adjust')), 0)
    into v
    from public.till_sessions s
   where s.id = p_session and public.can_access_branch(s.branch_id);
  return v;
end $$;

-- ---- till session triggers ------------------------------------------
create or replace function public.till_session_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare
  v_bal  numeric;
  v_adj  numeric;
  v_prev boolean;
begin
  select coalesce(sum(l.debit - l.credit), 0) into v_bal
    from public.journal_lines l
    join public.journal_entries e on e.id = l.entry_id
    join public.ledger_accounts a on a.id = l.account_id
   where e.branch_id = new.branch_id and a.code = '1000' and e.occurred_at < new.opened_at;

  select exists (select 1 from public.till_sessions t
                  where t.branch_id = new.branch_id and t.id <> new.id and t.opened_at < new.opened_at)
    into v_prev;

  v_adj := new.opening_cash - v_bal;
  insert into public.till_session_results (session_id, opening_adjustment) values (new.id, v_adj);

  if v_adj <> 0 then
    perform public.post_entry(
      new.branch_id, new.opened_at, 'till_opening_adjust', new.id,
      case when v_prev then 'Opening count differs from ledger cash' else 'Opening cash balance' end,
      jsonb_build_array(
        jsonb_build_object('code', '1000', 'dr', greatest(v_adj, 0), 'cr', greatest(-v_adj, 0)),
        jsonb_build_object('code', case when v_prev then '5800' else '3000' end,
                           'dr', greatest(-v_adj, 0), 'cr', greatest(v_adj, 0))),
      null, null, null, null, new.device_id, new.opened_by);
  end if;

  -- adopt records that arrived before this session row did
  update public.journal_entries
     set till_session_id = new.id
   where branch_id = new.branch_id and till_session_id is null
     and occurred_at >= new.opened_at
     and (new.closed_at is null or occurred_at < new.closed_at);

  if new.closed_at is not null then
    perform public.reconcile_till_session(new.id);
  end if;
  return new;
end $$;
create trigger trg_till_session_after_insert after insert on public.till_sessions
  for each row execute function public.till_session_after_insert();

create or replace function public.till_session_after_close()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  -- records stamped after the close time belong to the next session
  update public.journal_entries set till_session_id = null
   where till_session_id = new.id and occurred_at >= new.closed_at;
  update public.journal_entries set till_session_id = new.id
   where branch_id = new.branch_id and till_session_id is null
     and occurred_at >= new.opened_at and occurred_at < new.closed_at;
  -- re-home orphaned records into a later session that already exists
  update public.journal_entries e
     set till_session_id = public.session_for(e.branch_id, e.occurred_at)
   where e.branch_id = new.branch_id and e.till_session_id is null and e.occurred_at >= new.closed_at;
  perform public.reconcile_till_session(new.id);
  return new;
end $$;
create trigger trg_till_session_after_close after update of closed_at on public.till_sessions
  for each row when (old.closed_at is null and new.closed_at is not null)
  execute function public.till_session_after_close();

-- After closing, only approval / note may change
create or replace function public.guard_till_session()
returns trigger language plpgsql as $$
begin
  if old.closed_at is not null then
    if (new.branch_id, new.device_id, new.opened_at, new.opening_cash, new.closed_at,
        new.closing_cash_counted, new.closed_by)
       is distinct from
       (old.branch_id, old.device_id, old.opened_at, old.opening_cash, old.closed_at,
        old.closing_cash_counted, old.closed_by) then
      raise exception 'a closed till session cannot be changed';
    end if;
  elsif new.closed_at is not null and new.closed_by is null then
    new.closed_by := public.my_staff_id();
  end if;
  return new;
end $$;
create trigger trg_till_session_guard before update on public.till_sessions
  for each row execute function public.guard_till_session();

-- ---------------------------------------------------------------------
-- Bills: totals, void, ledger
-- ---------------------------------------------------------------------
create or replace function public.guard_bills()
returns trigger language plpgsql as $$
begin
  if old.status = 'void' then
    raise exception 'a void bill cannot be changed';
  end if;
  if (new.bill_no, new.branch_id, new.device_id, new.customer_id, new.customer_name, new.customer_phone,
      new.subtotal, new.discount_type, new.discount_value, new.discount_amount, new.tax_amount,
      new.total, new.created_at, new.created_by)
     is distinct from
     (old.bill_no, old.branch_id, old.device_id, old.customer_id, old.customer_name, old.customer_phone,
      old.subtotal, old.discount_type, old.discount_value, old.discount_amount, old.tax_amount,
      old.total, old.created_at, old.created_by) then
    raise exception 'bills cannot be edited; void the bill and create a new one';
  end if;
  if new.status = 'void' then
    if new.void_reason is null or length(trim(new.void_reason)) = 0 then
      raise exception 'a void reason is required';
    end if;
    new.voided_at := coalesce(new.voided_at, now());
    new.voided_by := coalesce(new.voided_by, public.my_staff_id());
  end if;
  return new;
end $$;
create trigger trg_bills_guard before update on public.bills
  for each row execute function public.guard_bills();

create or replace function public.bills_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  -- whole-bill discount and tax (item lines post their own revenue and line discounts)
  perform public.post_entry(
    new.branch_id, new.created_at, 'bill', new.id, 'Bill ' || new.bill_no,
    jsonb_build_array(
      jsonb_build_object('code', '1100', 'dr', new.tax_amount),
      jsonb_build_object('code', '2200', 'cr', new.tax_amount),
      jsonb_build_object('code', '4900', 'dr', new.discount_amount),
      jsonb_build_object('code', '1100', 'cr', new.discount_amount)),
    new.id, new.customer_id, null, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_bills_after_insert after insert on public.bills
  for each row execute function public.bills_after_insert();

create or replace function public.reverse_bill(p_bill uuid, p_at timestamptz)
returns void language plpgsql security definer set search_path = public as $$
declare
  e record;
  i record;
begin
  for e in
    select * from public.journal_entries x
     where x.bill_id = p_bill
       and x.source_type in ('bill', 'bill_item', 'bill_payment')
       and x.reverses_entry_id is null
       and not exists (select 1 from public.journal_entries r where r.reverses_entry_id = x.id)
  loop
    perform public.post_entry(
      e.branch_id, p_at, 'void_reversal', e.source_id, 'Void of ' || coalesce(e.memo, ''),
      (select jsonb_agg(jsonb_build_object('code', a.code, 'dr', l.credit, 'cr', l.debit))
         from public.journal_lines l join public.ledger_accounts a on a.id = l.account_id
        where l.entry_id = e.id),
      e.bill_id, e.customer_id, e.supplier_id, e.staff_id, e.device_id, e.created_by, e.id);
  end loop;

  for i in
    select bi.*, b.voided_by
      from public.bill_items bi
      join public.bills b on b.id = bi.bill_id
      join public.products p on p.id = bi.product_id
     where bi.bill_id = p_bill and bi.item_type = 'product' and p.track_stock
  loop
    insert into public.stock_movements (branch_id, device_id, product_id, quantity_change, reason, ref_type, ref_id, created_at, created_by)
    values (i.branch_id, i.device_id, i.product_id, i.quantity, 'void_return', 'bill_item', i.id, p_at, i.voided_by);
  end loop;
end $$;

create or replace function public.bills_after_void()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.reverse_bill(new.id, new.voided_at);
  return new;
end $$;
create trigger trg_bills_after_void after update of status on public.bills
  for each row when (old.status = 'completed' and new.status = 'void')
  execute function public.bills_after_void();

-- ---- bill items ------------------------------------------------------
create or replace function public.bill_items_before_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare v_branch uuid;
begin
  select branch_id into v_branch from public.bills where id = new.bill_id;
  if v_branch is null then
    raise exception 'bill % not found (sync the bill before its items)', new.bill_id;
  end if;
  new.branch_id := v_branch;

  if new.item_type = 'product' then
    select pc.cost_price into new.unit_cost from public.product_costs pc where pc.product_id = new.product_id;
    new.unit_cost := coalesce(new.unit_cost, 0);
  else
    new.unit_cost := 0;
  end if;

  if new.staff_id is not null and new.item_type in ('service', 'custom') then
    new.commission_rate_pct := public.commission_rate(new.staff_id, new.service_id, new.created_at);
    new.commission_amount   := round(new.line_total * new.commission_rate_pct / 100, 2);
  else
    new.commission_rate_pct := 0;
    new.commission_amount   := 0;
  end if;
  return new;
end $$;
create trigger trg_bill_items_before_insert before insert on public.bill_items
  for each row execute function public.bill_items_before_insert();

create or replace function public.bill_items_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare
  b       public.bills%rowtype;
  v_gross numeric := round(new.quantity * new.unit_price, 2);
  v_cost  numeric := round(new.quantity * new.unit_cost, 2);
begin
  select * into b from public.bills where id = new.bill_id;
  perform public.post_entry(
    new.branch_id, new.created_at, 'bill_item', new.id, 'Sale ' || b.bill_no,
    jsonb_build_array(
      jsonb_build_object('code', '1100', 'dr', v_gross),
      jsonb_build_object('code', case when new.item_type = 'product' then '4100' else '4000' end, 'cr', v_gross),
      jsonb_build_object('code', '4900', 'dr', new.discount_amount),
      jsonb_build_object('code', '1100', 'cr', new.discount_amount),
      jsonb_build_object('code', '5000', 'dr', v_cost),
      jsonb_build_object('code', '1200', 'cr', v_cost)),
    new.bill_id, b.customer_id, null, new.staff_id, new.device_id, new.created_by);

  if new.item_type = 'product'
     and coalesce((select p.track_stock from public.products p where p.id = new.product_id), false) then
    insert into public.stock_movements (branch_id, device_id, product_id, quantity_change, reason, ref_type, ref_id, created_at, created_by)
    values (new.branch_id, new.device_id, new.product_id, -new.quantity, 'sale', 'bill_item', new.id, new.created_at, new.created_by);
  end if;
  return new;
end $$;
create trigger trg_bill_items_after_insert after insert on public.bill_items
  for each row execute function public.bill_items_after_insert();

-- ---- bill payments ---------------------------------------------------
create or replace function public.bill_payments_before_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare b public.bills%rowtype;
begin
  select * into b from public.bills where id = new.bill_id;
  if not found then
    raise exception 'bill % not found (sync the bill before its payments)', new.bill_id;
  end if;
  new.branch_id := b.branch_id;
  if new.method = 'credit' then
    if b.customer_id is null then
      raise exception 'credit ("pay later") needs a customer with a phone number';
    end if;
    if not coalesce((select credit_allowed from public.customers where id = b.customer_id), false) then
      raise exception 'credit is not allowed for this customer';
    end if;
  end if;
  return new;
end $$;
create trigger trg_bill_payments_before_insert before insert on public.bill_payments
  for each row execute function public.bill_payments_before_insert();

create or replace function public.bill_payments_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare b public.bills%rowtype;
begin
  if new.method = 'credit' then return new; end if;      -- stays in Accounts Receivable
  select * into b from public.bills where id = new.bill_id;
  perform public.post_entry(
    new.branch_id, new.created_at, 'bill_payment', new.id, 'Payment ' || b.bill_no || ' (' || new.method || ')',
    jsonb_build_array(
      jsonb_build_object('code', public.method_account(new.method), 'dr', new.amount),
      jsonb_build_object('code', '1100', 'cr', new.amount)),
    new.bill_id, b.customer_id, null, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_bill_payments_after_insert after insert on public.bill_payments
  for each row execute function public.bill_payments_after_insert();

-- ---- child rows that copy branch from their parent -------------------
create or replace function public.copy_branch_from_bill()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  select branch_id into new.branch_id from public.bills where id = new.bill_id;
  if new.branch_id is null then raise exception 'bill % not found', new.bill_id; end if;
  return new;
end $$;
create trigger trg_bill_shares_branch before insert on public.bill_shares
  for each row execute function public.copy_branch_from_bill();

create or replace function public.copy_branch_from_purchase()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  select branch_id into new.branch_id from public.purchases where id = new.purchase_id;
  if new.branch_id is null then raise exception 'purchase % not found', new.purchase_id; end if;
  return new;
end $$;
create trigger trg_purchase_items_branch before insert on public.purchase_items
  for each row execute function public.copy_branch_from_purchase();

-- ---- receivables -----------------------------------------------------
create or replace function public.receivable_payments_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.post_entry(
    new.branch_id, new.created_at, 'receivable_payment', new.id, 'Dues received (' || new.method || ')',
    jsonb_build_array(
      jsonb_build_object('code', public.method_account(new.method), 'dr', new.amount),
      jsonb_build_object('code', '1100', 'cr', new.amount)),
    new.bill_id, new.customer_id, null, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_receivable_payments_after_insert after insert on public.receivable_payments
  for each row execute function public.receivable_payments_after_insert();

create or replace function public.receivable_writeoffs_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.post_entry(
    new.branch_id, new.created_at, 'receivable_writeoff', new.id, 'Bad debt: ' || new.reason,
    jsonb_build_array(
      jsonb_build_object('code', '5900', 'dr', new.amount),
      jsonb_build_object('code', '1100', 'cr', new.amount)),
    new.bill_id, new.customer_id, null, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_receivable_writeoffs_after_insert after insert on public.receivable_writeoffs
  for each row execute function public.receivable_writeoffs_after_insert();

-- ---- till entries ----------------------------------------------------
create or replace function public.till_entries_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  if new.kind = 'owner_cash_in' then
    perform public.post_entry(new.branch_id, new.created_at, 'owner_cash_in', new.id, coalesce(new.note, 'Owner cash added to till'),
      jsonb_build_array(jsonb_build_object('code', '1000', 'dr', new.amount),
                        jsonb_build_object('code', '3000', 'cr', new.amount)),
      null, null, null, null, new.device_id, new.created_by);
  else
    perform public.post_entry(new.branch_id, new.created_at, 'owner_withdrawal', new.id, coalesce(new.note, 'Owner took cash from till'),
      jsonb_build_array(jsonb_build_object('code', '3100', 'dr', new.amount),
                        jsonb_build_object('code', '1000', 'cr', new.amount)),
      null, null, null, null, new.device_id, new.created_by);
  end if;
  return new;
end $$;
create trigger trg_till_entries_after_insert after insert on public.till_entries
  for each row execute function public.till_entries_after_insert();

-- ---- expenses and payables ------------------------------------------
create or replace function public.expenses_before_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare v_type text;
begin
  select type into v_type from public.ledger_accounts where code = new.account_code and is_active;
  if v_type is distinct from 'expense' or new.account_code in ('5000', '5800', '5900') then
    raise exception 'account % cannot be used for an expense', new.account_code;
  end if;
  return new;
end $$;
create trigger trg_expenses_before_insert before insert on public.expenses
  for each row execute function public.expenses_before_insert();

create or replace function public.expenses_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.post_entry(
    new.branch_id, new.created_at, 'expense', new.id, new.description,
    jsonb_build_array(
      jsonb_build_object('code', new.account_code, 'dr', new.amount),
      jsonb_build_object('code', case when new.payment_status = 'paid' then public.method_account(new.paid_via) else '2100' end,
                         'cr', new.amount)),
    null, null, null, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_expenses_after_insert after insert on public.expenses
  for each row execute function public.expenses_after_insert();

create or replace function public.payable_payments_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare v_supplier uuid;
begin
  if new.purchase_id is not null then
    select supplier_id into v_supplier from public.purchases where id = new.purchase_id;
  end if;
  perform public.post_entry(
    new.branch_id, new.created_at, 'payable_payment', new.id, coalesce(new.note, 'Payment of payable'),
    jsonb_build_array(
      jsonb_build_object('code', case when new.purchase_id is not null then '2000' else '2100' end, 'dr', new.amount),
      jsonb_build_object('code', public.method_account(new.method), 'cr', new.amount)),
    null, null, v_supplier, null, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_payable_payments_after_insert after insert on public.payable_payments
  for each row execute function public.payable_payments_after_insert();

-- ---- purchases --------------------------------------------------------
create or replace function public.purchase_items_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
declare v_supplier uuid;
begin
  select supplier_id into v_supplier from public.purchases where id = new.purchase_id;
  perform public.post_entry(
    new.branch_id, new.created_at, 'purchase_item', new.id, new.description,
    jsonb_build_array(
      jsonb_build_object('code', case new.category when 'stock' then '1200' when 'consumable' then '5700' else '1500' end,
                         'dr', new.line_total),
      jsonb_build_object('code', '2000', 'cr', new.line_total)),
    null, null, v_supplier, null, new.device_id, new.created_by);

  if new.category = 'stock' and new.product_id is not null then
    insert into public.stock_movements (branch_id, device_id, product_id, quantity_change, reason, ref_type, ref_id, created_at, created_by)
    values (new.branch_id, new.device_id, new.product_id, new.quantity, 'purchase', 'purchase_item', new.id, new.created_at, new.created_by);
  end if;
  return new;
end $$;
create trigger trg_purchase_items_after_insert after insert on public.purchase_items
  for each row execute function public.purchase_items_after_insert();

-- ---- payroll -----------------------------------------------------------
create or replace function public.staff_advances_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.post_entry(
    new.branch_id, new.created_at, 'staff_advance', new.id, coalesce(new.note, 'Staff advance'),
    jsonb_build_array(
      jsonb_build_object('code', '1300', 'dr', new.amount),
      jsonb_build_object('code', public.method_account(new.method), 'cr', new.amount)),
    null, null, null, new.staff_id, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_staff_advances_after_insert after insert on public.staff_advances
  for each row execute function public.staff_advances_after_insert();

create or replace function public.salary_payments_after_insert()
returns trigger language plpgsql security definer set search_path = public as $$
begin
  perform public.post_entry(
    new.branch_id, new.created_at, 'salary_payment', new.id, initcap(new.kind) || ' payment',
    jsonb_build_array(
      jsonb_build_object('code', case when new.kind = 'commission' then '5310' else '5300' end, 'dr', new.gross_amount),
      jsonb_build_object('code', '1300', 'cr', new.advance_deducted),
      jsonb_build_object('code', public.method_account(new.method), 'cr', new.net_paid)),
    null, null, null, new.staff_id, new.device_id, new.created_by);
  return new;
end $$;
create trigger trg_salary_payments_after_insert after insert on public.salary_payments
  for each row execute function public.salary_payments_after_insert();

-- ---------------------------------------------------------------------
-- 14. Audit trail
-- ---------------------------------------------------------------------
create or replace function public.audit_row()
returns trigger language plpgsql security definer set search_path = public as $$
declare
  j jsonb := to_jsonb(coalesce(new, old));
begin
  insert into public.audit_log (actor_staff_id, action, table_name, record_id, old_data, new_data)
  values (public.my_staff_id(), tg_op, tg_table_name, coalesce(j ->> 'id', j ->> 'staff_id', j ->> 'session_id'),
          case when tg_op <> 'INSERT' then to_jsonb(old) - 'pin_hash' end,
          case when tg_op <> 'DELETE' then to_jsonb(new) - 'pin_hash' end);
  return coalesce(new, old);
end $$;

do $$
declare t text;
begin
  foreach t in array array[
    'branches','staff','staff_private','staff_pay','staff_schedule','staff_leaves',
    'staff_fingerprint_enrolments','staff_branches','devices','commission_rules','customers',
    'services','service_categories','packages','products','product_costs','suppliers',
    'salon_settings','app_state','ledger_accounts','till_sessions','till_entries',
    'receivable_writeoffs','staff_advances','salary_payments','stock_movements'
  ] loop
    execute format('create trigger %I after insert or update or delete on public.%I
                    for each row execute function public.audit_row()', 'trg_audit_' || t, t);
  end loop;
end $$;
create trigger trg_audit_bills after update on public.bills
  for each row execute function public.audit_row();

-- Apps call this after login: 'active' | 'read_only' | 'locked' (+ your message)
create or replace function public.salon_status()
returns table (state text, message text, read_only_after timestamptz, lock_after timestamptz, display_name text)
language sql stable security definer set search_path = public as $$
  select case when not public.can_read()  then 'locked'
              when not public.can_write() then 'read_only'
              else 'active' end,
         s.lock_message, s.read_only_after, s.lock_after, s.app_display_name
    from public.app_state s
   where s.id = 1 and public.is_staff()
$$;

-- =====================================================================
-- 15. STAFF PIN HELPERS
-- =====================================================================
create or replace function public.set_staff_pin(p_staff uuid, p_pin text)
returns void language plpgsql security definer set search_path = public, extensions as $$
begin
  if not public.is_mgr() or not public.can_write() then raise exception 'not allowed'; end if;
  if p_pin !~ '^[0-9]{4,8}$' then raise exception 'PIN must be 4 to 8 digits'; end if;
  if not public.is_owner() and (select role from public.staff where id = p_staff) <> 'helper' then
    raise exception 'managers can only set helper PINs';
  end if;
  update public.staff_private
     set pin_hash = crypt(p_pin, gen_salt('bf')), pin_failed_count = 0, pin_locked_until = null
   where staff_id = p_staff;
end $$;

-- Online PIN check with lockout (5 wrong tries = 5 minutes). The desktop app may also
-- verify against a locally cached hash when offline.
create or replace function public.verify_staff_pin(p_staff uuid, p_pin text)
returns boolean language plpgsql security definer set search_path = public, extensions as $$
declare r public.staff_private%rowtype; ok boolean;
begin
  if not public.is_staff() or not public.can_read() then return false; end if;
  select * into r from public.staff_private where staff_id = p_staff;
  if not found or r.pin_hash is null then return false; end if;
  if r.pin_locked_until is not null and r.pin_locked_until > now() then return false; end if;
  ok := (r.pin_hash = crypt(p_pin, r.pin_hash));
  if ok then
    update public.staff_private set pin_failed_count = 0, pin_locked_until = null where staff_id = p_staff;
  else
    update public.staff_private
       set pin_failed_count = pin_failed_count + 1,
           pin_locked_until = case when pin_failed_count + 1 >= 5 then now() + interval '5 minutes' else null end
     where staff_id = p_staff;
  end if;
  return ok;
end $$;

-- =====================================================================
-- 16. DUES, STOCK, OPEN BILLS (all staff)
-- =====================================================================
create or replace function public.customer_dues_list(p_only_with_dues boolean default true, p_search text default null)
returns table (customer_id uuid, full_name text, phone text, dues numeric, credit_limit numeric, last_bill_at timestamptz)
language sql stable security definer set search_path = public as $$
  select c.id, c.full_name, c.phone,
         coalesce(d.dues, 0)::numeric,
         c.credit_limit,
         (select max(b.created_at) from public.bills b where b.customer_id = c.id and b.status = 'completed')
    from public.customers c
    left join (
      select e.customer_id, sum(l.debit - l.credit) as dues
        from public.journal_lines l
        join public.journal_entries e on e.id = l.entry_id
        join public.ledger_accounts a on a.id = l.account_id
       where a.code = '1100' and e.customer_id is not null
       group by e.customer_id) d on d.customer_id = c.id
   where public.is_staff() and public.can_read()
     and (not p_only_with_dues or coalesce(d.dues, 0) > 0)
     and (p_search is null or c.full_name ilike '%' || p_search || '%' or c.phone like '%' || p_search || '%')
   order by coalesce(d.dues, 0) desc, c.full_name
$$;

-- Bills of one customer that still carry a balance (receipts linked to a bill reduce it;
-- unlinked receipts reduce the customer's total only)
create or replace function public.customer_open_bills(p_customer uuid)
returns table (bill_id uuid, bill_no text, created_at timestamptz, total numeric, balance numeric)
language sql stable security definer set search_path = public as $$
  select b.id, b.bill_no, b.created_at, b.total, x.bal::numeric
    from public.bills b
    join (
      select e.bill_id, sum(l.debit - l.credit) as bal
        from public.journal_lines l
        join public.journal_entries e on e.id = l.entry_id
        join public.ledger_accounts a on a.id = l.account_id
       where a.code = '1100' and e.customer_id = p_customer and e.bill_id is not null
       group by e.bill_id) x on x.bill_id = b.id
   where public.is_staff() and public.can_read() and x.bal > 0 and b.status = 'completed'
   order by b.created_at
$$;

create or replace function public.product_stock(p_branch uuid default null)
returns table (branch_id uuid, product_id uuid, name text, barcode text, qty numeric, reorder_level numeric)
language sql stable security definer set search_path = public as $$
  select m.branch_id, p.id, p.name, p.barcode, sum(m.quantity_change)::numeric, p.reorder_level
    from public.stock_movements m
    join public.products p on p.id = m.product_id
   where public.is_staff() and public.can_read()
     and public.can_access_branch(m.branch_id)
     and (p_branch is null or m.branch_id = p_branch)
   group by m.branch_id, p.id, p.name, p.barcode, p.reorder_level
   order by p.name
$$;

-- =====================================================================
-- 17. OWNER REPORTS (every function checks is_owner(); others get zero rows)
-- =====================================================================
create or replace function public.rpt_bills(
  p_from timestamptz default null, p_to timestamptz default null,
  p_customer uuid default null, p_staff uuid default null, p_service uuid default null,
  p_branch uuid default null, p_include_void boolean default false,
  p_sort text default 'date_desc', p_limit int default 200, p_offset int default 0)
returns table (bill_id uuid, bill_no text, created_at timestamptz, branch_id uuid, device_id uuid,
               customer_id uuid, customer_name text, customer_phone text,
               total numeric, discount_amount numeric, status text, services text)
language sql stable security definer set search_path = public as $$
  select b.id, b.bill_no, b.created_at, b.branch_id, b.device_id, b.customer_id, b.customer_name, b.customer_phone,
         b.total, b.discount_amount, b.status,
         (select string_agg(i.description, ', ' order by i.created_at) from public.bill_items i where i.bill_id = b.id)
    from public.bills b
   where public.is_owner() and public.can_read()
     and (p_from is null or b.created_at >= p_from)
     and (p_to is null or b.created_at < p_to)
     and (p_customer is null or b.customer_id = p_customer)
     and (p_branch is null or b.branch_id = p_branch)
     and (p_include_void or b.status = 'completed')
     and (p_staff is null or exists (select 1 from public.bill_items i where i.bill_id = b.id and i.staff_id = p_staff))
     and (p_service is null or exists (select 1 from public.bill_items i where i.bill_id = b.id and i.service_id = p_service))
   order by
     case when p_sort = 'total_desc' then b.total end desc nulls last,
     case when p_sort = 'total_asc'  then b.total end asc  nulls last,
     case when p_sort = 'date_asc'   then b.created_at end asc nulls last,
     b.created_at desc
   limit greatest(p_limit, 1) offset greatest(p_offset, 0)
$$;

create or replace function public.rpt_sales_summary(
  p_from timestamptz, p_to timestamptz, p_branch uuid default null, p_granularity text default 'day')
returns table (period date, bills bigint, gross numeric, discounts numeric, net_sales numeric)
language sql stable security definer set search_path = public as $$
  with tz as (select coalesce((select timezone from public.app_state where id = 1), 'Asia/Karachi') as z)
  select date_trunc(case when p_granularity in ('day', 'week', 'month') then p_granularity else 'day' end,
                    b.created_at at time zone tz.z)::date,
         count(*),
         sum(b.subtotal + coalesce((select sum(round(i.quantity * i.unit_price, 2) - i.line_total) from public.bill_items i where i.bill_id = b.id), 0)),
         sum(b.discount_amount + coalesce((select sum(i.discount_amount) from public.bill_items i where i.bill_id = b.id), 0)),
         sum(b.total)
    from public.bills b, tz
   where public.is_owner() and public.can_read()
     and b.status = 'completed' and b.created_at >= p_from and b.created_at < p_to
     and (p_branch is null or b.branch_id = p_branch)
   group by 1 order by 1
$$;

create or replace function public.rpt_service_popularity(
  p_from timestamptz default null, p_to timestamptz default null, p_branch uuid default null,
  p_sort text default 'count', p_limit int default 50)
returns table (service_id uuid, name text, times_done numeric, revenue numeric)
language sql stable security definer set search_path = public as $$
  select i.service_id, coalesce(s.name, i.description), sum(i.quantity)::numeric, sum(i.line_total)::numeric
    from public.bill_items i
    join public.bills b on b.id = i.bill_id
    left join public.services s on s.id = i.service_id
   where public.is_owner() and public.can_read()
     and b.status = 'completed' and i.item_type in ('service', 'custom')
     and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)
     and (p_branch is null or b.branch_id = p_branch)
   group by i.service_id, coalesce(s.name, i.description)
   order by case when p_sort = 'revenue' then sum(i.line_total) else sum(i.quantity) end desc
   limit greatest(p_limit, 1)
$$;

create or replace function public.rpt_staff_performance(
  p_from timestamptz default null, p_to timestamptz default null, p_branch uuid default null)
returns table (staff_id uuid, full_name text, services_done numeric, revenue numeric, commission_earned numeric)
language sql stable security definer set search_path = public as $$
  select i.staff_id, st.full_name, sum(i.quantity)::numeric, sum(i.line_total)::numeric, sum(i.commission_amount)::numeric
    from public.bill_items i
    join public.bills b on b.id = i.bill_id
    join public.staff st on st.id = i.staff_id
   where public.is_owner() and public.can_read()
     and b.status = 'completed'
     and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)
     and (p_branch is null or b.branch_id = p_branch)
   group by i.staff_id, st.full_name
   order by sum(i.line_total) desc
$$;

create or replace function public.rpt_commission(
  p_from timestamptz default null, p_to timestamptz default null, p_staff uuid default null)
returns table (staff_id uuid, full_name text, earned numeric, paid numeric, balance numeric)
language sql stable security definer set search_path = public as $$
  select st.id, st.full_name,
         coalesce((select sum(i.commission_amount) from public.bill_items i join public.bills b on b.id = i.bill_id
                    where i.staff_id = st.id and b.status = 'completed'
                      and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)), 0)::numeric as earned,
         coalesce((select sum(sp.gross_amount) from public.salary_payments sp
                    where sp.staff_id = st.id and sp.kind = 'commission'
                      and (p_from is null or sp.created_at >= p_from) and (p_to is null or sp.created_at < p_to)), 0)::numeric as paid,
         (coalesce((select sum(i.commission_amount) from public.bill_items i join public.bills b on b.id = i.bill_id
                    where i.staff_id = st.id and b.status = 'completed'
                      and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)), 0)
          - coalesce((select sum(sp.gross_amount) from public.salary_payments sp
                    where sp.staff_id = st.id and sp.kind = 'commission'
                      and (p_from is null or sp.created_at >= p_from) and (p_to is null or sp.created_at < p_to)), 0))::numeric as balance
    from public.staff st
   where public.is_owner() and public.can_read() and (p_staff is null or st.id = p_staff)
   order by st.full_name
$$;

create or replace function public.rpt_discounts(
  p_from timestamptz default null, p_to timestamptz default null, p_branch uuid default null)
returns table (staff_id uuid, full_name text, bills_with_discount bigint, bill_level_discount numeric, line_level_discount numeric)
language sql stable security definer set search_path = public as $$
  select b.created_by, st.full_name,
         count(*) filter (where b.discount_amount > 0
                          or exists (select 1 from public.bill_items i where i.bill_id = b.id and i.discount_amount > 0)),
         coalesce(sum(b.discount_amount), 0)::numeric,
         coalesce(sum((select sum(i.discount_amount) from public.bill_items i where i.bill_id = b.id)), 0)::numeric
    from public.bills b
    left join public.staff st on st.id = b.created_by
   where public.is_owner() and public.can_read()
     and b.status = 'completed'
     and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)
     and (p_branch is null or b.branch_id = p_branch)
   group by b.created_by, st.full_name
   order by 4 desc
$$;

create or replace function public.rpt_customer_retention(
  p_from timestamptz default null, p_to timestamptz default null)
returns table (customer_id uuid, full_name text, phone text, visits bigint, first_visit timestamptz,
               last_visit timestamptz, total_spent numeric, days_since_last_visit int)
language sql stable security definer set search_path = public as $$
  select c.id, c.full_name, c.phone, count(b.id), min(b.created_at), max(b.created_at),
         sum(b.total)::numeric, (current_date - max(b.created_at)::date)
    from public.customers c
    join public.bills b on b.customer_id = c.id and b.status = 'completed'
   where public.is_owner() and public.can_read()
     and (p_from is null or b.created_at >= p_from) and (p_to is null or b.created_at < p_to)
   group by c.id, c.full_name, c.phone
   order by count(b.id) desc, max(b.created_at) desc
$$;

-- New vs returning customers in a period
create or replace function public.rpt_retention_summary(p_from timestamptz, p_to timestamptz)
returns table (customers_in_period bigint, returning_customers bigint, new_customers bigint, retention_pct numeric)
language sql stable security definer set search_path = public as $$
  with active as (
    select distinct b.customer_id from public.bills b
     where b.status = 'completed' and b.customer_id is not null and b.created_at >= p_from and b.created_at < p_to),
  ret as (
    select a.customer_id from active a
     where exists (select 1 from public.bills x where x.customer_id = a.customer_id
                      and x.status = 'completed' and x.created_at < p_from))
  select (select count(*) from active), (select count(*) from ret),
         (select count(*) from active) - (select count(*) from ret),
         case when (select count(*) from active) = 0 then 0
              else round(100.0 * (select count(*) from ret) / (select count(*) from active), 1) end
   where public.is_owner() and public.can_read()
$$;

create or replace function public.rpt_income_statement(
  p_from timestamptz, p_to timestamptz, p_branch uuid default null)
returns table (section text, code text, name text, amount numeric)
language sql stable security definer set search_path = public as $$
  with x as (
    select a.type, a.code, a.name,
           case when a.type = 'revenue' then sum(l.credit - l.debit) else sum(l.debit - l.credit) end as amt
      from public.journal_lines l
      join public.journal_entries e on e.id = l.entry_id
      join public.ledger_accounts a on a.id = l.account_id
     where public.is_owner() and public.can_read()
       and a.type in ('revenue', 'expense')
       and e.occurred_at >= p_from and e.occurred_at < p_to
       and (p_branch is null or e.branch_id = p_branch)
     group by a.type, a.code, a.name),
  r as (
    select case type when 'revenue' then 'Revenue' else 'Expenses' end as section,
           case type when 'revenue' then 1 else 2 end as ord, code, name, amt::numeric as amount
      from x
    union all
    select 'Net profit', 3, null, 'Net profit',
           coalesce((select sum(case when type = 'revenue' then amt else -amt end) from x), 0)::numeric
     where public.is_owner() and public.can_read())
  select section, code, name, amount from r order by ord, code
$$;

create or replace function public.rpt_balance_sheet(p_as_of timestamptz default now(), p_branch uuid default null)
returns table (section text, code text, name text, balance numeric)
language sql stable security definer set search_path = public as $$
  with x as (
    select a.type, a.code, a.name, sum(l.debit - l.credit) as net
      from public.journal_lines l
      join public.journal_entries e on e.id = l.entry_id
      join public.ledger_accounts a on a.id = l.account_id
     where public.is_owner() and public.can_read()
       and e.occurred_at <= p_as_of and (p_branch is null or e.branch_id = p_branch)
     group by a.type, a.code, a.name)
  select 'Assets', code, name, net::numeric from x where type = 'asset'
  union all select 'Liabilities', code, name, (-net)::numeric from x where type = 'liability'
  union all select 'Equity', code, name, (-net)::numeric from x where type = 'equity'
  union all select 'Equity', '3999', 'Retained earnings (net profit to date)',
         coalesce(-sum(net) filter (where type in ('revenue', 'expense')), 0)::numeric from x
  order by 1, 2
$$;

create or replace function public.rpt_cash_flow(p_from timestamptz, p_to timestamptz, p_branch uuid default null)
returns table (section text, source text, inflow numeric, outflow numeric, net numeric)
language sql stable security definer set search_path = public as $$
  select case when e.source_type in ('owner_cash_in', 'owner_withdrawal') then 'Financing'
              when e.source_type in ('till_variance', 'till_opening_adjust') then 'Adjustments'
              else 'Operating' end,
         e.source_type,
         coalesce(sum(l.debit), 0)::numeric, coalesce(sum(l.credit), 0)::numeric,
         coalesce(sum(l.debit - l.credit), 0)::numeric
    from public.journal_lines l
    join public.journal_entries e on e.id = l.entry_id
    join public.ledger_accounts a on a.id = l.account_id
   where public.is_owner() and public.can_read()
     and a.code in ('1000', '1010', '1020', '1030')
     and e.occurred_at >= p_from and e.occurred_at < p_to
     and (p_branch is null or e.branch_id = p_branch)
   group by 1, 2
   order by 1, 2
$$;

create or replace function public.rpt_trial_balance(p_as_of timestamptz default now(), p_branch uuid default null)
returns table (code text, name text, debit numeric, credit numeric)
language sql stable security definer set search_path = public as $$
  select a.code, a.name,
         greatest(sum(l.debit - l.credit), 0)::numeric, greatest(sum(l.credit - l.debit), 0)::numeric
    from public.journal_lines l
    join public.journal_entries e on e.id = l.entry_id
    join public.ledger_accounts a on a.id = l.account_id
   where public.is_owner() and public.can_read()
     and e.occurred_at <= p_as_of and (p_branch is null or e.branch_id = p_branch)
   group by a.code, a.name
   order by a.code
$$;

-- Attendance report: late, absent, overtime. For manager and owner. Does NOT touch payroll.
create or replace function public.rpt_attendance(p_from date, p_to date, p_staff uuid default null)
returns table (staff_id uuid, full_name text, work_date date, status text,
               check_in timestamptz, check_out timestamptz,
               late_minutes int, is_late boolean, overtime_minutes int, hours_worked numeric)
language sql stable security definer set search_path = public as $$
  with tz as (select coalesce((select timezone from public.app_state where id = 1), 'Asia/Karachi') as z),
  today as (select (now() at time zone tz.z)::date as d from tz),
  days as (select g::date as work_date from generate_series(p_from, p_to, interval '1 day') g),
  pairs as (
    select l.staff_id, l.created_at as check_in,
           case when lead(l.kind) over w = 'out' then lead(l.created_at) over w end as check_out,
           l.kind
      from public.attendance_logs l
    window w as (partition by l.staff_id order by l.created_at)),
  first_in as (
    select p.staff_id, (p.check_in at time zone tz.z)::date as work_date,
           min(p.check_in) as check_in,
           (array_agg(p.check_out order by p.check_in))[1] as check_out
      from pairs p, tz
     where p.kind = 'in'
     group by p.staff_id, (p.check_in at time zone tz.z)::date)
  select st.id, st.full_name, d.work_date,
         case
           when sc.is_off then 'off'
           when lv.id is not null then 'leave'
           when f.check_in is not null then 'present'
           when d.work_date < (select today.d from today) then 'absent'
           else 'not_in_yet'
         end,
         f.check_in, f.check_out,
         case when f.check_in is not null and sc.expected_arrival is not null then
              greatest(0, floor(extract(epoch from (f.check_in - ((d.work_date + sc.expected_arrival)::timestamp at time zone tz.z))) / 60))::int
         end,
         case when f.check_in is not null and sc.expected_arrival is not null then
              floor(extract(epoch from (f.check_in - ((d.work_date + sc.expected_arrival)::timestamp at time zone tz.z))) / 60) > sc.grace_minutes
         end,
         case when f.check_out is not null and sc.expected_departure is not null then
              greatest(0, floor(extract(epoch from (f.check_out -
                (((d.work_date + case when sc.expected_arrival is not null and sc.expected_departure < sc.expected_arrival
                                      then 1 else 0 end) + sc.expected_departure)::timestamp at time zone tz.z))) / 60))::int
         end,
         case when f.check_out is not null then round((extract(epoch from (f.check_out - f.check_in)) / 3600)::numeric, 2) end
    from public.staff st
    cross join days d
    cross join tz
    left join public.staff_schedule sc on sc.staff_id = st.id and sc.weekday = extract(dow from d.work_date)::int
    left join public.staff_leaves lv on lv.staff_id = st.id and lv.leave_date = d.work_date
    left join first_in f on f.staff_id = st.id and f.work_date = d.work_date
   where public.is_mgr() and public.can_read()
     and st.is_active and (p_staff is null or st.id = p_staff)
     and d.work_date >= st.joined_on and (st.left_on is null or d.work_date <= st.left_on)
   order by st.full_name, d.work_date
$$;

-- =====================================================================
-- 18. FIRST-OWNER BOOTSTRAP (run from the SQL editor / service_role only)
-- =====================================================================
create or replace function public.bootstrap_owner(
  p_auth_user uuid, p_cnic text, p_full_name text, p_branch_name text default 'Main Branch')
returns uuid language plpgsql security definer set search_path = public as $$
declare v_branch uuid; v_staff uuid;
begin
  select id into v_branch from public.branches order by created_at limit 1;
  if v_branch is null then
    insert into public.branches (name) values (p_branch_name) returning id into v_branch;
  end if;
  insert into public.staff (auth_user_id, full_name, role) values (p_auth_user, p_full_name, 'owner')
  returning id into v_staff;
  insert into public.staff_private (staff_id, cnic) values (v_staff, p_cnic);
  insert into public.staff_branches (staff_id, branch_id) values (v_staff, v_branch);
  return v_staff;
end $$;

-- =====================================================================
-- 19. ROW LEVEL SECURITY
-- =====================================================================
do $$
declare t text;
begin
  foreach t in array array[
    'branches','staff','staff_branches','staff_private','staff_pay','devices','device_sync_status',
    'app_state','salon_settings','staff_schedule','staff_leaves','staff_fingerprint_enrolments',
    'customers','service_categories','services','packages','package_items','suppliers','products',
    'product_costs','commission_rules','ledger_accounts','till_sessions','till_session_results',
    'journal_entries','journal_lines','bills','bill_items','bill_payments','receivable_payments',
    'receivable_writeoffs','bill_shares','till_entries','expenses','purchases','purchase_items',
    'payable_payments','stock_movements','staff_advances','salary_payments','attendance_logs',
    'audit_log','backup_log'
  ] loop
    execute format('alter table public.%I enable row level security', t);
  end loop;
end $$;

-- app_state: everyone signed in can read (to see lock messages); no client writes
create policy app_state_select on public.app_state for select to authenticated using (public.is_staff());

create policy salon_settings_select on public.salon_settings for select to authenticated
  using (public.is_staff() and public.can_read());
create policy salon_settings_update on public.salon_settings for update to authenticated
  using (public.is_owner() and public.can_write()) with check (public.is_owner() and public.can_write());

create policy branches_select on public.branches for select to authenticated
  using (public.can_read() and public.can_access_branch(id));
create policy branches_insert on public.branches for insert to authenticated
  with check (public.is_owner() and public.can_write());
create policy branches_update on public.branches for update to authenticated
  using (public.is_owner() and public.can_write()) with check (public.is_owner() and public.can_write());

create policy staff_branches_select on public.staff_branches for select to authenticated
  using (public.can_read() and (public.is_mgr() or staff_id = public.my_staff_id()));
create policy staff_branches_write on public.staff_branches for all to authenticated
  using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write());

create policy devices_select on public.devices for select to authenticated
  using (public.is_staff() and public.can_read());
create policy devices_insert on public.devices for insert to authenticated
  with check (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id));
create policy devices_update on public.devices for update to authenticated
  using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write());

create policy device_sync_select on public.device_sync_status for select to authenticated
  using (public.is_mgr() and public.can_read());
create policy device_sync_insert on public.device_sync_status for insert to authenticated
  with check (public.is_staff() and public.can_write());
create policy device_sync_update on public.device_sync_status for update to authenticated
  using (public.is_staff() and public.can_write()) with check (public.is_staff() and public.can_write());

-- staff: everyone sees the directory; owner manages all; manager manages helpers only
create policy staff_select on public.staff for select to authenticated
  using (public.is_staff() and public.can_read());
create policy staff_insert on public.staff for insert to authenticated
  with check (public.can_write() and (public.is_owner() or (public.app_role() = 'manager' and role = 'helper')));
create policy staff_update on public.staff for update to authenticated
  using (public.can_write() and (public.is_owner() or (public.app_role() = 'manager' and role = 'helper')))
  with check (public.can_write() and (public.is_owner() or (public.app_role() = 'manager' and role = 'helper')));

create policy staff_private_select on public.staff_private for select to authenticated
  using (public.can_read() and (public.is_owner() or (public.app_role() = 'manager'
         and exists (select 1 from public.staff s where s.id = staff_id and s.role = 'helper'))));
create policy staff_private_insert on public.staff_private for insert to authenticated
  with check (public.can_write() and (public.is_owner() or (public.app_role() = 'manager'
         and exists (select 1 from public.staff s where s.id = staff_id and s.role = 'helper'))));
create policy staff_private_update on public.staff_private for update to authenticated
  using (public.can_write() and (public.is_owner() or (public.app_role() = 'manager'
         and exists (select 1 from public.staff s where s.id = staff_id and s.role = 'helper'))))
  with check (public.can_write() and (public.is_owner() or (public.app_role() = 'manager'
         and exists (select 1 from public.staff s where s.id = staff_id and s.role = 'helper'))));

create policy staff_pay_all on public.staff_pay for all to authenticated
  using (public.is_owner() and public.can_read()) with check (public.is_owner() and public.can_write());

create policy staff_schedule_select on public.staff_schedule for select to authenticated
  using (public.can_read() and (public.is_mgr() or staff_id = public.my_staff_id()));
create policy staff_schedule_write on public.staff_schedule for all to authenticated
  using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write());

create policy staff_leaves_select on public.staff_leaves for select to authenticated
  using (public.can_read() and (public.is_mgr() or staff_id = public.my_staff_id()));
create policy staff_leaves_write on public.staff_leaves for all to authenticated
  using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write());

create policy fingerprint_select on public.staff_fingerprint_enrolments for select to authenticated
  using (public.is_mgr() and public.can_read());
create policy fingerprint_write on public.staff_fingerprint_enrolments for all to authenticated
  using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write());

-- customers: all staff read/create/edit (guard trigger protects credit rules and phone)
create policy customers_select on public.customers for select to authenticated
  using (public.is_staff() and public.can_read());
create policy customers_insert on public.customers for insert to authenticated
  with check (public.is_staff() and public.can_write());
create policy customers_update on public.customers for update to authenticated
  using (public.is_staff() and public.can_write()) with check (public.is_staff() and public.can_write());

-- catalogue: staff read; manager/owner write
do $$
declare t text;
begin
  foreach t in array array['service_categories','services','packages','package_items','products'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.is_staff() and public.can_read())', t || '_select', t);
    execute format('create policy %I on public.%I for insert to authenticated with check (public.is_mgr() and public.can_write())', t || '_insert', t);
    execute format('create policy %I on public.%I for update to authenticated using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write())', t || '_update', t);
  end loop;
  foreach t in array array['suppliers','product_costs'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.is_mgr() and public.can_read())', t || '_select', t);
    execute format('create policy %I on public.%I for insert to authenticated with check (public.is_mgr() and public.can_write())', t || '_insert', t);
    execute format('create policy %I on public.%I for update to authenticated using (public.is_mgr() and public.can_write()) with check (public.is_mgr() and public.can_write())', t || '_update', t);
  end loop;
end $$;

-- commission rules: owner only, append-only
create policy commission_select on public.commission_rules for select to authenticated
  using (public.is_owner() and public.can_read());
create policy commission_insert on public.commission_rules for insert to authenticated
  with check (public.is_owner() and public.can_write());

-- ledger accounts: manager/owner read; owner may add custom EXPENSE categories
create policy ledger_accounts_select on public.ledger_accounts for select to authenticated
  using (public.is_mgr() and public.can_read());
create policy ledger_accounts_insert on public.ledger_accounts for insert to authenticated
  with check (public.is_owner() and public.can_write() and type = 'expense' and not is_system and code ~ '^5[0-9]{3}$');
create policy ledger_accounts_update on public.ledger_accounts for update to authenticated
  using (public.is_owner() and public.can_write() and not is_system)
  with check (public.is_owner() and public.can_write() and not is_system and type = 'expense');

-- ledger: owner read only. No client writes (triggers write them).
create policy journal_entries_select on public.journal_entries for select to authenticated
  using (public.is_owner() and public.can_read());
create policy journal_lines_select on public.journal_lines for select to authenticated
  using (public.is_owner() and public.can_read());

-- till
create policy till_sessions_select on public.till_sessions for select to authenticated
  using (public.can_read() and public.can_access_branch(branch_id));
create policy till_sessions_insert on public.till_sessions for insert to authenticated
  with check (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id));
create policy till_sessions_update on public.till_sessions for update to authenticated
  using (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id))
  with check (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id));
create policy till_results_select on public.till_session_results for select to authenticated
  using (public.is_mgr() and public.can_read()
         and exists (select 1 from public.till_sessions s where s.id = session_id and public.can_access_branch(s.branch_id)));

-- billing tables: every staff member in the branch may read and insert
do $$
declare t text;
begin
  foreach t in array array['bills','bill_items','bill_payments','bill_shares','receivable_payments'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.can_read() and public.can_access_branch(branch_id))', t || '_select', t);
    execute format('create policy %I on public.%I for insert to authenticated with check (public.is_staff() and public.can_write() and public.can_access_branch(branch_id))', t || '_insert', t);
  end loop;
end $$;
-- only manager/owner may void
create policy bills_update on public.bills for update to authenticated
  using (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id))
  with check (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id));

-- manager/owner tables (branch scoped)
do $$
declare t text;
begin
  foreach t in array array['till_entries','payable_payments','purchases','purchase_items',
                           'stock_movements','staff_advances','receivable_writeoffs'] loop
    execute format('create policy %I on public.%I for select to authenticated using (public.is_mgr() and public.can_read() and public.can_access_branch(branch_id))', t || '_select', t);
  end loop;
  foreach t in array array['till_entries','payable_payments','purchases','purchase_items',
                           'stock_movements','staff_advances'] loop
    execute format('create policy %I on public.%I for insert to authenticated with check (public.is_mgr() and public.can_write() and public.can_access_branch(branch_id))', t || '_insert', t);
  end loop;
end $$;
create policy receivable_writeoffs_insert on public.receivable_writeoffs for insert to authenticated
  with check (public.is_owner() and public.can_write());

-- salary: owner only
create policy salary_payments_select on public.salary_payments for select to authenticated
  using (public.is_owner() and public.can_read());
create policy salary_payments_insert on public.salary_payments for insert to authenticated
  with check (public.is_owner() and public.can_write());

-- expenses: helpers may log CASH payouts and see only their own; managers see/log everything
create policy expenses_select on public.expenses for select to authenticated
  using (public.can_read() and public.can_access_branch(branch_id)
         and (public.is_mgr() or created_by = public.my_staff_id()));
create policy expenses_insert on public.expenses for insert to authenticated
  with check (public.can_write() and public.can_access_branch(branch_id)
              and (public.is_mgr() or (payment_status = 'paid' and paid_via = 'cash')));

-- attendance: anyone may punch (shared PC), manual corrections by manager/owner only
create policy attendance_select on public.attendance_logs for select to authenticated
  using (public.can_read() and public.can_access_branch(branch_id)
         and (public.is_mgr() or staff_id = public.my_staff_id()));
create policy attendance_insert on public.attendance_logs for insert to authenticated
  with check (public.is_staff() and public.can_write() and public.can_access_branch(branch_id)
              and (method <> 'manual' or public.is_mgr()));

create policy audit_log_select on public.audit_log for select to authenticated using (public.is_owner());
create policy backup_log_select on public.backup_log for select to authenticated using (public.is_mgr());
create policy backup_log_insert on public.backup_log for insert to authenticated
  with check (public.is_mgr() and public.can_write());

-- =====================================================================
-- 20. PRIVILEGES: append-only money tables, no deletes, locked-down functions
-- =====================================================================
revoke all on all tables in schema public from anon;
revoke delete, truncate on all tables in schema public from authenticated;
revoke update on
  public.bill_items, public.bill_payments, public.bill_shares, public.receivable_payments,
  public.receivable_writeoffs, public.expenses, public.purchases, public.purchase_items,
  public.payable_payments, public.stock_movements, public.staff_advances, public.salary_payments,
  public.till_entries, public.attendance_logs, public.commission_rules, public.backup_log
  from authenticated;
revoke insert, update on
  public.journal_entries, public.journal_lines, public.audit_log,
  public.till_session_results, public.app_state
  from authenticated;

revoke execute on all functions in schema public from public, anon;
grant  execute on all functions in schema public to authenticated, service_role;
-- internal engine: not callable from the API
revoke execute on function
  public.post_entry(uuid, timestamptz, text, uuid, text, jsonb, uuid, uuid, uuid, uuid, uuid, uuid, uuid),
  public.reconcile_till_session(uuid, boolean),
  public.reverse_bill(uuid, timestamptz),
  public.bootstrap_owner(uuid, text, text, text),
  public.session_for(uuid, timestamptz),
  public.commission_rate(uuid, uuid, timestamptz)
  from authenticated;

-- =====================================================================
-- 21. STARTER ROWS
-- =====================================================================
insert into public.app_state (id)       values (1) on conflict do nothing;
insert into public.salon_settings (id) values (1) on conflict do nothing;

-- ---------------------------------------------------------------------
-- 22. CREATE THE FIRST OWNER (after creating the user in Supabase Auth)
--     Replace the 3 values and run this ONE statement:
-- ---------------------------------------------------------------------
-- select public.bootstrap_owner(
--   '00000000-0000-0000-0000-000000000000',   -- auth.users id of the owner
--   '4210112345671',                          -- owner CNIC, 13 digits, no dashes
--   'Owner Full Name',
--   'Main Branch');
