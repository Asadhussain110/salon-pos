-- ADM-13 / A45-8: additive, idempotent, forward-only; CENTRAL ONLY. Human review required before deployment.
create or replace function public.create_support_grant_singleton(
  p_salon uuid,
  p_granted_at timestamptz,
  p_expires_at timestamptz
)
returns boolean
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
  if p_salon is null or p_granted_at is null or p_expires_at is null
     or p_expires_at <> p_granted_at + interval '24 hours' then
    raise exception 'invalid support grant';
  end if;
  perform pg_advisory_xact_lock(hashtextextended(p_salon::text, 0));
  if public.has_support_grant(p_salon) then
    return false;
  end if;
  insert into public.support_grants(salon_id, granted_at, expires_at, granted_via)
  values (p_salon, p_granted_at, p_expires_at, 'in-app button');
  return true;
end;
$$;
revoke all on function public.create_support_grant_singleton(uuid, timestamptz, timestamptz) from public, anon, authenticated;
grant execute on function public.create_support_grant_singleton(uuid, timestamptz, timestamptz) to service_role;
insert into public.schema_migrations(version)
values ('001_support_grant_singleton_central')
on conflict (version) do nothing;
