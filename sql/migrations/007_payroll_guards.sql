-- FIN-10/16/17. Keep existing permissions, limit payroll and serialize recovery.
begin;
do $$
begin
  if not exists (select from pg_policies where schemaname='public' and tablename='expenses'
                 and policyname='owner_payroll') then
    create policy owner_payroll on public.expenses as restrictive for insert to authenticated
      with check (account_code not in ('5300','5310') or public.is_owner());
  end if;
end $$;

-- AFTER INSERT excludes ignored replays. Lock before taking a fresh balance snapshot.
create or replace function public.check_advance_recovery()
returns trigger language plpgsql security definer set search_path = pg_catalog as $$
begin
  perform 1 from public.staff where id=new.staff_id for no key update;
  if (select sum(advance_deducted) from public.salary_payments
      where staff_id=new.staff_id and branch_id=new.branch_id)
     > (select coalesce(sum(amount),0) from public.staff_advances
        where staff_id=new.staff_id and branch_id=new.branch_id) then
    raise exception 'Advance recovery exceeds outstanding advances';
  end if;
  return new;
end $$;
revoke execute on function public.check_advance_recovery() from public, anon, authenticated, service_role;
create or replace trigger trg_advance_recovery after insert on public.salary_payments
  for each row when (new.advance_deducted > 0) execute function public.check_advance_recovery();
insert into public.schema_migrations(version) values ('007_payroll_guards') on conflict do nothing;
commit;
