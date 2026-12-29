-- FIN-10/12: restricted D4 lookups. Retain base-table RLS and exclude general ledger data.
begin;
create or replace view public.supplier_directory with (security_invoker=true) as
  select id,name,phone,address,notes,is_active from public.suppliers;
create or replace view public.expense_directory with (security_invoker=true) as
  select id,code,name,is_active from public.ledger_accounts
  where type='expense' and not is_system and code ~ '^5[0-9]{3}$';
revoke all on public.supplier_directory, public.expense_directory from public, anon, authenticated;
grant select on public.supplier_directory, public.expense_directory to authenticated;

-- Last linked stock acquisition wins, even with delayed offline delivery.
create index if not exists idx_purchase_items_latest_cost on public.purchase_items(product_id,created_at,id)
  where category='stock' and product_id is not null;
create or replace function public.record_purchase_cost()
returns trigger language plpgsql security definer set search_path = pg_catalog as $$
begin
  perform 1 from public.products where id=new.product_id for no key update;
  if not exists (select 1 from public.purchase_items i
      where i.product_id=new.product_id and i.category='stock'
        and (i.created_at,i.id) > (new.created_at,new.id)) then
    insert into public.product_costs(product_id,cost_price) values (new.product_id,new.unit_cost)
      on conflict(product_id) do update set cost_price=excluded.cost_price;
  end if;
  return new;
end $$;
revoke execute on function public.record_purchase_cost() from public, anon, authenticated, service_role;
create or replace trigger trg_purchase_cost after insert on public.purchase_items
  for each row when (new.category='stock' and new.product_id is not null)
  execute function public.record_purchase_cost();
insert into public.schema_migrations(version) values ('010_money_directories') on conflict do nothing;
notify pgrst, 'reload schema';
commit;
