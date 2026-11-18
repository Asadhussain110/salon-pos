-- seed_salon.sql — MINIMAL test fixtures for the local salon DB (5433/salon).
-- Scope per master prompt 2.2 step 3 (slice 0):
--   2 branches, 1 owner, 2 managers (one per branch), 3 helpers,
--   a few customers/services/products, 2 PCs.
--   NO bills, till sessions, attendance, purchases, suppliers, schedules, packages.
-- Fixed UUIDs (11111111-*/dddddddd-*) so tests are repeatable across re-seeds.
-- Run as postgres superuser: RLS is bypassed, exactly like Supabase SQL-editor seeding.
-- Natural keys follow 04_salon_queries.sql: staff->CNIC, customer->phone, PC->bill_prefix.

begin;

-- 1. auth.users (owner, manager per branch, 3 helpers)
insert into auth.users (id, email) values
  ('11111111-0000-0000-0000-000000000001', 'owner@glow.test'),
  ('11111111-0000-0000-0000-000000000002', 'mgr.a@glow.test'),
  ('11111111-0000-0000-0000-000000000003', 'mgr.b@glow.test'),
  ('11111111-0000-0000-0000-000000000004', 'helper.1@glow.test'),
  ('11111111-0000-0000-0000-000000000005', 'helper.2@glow.test'),
  ('11111111-0000-0000-0000-000000000006', 'helper.3@glow.test');

-- 2. Owner + Main Branch via the template's own bootstrap (04 A1 pattern)
select public.bootstrap_owner(
  '11111111-0000-0000-0000-000000000001',
  '4210112345671', 'Ayesha Khan', 'Main Branch');

-- 3. Second branch
insert into public.branches (name, address, phone)
values ('Gulberg Branch', 'Gulberg III, Lahore', '042-35000000');

-- 4. Managers + helpers (04 B1/B2 pattern, without schedule/pay rows)
insert into public.staff (auth_user_id, full_name, role, designation, phone) values
  ('11111111-0000-0000-0000-000000000002', 'Bilal Ahmed',  'manager', 'Manager',      '03451234567'),
  ('11111111-0000-0000-0000-000000000003', 'Fatima Noor',  'manager', 'Manager',      '03461234567'),
  ('11111111-0000-0000-0000-000000000004', 'Sana Ali',     'helper',  'Hair stylist', '03331234567'),
  ('11111111-0000-0000-0000-000000000005', 'Zoya Sheikh',  'helper',  'Beautician',   '03341234567'),
  ('11111111-0000-0000-0000-000000000006', 'Hina Raza',    'helper',  'Nail artist',  '03351234567');

insert into public.staff_private (staff_id, cnic)
select id,
       case role when 'manager' then
         case full_name when 'Bilal Ahmed' then '4210100000002' else '4210100000004' end
       else
         case full_name when 'Sana Ali'    then '4210100000003'
                        when 'Zoya Sheikh' then '4210100000005'
                        else                    '4210100000006' end
       end
from public.staff where role in ('manager', 'helper');

-- 5. Branch access: mgrA+h1+h2 -> Main, mgrB+h3 -> Gulberg
insert into public.staff_branches (staff_id, branch_id)
select s.id, br.id
from public.staff s join public.branches br on true
where br.name in ('Main Branch', 'Gulberg Branch')
  and (s.full_name in ('Bilal Ahmed', 'Sana Ali', 'Zoya Sheikh') and br.name = 'Main Branch'
    or s.full_name in ('Fatima Noor', 'Hina Raza') and br.name = 'Gulberg Branch');

-- 6. Two PCs on Main Branch (04 A7 pattern; devices.id has no default)
insert into public.devices (id, branch_id, name, bill_prefix, is_main_till_pc)
values ('dddddddd-0000-0000-0000-000000000001', (select id from public.branches where name = 'Main Branch'), 'Front desk PC', 'D1', true),
       ('dddddddd-0000-0000-0000-000000000002', (select id from public.branches where name = 'Main Branch'), 'Back office PC', 'D2', false);

-- 7. Customers (3), catalogue: 1 category, 2 services, 2 products
insert into public.customers (phone, full_name) values
  ('03211234567', 'Imran Qureshi'),
  ('03211234568', 'Nadia Butt'),
  ('03211234569', 'Salman Mir');

insert into public.service_categories (name, sort_order) values ('Hair', 1);

insert into public.services (category_id, name, price, duration_minutes)
select c.id, v.name, v.price, v.dur
from public.service_categories c,
     (values ('Haircut', 1500.00, 30), ('Hair Color', 4500.00, 90)) as v(name, price, dur)
where c.name = 'Hair';

insert into public.products (name, barcode, sale_price) values
  ('Shampoo 200ml', '8901000000017', 850.00),
  ('Hair Serum',    '8901000000024', 1200.00);

commit;

\echo 'seed counts:'
select (select count(*) from public.branches)            as branches,
       (select count(*) from public.staff)              as staff,
       (select count(*) from public.staff_branches)     as staff_branches,
       (select count(*) from public.staff_private)      as staff_private,
       (select count(*) from public.devices)            as devices,
       (select count(*) from public.customers)          as customers,
       (select count(*) from public.services)           as services,
       (select count(*) from public.products)           as products;
