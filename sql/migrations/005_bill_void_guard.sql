-- D6/K9. Serialize a linked receipt or write-off with the status update.
-- Read both tables even when the voiding manager cannot see the write-off.
begin;
create or replace function public.check_bill_void()
returns trigger language plpgsql security definer set search_path = pg_catalog as $$
declare
  bill_status text;
begin
  if tg_table_name = 'bills' then
    if exists (select 1 from public.receivable_payments where bill_id = old.id)
       or exists (select 1 from public.receivable_writeoffs where bill_id = old.id) then
      raise exception 'Cannot void a bill with a dues payment or write-off.';
    end if;
  else
    select status into bill_status from public.bills where id = new.bill_id for update;
    if bill_status = 'void' then
      raise exception 'Cannot settle a void bill.';
    end if;
  end if;
  return new;
end $$;
revoke execute on function public.check_bill_void() from public, anon, authenticated, service_role;

create or replace trigger trg_check_bill_void before update of status on public.bills
  for each row when (old.status = 'completed' and new.status = 'void')
  execute function public.check_bill_void();
create or replace trigger trg_check_payment_bill before insert on public.receivable_payments
  for each row when (new.bill_id is not null) execute function public.check_bill_void();
create or replace trigger trg_check_writeoff_bill before insert on public.receivable_writeoffs
  for each row when (new.bill_id is not null) execute function public.check_bill_void();

insert into public.schema_migrations(version) values ('005_bill_void_guard') on conflict do nothing;
commit;
