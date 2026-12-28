-- FIN-09 / K3. Preserve the original cash, branch and licence checks.
begin;
do $$
begin
  if not exists (select from pg_policies where schemaname = 'public'
      and tablename = 'expenses' and policyname = 'helper_payout_guard') then
    create policy helper_payout_guard on public.expenses as restrictive
      for insert to authenticated with check (
        public.is_mgr() or (created_by = public.my_staff_id()
          and account_code in ('5200','5400','5500','5600','5700')));
  end if;
end $$;
insert into public.schema_migrations(version) values ('006_helper_payout_guard') on conflict do nothing;
commit;
