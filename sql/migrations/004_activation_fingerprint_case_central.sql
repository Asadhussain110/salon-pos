-- LIC-01/LIC-10 / R4C-3: additive, idempotent, forward-only; CENTRAL ONLY.
-- Human review required before deployment. Match legacy hexadecimal fingerprints case-insensitively.
create or replace function public.prepare_activation_code(
  p_code text,
  p_machine_fingerprint text
)
returns table (r_salon_id uuid, r_device_id uuid)
language plpgsql
security definer
set search_path = public, extensions, pg_temp
as $$
declare
  v_code public.activation_codes%rowtype;
  v_dev public.devices%rowtype;
begin
  select * into v_code from public.activation_codes
   where code_hash = encode(digest(upper(trim(p_code)), 'sha256'), 'hex');
  if not found or (v_code.used_at is null and v_code.expires_at < now()) then
    raise exception 'invalid or expired code';
  end if;

  if v_code.used_at is not null then
    if v_code.used_at < now() - interval '15 minutes' or v_code.used_by_device is null then
      raise exception 'invalid or expired code';
    end if;
    select * into v_dev from public.devices
     where id = v_code.used_by_device and salon_id = v_code.salon_id
       and lower(machine_fingerprint) = lower(p_machine_fingerprint) and not is_revoked;
    if not found then
      raise exception 'invalid or expired code';
    end if;
    return query select v_code.salon_id, v_dev.id;
    return;
  end if;

  if exists (select 1 from public.devices d
              where d.salon_id = v_code.salon_id
                and lower(d.machine_fingerprint) = lower(p_machine_fingerprint)
                and d.is_revoked) then
    raise exception 'invalid or expired code';
  end if;
  select * into v_dev from public.devices
   where salon_id = v_code.salon_id and lower(machine_fingerprint) = lower(p_machine_fingerprint)
     and not is_revoked
   order by id limit 1;
  return query select v_code.salon_id, case when found then v_dev.id else null end;
end;
$$;

create or replace function public.redeem_activation_code_v2(
  p_code text,
  p_device_id uuid,
  p_device_name text,
  p_machine_fingerprint text,
  p_platform text default 'windows'
)
returns table (r_salon_id uuid, r_device_id uuid)
language plpgsql
security definer
set search_path = public, extensions, pg_temp
as $$
declare
  v_code public.activation_codes%rowtype;
  v_dev public.devices%rowtype;
  v_max int;
  v_count int;
begin
  select * into v_code from public.activation_codes
   where code_hash = encode(digest(upper(trim(p_code)), 'sha256'), 'hex')
   for update;
  if not found then
    raise exception 'invalid or expired code';
  end if;

  if v_code.used_at is not null then
    if v_code.used_at < now() - interval '15 minutes' or v_code.used_by_device is null then
      raise exception 'invalid or expired code';
    end if;
    select * into v_dev from public.devices
     where id = v_code.used_by_device and salon_id = v_code.salon_id
       and lower(machine_fingerprint) = lower(p_machine_fingerprint) and not is_revoked;
    if not found then
      raise exception 'invalid or expired code';
    end if;
    return query select v_code.salon_id, v_dev.id;
    return;
  end if;
  if v_code.expires_at < now() then
    raise exception 'invalid or expired code';
  end if;

  perform pg_advisory_xact_lock(hashtextextended(v_code.salon_id::text, 0));
  if exists (select 1 from public.devices d
              where d.salon_id = v_code.salon_id
                and lower(d.machine_fingerprint) = lower(p_machine_fingerprint)
                and d.is_revoked) then
    raise exception 'invalid or expired code';
  end if;
  select * into v_dev from public.devices
   where salon_id = v_code.salon_id and lower(machine_fingerprint) = lower(p_machine_fingerprint)
     and not is_revoked
   order by id limit 1
   for update;

  if not found then
    select v.max_devices into v_max from public.v_license_state v where v.salon_id = v_code.salon_id;
    select count(*) into v_count from public.devices d
     where d.salon_id = v_code.salon_id and not d.is_revoked;
    if v_max is not null and v_count >= v_max then
      raise exception 'device limit reached';
    end if;
    insert into public.devices(id, salon_id, name, machine_fingerprint, platform)
    values (p_device_id, v_code.salon_id, p_device_name, p_machine_fingerprint, p_platform)
    returning * into v_dev;
  else
    update public.devices set name = p_device_name, platform = p_platform
     where id = v_dev.id returning * into v_dev;
  end if;

  update public.activation_codes set used_at = now(), used_by_device = v_dev.id where id = v_code.id;
  return query select v_code.salon_id, v_dev.id;
end;
$$;

revoke all on function public.prepare_activation_code(text, text) from public, anon, authenticated;
revoke all on function public.redeem_activation_code_v2(text, uuid, text, text, text) from public, anon, authenticated;
grant execute on function public.prepare_activation_code(text, text) to service_role;
grant execute on function public.redeem_activation_code_v2(text, uuid, text, text, text) to service_role;
insert into public.schema_migrations(version)
values ('004_activation_fingerprint_case_central')
on conflict (version) do nothing;
