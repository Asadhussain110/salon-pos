-- =====================================================================
-- 03_ADMIN_QUERIES.sql
-- Ready-to-run queries for YOUR central (control) Supabase project.
-- Paste each numbered block into the Supabase SQL Editor and run it.
-- Values in 'quotes' are samples: change them to yours.
-- Salons are found by their short code ('glow'); no UUIDs to copy around.
-- =====================================================================


-- =====================================================================
-- A. SALONS
-- =====================================================================

-- A1. Add a new salon (+ license, valid for 30 days, Pro plan)
with s as (
  insert into salons (code, name, display_name, owner_name, owner_phone, owner_email,
                      supabase_project_ref, supabase_url, supabase_anon_key, status)
  values ('glow', 'Glow Beauty Salon', 'Glow Salon', 'Ayesha Khan', '03001234567', 'ayesha@gmail.com',
          'abcdxyzprojectref', 'https://abcdxyzprojectref.supabase.co', 'PASTE-SALON-ANON-KEY', 'onboarding')
  returning id)
insert into licenses (salon_id, plan_id, paid_until, grace_days, readonly_days)
select s.id, (select id from plans where code = 'pro'), now() + interval '30 days', 7, 7
from s;

-- A2. Store the salon's secret keys (ENCRYPT them in your Next.js server first; never store plain text)
insert into salon_secrets (salon_id, service_role_key_encrypted, db_password_encrypted)
select id, 'ENCRYPTED-SERVICE-KEY', 'ENCRYPTED-DB-PASSWORD' from salons where code = 'glow'
on conflict (salon_id) do update
  set service_role_key_encrypted = excluded.service_role_key_encrypted,
      db_password_encrypted      = excluded.db_password_encrypted;

-- A3. Mark salon live after setup
update salons set status = 'active' where code = 'glow';

-- A4. Change the name shown inside the apps (remote branding)
update salons set display_name = 'Glow by Ayesha', logo_url = 'https://example.com/logo.png' where code = 'glow';

-- A5. Move a salon to the beta update channel (or back to 'stable')
update salons set release_channel = 'beta' where code = 'glow';

-- A6. List all salons with their license state
select s.code, s.display_name, s.status, v.state, v.paid_until,
       (v.paid_until::date - current_date) as days_left, v.max_devices
from salons s
join v_license_state v on v.salon_id = s.id
order by v.paid_until;


-- =====================================================================
-- B. PLANS, FEATURES AND FEES
-- =====================================================================

-- B1. Set plan prices
update plans set monthly_fee = 3000 where code = 'basic';
update plans set monthly_fee = 5000 where code = 'standard';
update plans set monthly_fee = 8000 where code = 'pro';

-- B2. Change what a plan includes
update plans
set features = '{"fingerprint":true,"barcode":true,"cash_drawer":true,"inventory":false,"multi_branch":true}'::jsonb,
    max_branches = 3, max_devices = 6
where code = 'standard';

-- B3. Give ONE salon an extra feature or a custom fee (overrides the plan)
update licenses
set features = features || '{"fingerprint":true}'::jsonb,
    monthly_fee_override = 6500
where salon_id = (select id from salons where code = 'glow');

-- B4. Change a salon's plan
update licenses
set plan_id = (select id from plans where code = 'standard')
where salon_id = (select id from salons where code = 'glow');

-- B5. Allow more devices for one salon
update licenses set max_devices = 8 where salon_id = (select id from salons where code = 'glow');


-- =====================================================================
-- C. PAYMENTS, LICENSE, BLOCKING
-- =====================================================================

-- C1. Record a monthly payment and extend the license by 30 days from the later of today / current expiry
insert into license_payments (salon_id, amount, method, reference, period_from, period_to, extended_until)
select s.id, 8000, 'bank_transfer', 'TXN-123456', current_date, current_date + 30,
       greatest(l.paid_until, now()) + interval '30 days'
from salons s join licenses l on l.salon_id = s.id
where s.code = 'glow';

-- C2. Payment history of a salon
select p.paid_on, p.amount, p.method, p.reference, p.period_from, p.period_to
from license_payments p join salons s on s.id = p.salon_id
where s.code = 'glow' order by p.paid_on desc;

-- C3. Instantly block a salon (they pay late / dispute)
update licenses set suspended = true, suspend_reason = 'Monthly fee not paid'
where salon_id = (select id from salons where code = 'glow');

-- C4. Unblock it
update licenses set suspended = false, suspend_reason = null
where salon_id = (select id from salons where code = 'glow');

-- C5. Give a salon extra grace days
update licenses set grace_days = 14 where salon_id = (select id from salons where code = 'glow');

-- C6. Current state of one salon (active / due_soon / grace / read_only / locked)
select code, state, paid_until, read_only_after, lock_after, features
from v_license_state where code = 'glow';

-- C7. Salons that need action: due within 7 days or already late
select code, display_name, state, paid_until
from v_license_state
where state in ('due_soon', 'grace', 'read_only', 'locked')
order by paid_until;

-- C8. Fee income per month
select date_trunc('month', paid_on)::date as month, sum(amount) as received, count(*) as payments
from license_payments group by 1 order by 1 desc;

-- C9. WHAT TO COPY INTO THE SALON'S OWN DATABASE (so it locks itself by date even offline)
--     Run this here, then run the generated line in the SALON project (see 04_salon_queries, section B).
select format(
  $f$update app_state set license_paid_until = %L, read_only_after = %L, lock_after = %L, is_locked = %L, is_read_only = false, lock_message = %L, app_display_name = %L where id = 1;$f$,
  v.paid_until, v.read_only_after, v.lock_after, (v.state = 'locked' and v.suspended),
  case when v.state = 'locked' then 'Your subscription has expired. Please contact support.' end,
  v.display_name) as run_this_in_the_salon_project
from v_license_state v where v.code = 'glow';


-- =====================================================================
-- D. ACTIVATION CODES AND DEVICES
-- =====================================================================

-- D1. Make a 72-hour activation code for a new PC (shows the plain code ONCE)
with raw as (select upper(encode(gen_random_bytes(5), 'hex')) as r),
     c   as (select substr(r, 1, 5) || '-' || substr(r, 6, 5) as code from raw),
     ins as (
       insert into activation_codes (salon_id, code_hash, expires_at)
       select s.id, encode(digest(c.code, 'sha256'), 'hex'), now() + interval '72 hours'
       from c, salons s where s.code = 'glow'
       returning 1)
select code as activation_code from c;

-- D2. (Edge Function "activate" does this with the service key) redeem a code and register the PC
select * from redeem_activation_code('ABCDE-12345', 'Front desk PC', 'machine-fingerprint-001', 'windows');

-- D3. All devices of a salon
select d.name, d.platform, d.app_version, d.last_seen_at, d.last_sync_at,
       d.pending_sync_count, d.clock_drift_seconds, d.is_revoked
from devices d join salons s on s.id = d.salon_id
where s.code = 'glow' order by d.created_at;

-- D4. Revoke a stolen / old PC
update devices set is_revoked = true, revoked_at = now()
where salon_id = (select id from salons where code = 'glow') and name = 'Front desk PC';

-- D5. Heartbeat (what the Edge Function writes every few hours)
update devices
set last_seen_at = now(), app_version = '1.0.3', pending_sync_count = 0,
    last_sync_at = now(), clock_drift_seconds = 2
where salon_id = (select id from salons where code = 'glow') and machine_fingerprint = 'machine-fingerprint-001';

-- D6. PCs not seen for 3 days
select s.code, d.name, d.last_seen_at
from devices d join salons s on s.id = d.salon_id
where not d.is_revoked and (d.last_seen_at is null or d.last_seen_at < now() - interval '3 days')
order by d.last_seen_at nulls first;


-- =====================================================================
-- E. SALON HEALTH AND ERRORS (counts only, no business data)
-- =====================================================================

-- E1. Update a salon's health snapshot
insert into salon_health (salon_id, app_version, db_size_mb, error_count_24h, pending_sync_total, last_backup_at, last_backup_status)
select id, '1.0.3', 42.5, 0, 0, now(), 'success' from salons where code = 'glow'
on conflict (salon_id) do update
  set reported_at = now(), app_version = excluded.app_version, db_size_mb = excluded.db_size_mb,
      error_count_24h = excluded.error_count_24h, pending_sync_total = excluded.pending_sync_total,
      last_backup_at = excluded.last_backup_at, last_backup_status = excluded.last_backup_status;

-- E2. Log an app error
insert into error_logs (salon_id, level, message, stack, app_version)
select id, 'error', 'Sync failed: timeout', 'at SyncWorker.Push()...', '1.0.3' from salons where code = 'glow';

-- E3. Latest errors for a salon
select e.created_at, e.level, e.message, e.app_version
from error_logs e join salons s on s.id = e.salon_id
where s.code = 'glow' order by e.created_at desc limit 50;

-- E4. Overview dashboard: every salon at a glance
select s.code, s.display_name, v.state, (v.paid_until::date - current_date) as days_left,
       h.app_version, h.db_size_mb, h.error_count_24h, h.pending_sync_total, h.last_backup_at,
       (select max(d.last_seen_at) from devices d where d.salon_id = s.id) as last_seen
from salons s
join v_license_state v on v.salon_id = s.id
left join salon_health h on h.salon_id = s.id
order by v.paid_until;

-- E5. Salons whose database is getting full (free tier is about 500 MB)
select s.code, h.db_size_mb from salon_health h join salons s on s.id = h.salon_id
where h.db_size_mb > 400 order by h.db_size_mb desc;

-- E6. Salons with no recent backup
select s.code, h.last_backup_at, h.last_backup_status
from salon_health h join salons s on s.id = h.salon_id
where h.last_backup_at is null or h.last_backup_at < now() - interval '2 days';

-- E7. Delete error logs older than 60 days
delete from error_logs where created_at < now() - interval '60 days';


-- =====================================================================
-- F. REMINDERS AND ANNOUNCEMENTS
-- =====================================================================

-- F1. Log that you sent a payment reminder
insert into reminders_log (salon_id, kind, channel, message)
select id, 'payment_due', 'whatsapp', 'Reminder: your Salon POS fee is due in 3 days.' from salons where code = 'glow';

-- F2. Ready-to-send WhatsApp links for every salon that is due soon or late
select s.owner_name, s.owner_phone,
       'https://wa.me/92' || substr(regexp_replace(s.owner_phone, '[^0-9]', '', 'g'), 2) ||
       '?text=' || replace('Assalam o Alaikum ' || s.owner_name || ', your ' || s.display_name ||
       ' subscription is due on ' || to_char(v.paid_until, 'DD Mon YYYY') || '. Please pay to avoid interruption.', ' ', '%20') as whatsapp_link
from v_license_state v join salons s on s.id = v.salon_id
where v.state in ('due_soon', 'grace', 'read_only');

-- F3. Reminder history
select r.sent_at, s.code, r.kind, r.channel, r.message
from reminders_log r join salons s on s.id = r.salon_id order by r.sent_at desc limit 50;

-- F4. Announcement to ALL salons
insert into announcements (title, body, ends_at)
values ('New update', 'Version 1.1 is available. Please restart the app to update.', now() + interval '7 days');

-- F5. Announcement to ONE salon
insert into announcements (title, body, target_salon_id, ends_at)
select 'Payment due', 'Your subscription ends in 3 days.', id, now() + interval '3 days' from salons where code = 'glow';

-- F6. Stop an announcement
update announcements set is_active = false where title = 'New update';


-- =====================================================================
-- G. APP RELEASES
-- =====================================================================

-- G1. Publish a new Windows version (everyone on stable gets it)
insert into app_releases (platform, version, channel, min_required, release_notes, download_url, sha256, rollout_percent)
values ('windows', '1.1.0', 'stable', false, 'Faster checkout, bug fixes.', 'https://example.com/salonpos-1.1.0.msix', 'SHA256-HERE', 100);

-- G2. Roll out slowly (10% of salons first)
update app_releases set rollout_percent = 10 where platform = 'windows' and version = '1.1.0' and channel = 'stable';

-- G3. Force everyone to update (old versions stop working)
update app_releases set min_required = true where platform = 'windows' and version = '1.1.0' and channel = 'stable';

-- G4. Withdraw a bad release
update app_releases set is_active = false where platform = 'windows' and version = '1.1.0';

-- G5. Latest active version per platform and channel
select distinct on (platform, channel) platform, channel, version, min_required, rollout_percent, published_at
from app_releases where is_active order by platform, channel, published_at desc;

-- G6. Which salons run an old version?
select s.code, h.app_version from salon_health h join salons s on s.id = h.salon_id
where h.app_version is distinct from (select version from app_releases where platform = 'windows' and channel = 'stable' and is_active order by published_at desc limit 1);


-- =====================================================================
-- H. SERVICE AND PACKAGE TEMPLATES (you publish, salons copy)
-- =====================================================================

-- H1. Add services to the master list
insert into service_templates (category, name, default_price, duration_minutes, sort_order) values
  ('Hair',   'Haircut',        1000, 45, 1),
  ('Hair',   'Hair Color',     3500, 120, 2),
  ('Hair',   'Blow Dry',        800, 30, 3),
  ('Skin',   'Basic Facial',   2000, 60, 1),
  ('Skin',   'Threading',       150, 10, 2),
  ('Nails',  'Manicure',       1200, 45, 1)
on conflict (category, name) do update set default_price = excluded.default_price;

-- H2. Change a price in the template
update service_templates set default_price = 1200 where category = 'Hair' and name = 'Haircut';

-- H3. Add a package (items refer to service templates)
insert into package_templates (name, description, price, items)
select 'Bridal Basic', 'Hair, facial and manicure', 6000,
       jsonb_agg(jsonb_build_object('service_template_id', id, 'quantity', 1))
from service_templates where name in ('Haircut', 'Basic Facial', 'Manicure')
on conflict (name) do update set price = excluded.price, items = excluded.items;

-- H4. GENERATE the SQL that loads all service templates into a salon's database
--     Copy the single result cell and run it in the SALON project.
select
  'insert into service_categories (name) values ' ||
  (select string_agg(format('(%L)', category), ', ') from (select distinct category from service_templates where is_active) c) ||
  ' on conflict (name) do nothing;' || E'\n' ||
  'insert into services (category_id, name, price, duration_minutes, source) select c.id, v.name, v.price, v.dur, ''admin'' from (values ' ||
  (select string_agg(format('(%L, %L, %s::numeric, %s::int)', category, name, default_price, coalesce(duration_minutes::text, 'null')), ', ')
     from service_templates where is_active) ||
  ') as v(cat, name, price, dur) join service_categories c on c.name = v.cat on conflict (category_id, name) do update set price = excluded.price;'
  as run_this_in_the_salon_project;

-- H5. Log that you pushed templates to a salon
insert into template_pushes (salon_id, template_type, template_id)
select s.id, 'service', t.id from salons s, service_templates t where s.code = 'glow' and t.is_active;


-- =====================================================================
-- I. SUPPORT ACCESS (owner allows you to look at their data for a while)
-- =====================================================================

-- I1. Record that the owner allowed support for 24 hours
insert into support_grants (salon_id, reason, granted_via, expires_at)
select id, 'Sync problem', 'owner phone call', now() + interval '24 hours' from salons where code = 'glow';

-- I2. Is there an active grant?
select has_support_grant((select id from salons where code = 'glow')) as access_allowed;

-- I3. End the grant early
update support_grants set revoked_at = now()
where salon_id = (select id from salons where code = 'glow') and revoked_at is null;

-- I4. Log what you did while you had access
insert into support_access_log (salon_id, action, detail)
select id, 'viewed sync queue', 'checked pending records on PC1' from salons where code = 'glow';


-- =====================================================================
-- J. ADMIN USERS AND AUDIT
-- =====================================================================

-- J1. Add a support / billing person (create their login in Auth first, then use their email)
insert into admin_users (id, full_name, role)
select id, 'Support Person', 'support' from auth.users where email = 'support@yourcompany.com';

-- J2. Disable an admin
update admin_users set is_active = false where id = (select id from auth.users where email = 'support@yourcompany.com');

-- J3. Who changed what (last 50 admin actions)
select at, action, entity, entity_id from admin_audit_log order by at desc limit 50;


-- =====================================================================
-- K. DISCONNECT A SALON
-- =====================================================================

-- K1. Terminate (locks the apps; data stays in the salon's own project)
update salons set status = 'terminated' where code = 'glow';
