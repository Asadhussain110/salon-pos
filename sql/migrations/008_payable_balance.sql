-- FIN-11/12 K5. Recheck after actual inserts, including multi-row requests.
begin;
create or replace function public.check_payable_balance()
returns trigger language plpgsql security definer set search_path = pg_catalog as $$
declare owed numeric; paid numeric;
begin
  if new.expense_id is not null then
    select amount into owed from public.expenses where id=new.expense_id
      and branch_id=new.branch_id and payment_status='unpaid' for no key update;
    select sum(amount) into paid from public.payable_payments where expense_id=new.expense_id;
  else
    select total_amount into owed from public.purchases where id=new.purchase_id
      and branch_id=new.branch_id for no key update;
    select sum(amount) into paid from public.payable_payments where purchase_id=new.purchase_id;
  end if;
  if owed is null or paid > owed then
    raise exception 'Invalid payable or insufficient outstanding balance';
  end if;
  return new;
end $$;
revoke execute on function public.check_payable_balance() from public, anon, authenticated, service_role;
create or replace trigger trg_payable_balance after insert on public.payable_payments
  for each row execute function public.check_payable_balance();
insert into public.schema_migrations(version) values ('008_payable_balance') on conflict do nothing;
commit;
