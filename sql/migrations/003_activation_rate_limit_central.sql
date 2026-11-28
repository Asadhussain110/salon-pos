-- SEC-09 / R4S-3: additive, idempotent, forward-only; CENTRAL ONLY. Human review required before deployment.
create or replace function public.reserve_activation_failure(
  p_message text,
  p_since timestamptz,
  p_limit integer default 10
)
returns boolean
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
  v_count integer;
begin
  if p_since is null or p_limit <> 10
     or p_message !~ '^activation_failed ip_sha256=[a-f0-9]{64}$' then
    raise exception 'invalid activation rate-limit reservation';
  end if;
  perform pg_advisory_xact_lock(hashtextextended(p_message, 9));
  select count(*) into v_count from public.error_logs
   where message = p_message and created_at >= p_since;
  if v_count >= p_limit then
    return false;
  end if;
  insert into public.error_logs(level, message) values ('warning', p_message);
  return true;
end;
$$;
revoke all on function public.reserve_activation_failure(text, timestamptz, integer) from public, anon, authenticated;
grant execute on function public.reserve_activation_failure(text, timestamptz, integer) to service_role;
insert into public.schema_migrations(version)
values ('003_activation_rate_limit_central')
on conflict (version) do nothing;
