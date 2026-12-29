-- FIN-14/15. Reuse the staff-readable salon total. Expose only amounts needed for branch arithmetic.
begin;
create or replace view public.salon_dues with (security_barrier=true) as
  select customer_id, dues from public.customer_dues_list(false, null);
create or replace view public.dues_adjustments with (security_barrier=true) as
  select id, customer_id, branch_id, bill_id, amount, synced_at from public.receivable_writeoffs
  where public.can_read() and public.is_staff() and public.can_access_branch(branch_id);
revoke all on public.salon_dues, public.dues_adjustments from public, anon, authenticated;
grant select on public.salon_dues, public.dues_adjustments to authenticated;

-- Migration 005 locks the parent before either insert. Check committed + current rows, never ignored replays.
create or replace function public.check_linked_debt()
returns trigger language plpgsql security definer set search_path = pg_catalog as $$
declare amount_left numeric;
begin
  select b.total - (select coalesce(sum(amount),0) from public.bill_payments where bill_id=b.id and method <> 'credit')
    - (select coalesce(sum(amount),0) from public.receivable_payments where bill_id=b.id)
    - (select coalesce(sum(amount),0) from public.receivable_writeoffs where bill_id=b.id)
    into amount_left from public.bills b
    where b.id=new.bill_id and b.customer_id=new.customer_id and b.branch_id=new.branch_id;
  if amount_left is null or amount_left < 0 then
    raise exception 'Invalid bill or insufficient outstanding balance';
  end if;
  return new;
end $$;
revoke execute on function public.check_linked_debt() from public, anon, authenticated, service_role;
create or replace trigger trg_linked_receipt after insert on public.receivable_payments
  for each row when (new.bill_id is not null) execute function public.check_linked_debt();
create or replace trigger trg_linked_writeoff after insert on public.receivable_writeoffs
  for each row when (new.bill_id is not null) execute function public.check_linked_debt();
insert into public.schema_migrations(version) values ('009_dues') on conflict do nothing;
notify pgrst, 'reload schema';
commit;
