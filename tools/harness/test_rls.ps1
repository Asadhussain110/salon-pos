# test_rls.ps1 — RLS proof over REAL PostgREST (salon instance :3001, DB salon @5433).
# ADR-001 verification: allowed reads, denied reads, denied writes, branch scoping.
# Fixture bills/devices are inserted here and DELETED at the end (seed_salon.sql stays
# exactly the slice-0 fixture list; these are test fixtures, not seeds).
# Exit code 0 = all checks pass, 1 = at least one failure.

$ErrorActionPreference = 'Stop'
$pg   = "C:\Program Files\PostgreSQL\18\bin\psql.exe"
$base = "http://127.0.0.1:3001"
$script:results = @()
$script:fail    = 0

function Invoke-Api {
  param([string]$Method, [string]$Uri, [string]$Token, [string]$Body)
  $headers = @{}
  if ($Token) { $headers["Authorization"] = "Bearer $Token" }
  if ($Body)  { $headers["Content-Type"]  = "application/json" }
  try {
    if ($Body) { $r = Invoke-WebRequest -Uri $Uri -Method $Method -Headers $headers -Body $Body -UseBasicParsing -TimeoutSec 20 }
    else       { $r = Invoke-WebRequest -Uri $Uri -Method $Method -Headers $headers -UseBasicParsing -TimeoutSec 20 }
    return @{ Status = [int]$r.StatusCode; Body = $r.Content }
  } catch {
    $resp = $_.Exception.Response
    if ($resp) {
      $status = [int]$resp.StatusCode
      $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
      return @{ Status = $status; Body = $sr.ReadToEnd() }
    }
    throw
  }
}

function Get-Token {
  param([string]$Email)
  $sql = "select public.test_jwt((select id from auth.users where email = '$Email'), 'authenticated', null)::text;"
  $t = (& $pg -U postgres -h localhost -p 5433 -w -d salon -At -c $sql) -join ""
  return $t.Trim()
}

function Get-RowCount { param([string]$Json)
  if (-not $Json -or $Json -eq 'null') { return 0 }
  return @(($Json | ConvertFrom-Json)).Count
}

function Check {
  param([string]$Name, $Expected, $Actual, [string]$Detail)
  $ok = ($Expected -eq $Actual)
  if (-not $ok) { $script:fail++ }
  $script:results += [pscustomobject]@{
    Test = $Name; Expected = $Expected; Actual = $Actual
    Pass = if ($ok) { 'PASS' } else { 'FAIL' }; Detail = $Detail
  }
}

Write-Output "=== RLS proof: fixtures ==="
$fixture = @"
-- idempotent pre-clean (a previous aborted run leaves residue; bill_no is unique)
delete from public.journal_lines where entry_id in
  (select id from public.journal_entries where bill_id in
    (select id from public.bills where bill_no like '%-RLS0001'));
delete from public.journal_entries where bill_id in
  (select id from public.bills where bill_no like '%-RLS0001');
delete from public.bills where bill_no like '%-RLS0001';
delete from public.devices where id = 'dddddddd-0000-0000-0000-0000000000f1';
delete from public.customers where phone = '03219999999';
-- audit rows from prior runs: ids are gone, so match by row content
delete from public.audit_log where
   (table_name = 'bills'     and (old_data->>'bill_no' like '%-RLS0001' or new_data->>'bill_no' like '%-RLS0001'))
or (table_name = 'customers' and (old_data->>'phone'   = '03219999999' or new_data->>'phone'   = '03219999999'))
or (table_name = 'devices'   and (old_data->>'id'      = 'dddddddd-0000-0000-0000-0000000000f1' or new_data->>'id' = 'dddddddd-0000-0000-0000-0000000000f1'));

insert into public.devices (id, branch_id, name, bill_prefix, is_main_till_pc)
  values ('dddddddd-0000-0000-0000-0000000000f1',
          (select id from public.branches where name = 'Gulberg Branch'),
          'Gulberg fixture PC', 'G1', false);
insert into public.bills (bill_no, branch_id, device_id, subtotal, total)
  values ('D1-RLS0001', (select id from public.branches where name = 'Main Branch'),
          'dddddddd-0000-0000-0000-000000000001', 1500, 1500),
         ('D2-RLS0001', (select id from public.branches where name = 'Main Branch'),
          'dddddddd-0000-0000-0000-000000000002', 850, 850),
         ('G1-RLS0001', (select id from public.branches where name = 'Gulberg Branch'),
          'dddddddd-0000-0000-0000-0000000000f1', 4500, 4500);
"@
$fsql = "$env:TEMP\rls_fixture.sql"
Set-Content -Path $fsql -Value $fixture -Encoding ASCII
& $pg -U postgres -h localhost -p 5433 -w -d salon -v ON_ERROR_STOP=1 -f $fsql 2>&1 | ForEach-Object { "  $_" }
if ($LASTEXITCODE -ne 0) { Write-Output "FIXTURE FAILED - aborting"; exit 1 }

Write-Output "=== RLS proof: tokens ==="
$owner   = Get-Token 'owner@glow.test'
$mgrA    = Get-Token 'mgr.a@glow.test'
$mgrB    = Get-Token 'mgr.b@glow.test'
$helper1 = Get-Token 'helper.1@glow.test'
Write-Output ("  owner token len=" + $owner.Length + ", helper token len=" + $helper1.Length)

Write-Output "=== RLS proof: checks ==="

# 1. Owner sees all branches / full staff directory / all staff_private / all bills
$r = Invoke-Api 'GET' "$base/branches" $owner;              Check 'owner sees 2 branches'          2 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/staff" $owner;                 Check 'owner sees 6 staff'             6 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/staff_private" $owner;         Check 'owner sees 6 staff_private'     6 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/bills" $owner;                 Check 'owner sees 3 bills (all)'       3 (Get-RowCount $r.Body) ("HTTP $($r.Status)")

# 2. Manager branch visibility
$r = Invoke-Api 'GET' "$base/staff_branches" $mgrA;         Check 'mgrA sees all 6 staff_branches' 6 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/bills" $mgrB;                  Check 'mgrB sees only Gulberg bill'    1 (Get-RowCount $r.Body) ("HTTP $($r.Status)")

# 3. Helper: branch-scoped reads and owner-only tables hidden
$r = Invoke-Api 'GET' "$base/branches" $helper1;            Check 'helper1 sees 1 branch (Main)'   1 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/bills" $helper1;               Check 'helper1 sees 2 Main bills only' 2 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/staff_branches" $helper1;      Check 'helper1 sees own mapping only'  1 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/journal_entries" $helper1;     Check 'helper1 sees 0 journal_entries' 0 (Get-RowCount $r.Body) ("HTTP $($r.Status)")
$r = Invoke-Api 'GET' "$base/staff_private" $helper1;       Check 'helper1 sees 0 staff_private'   0 (Get-RowCount $r.Body) ("HTTP $($r.Status)")

# 4. Helper denied owner-only write (RLS with check -> 403)
$r = Invoke-Api 'POST' "$base/commission_rules" $helper1 '{"rate_pct": 10}'
Check 'helper1 POST commission_rules denied (403)' 403 $r.Status ($r.Body.Substring(0, [Math]::Min(120, $r.Body.Length)))

# 5. Helper allowed write (customers: all staff create -> 201)
$r = Invoke-Api 'POST' "$base/customers" $helper1 '{"phone": "03219999999", "full_name": "RLS Fixture"}'
Check 'helper1 POST customers allowed (201)' 201 $r.Status ''

# 6. Anonymous (no token) sees nothing
$r = Invoke-Api 'GET' "$base/bills" $null;                  Check 'anon sees 0 bills'              0 (Get-RowCount $r.Body) ("HTTP $($r.Status)")

Write-Output ""
$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Output
Write-Output ("SUMMARY: " + ($results | Where-Object Pass -eq 'PASS').Count + " passed, " + $script:fail + " failed")

if ($script:fail -gt 0) { $rc = 1 } else { $rc = 0 }

Write-Output "=== RLS proof: cleanup ==="
$cleanup = @"
begin;
-- capture every fixture entity id (incl. journal rows) BEFORE deleting,
-- so all audit_log rows written by SECURITY DEFINER audit triggers
-- (insert AND delete actions) can be purged afterwards
create temp table fixture_ids as
  select id::text as rid from public.bills where bill_no like '%-RLS0001'
  union all select id::text from public.customers where phone = '03219999999'
  union all select id::text from public.journal_entries where bill_id in
    (select id from public.bills where bill_no like '%-RLS0001')
  union all select id::text from public.journal_lines where entry_id in
    (select id from public.journal_entries where bill_id in
      (select id from public.bills where bill_no like '%-RLS0001'));
insert into fixture_ids select 'dddddddd-0000-0000-0000-0000000000f1';

delete from public.journal_lines where entry_id in
  (select id from public.journal_entries where bill_id in
    (select id from public.bills where bill_no like '%-RLS0001'));
delete from public.journal_entries where bill_id in
  (select id from public.bills where bill_no like '%-RLS0001');
delete from public.bills where bill_no like '%-RLS0001';
delete from public.devices where id = 'dddddddd-0000-0000-0000-0000000000f1';
delete from public.customers where phone = '03219999999';
delete from public.audit_log where record_id in (select rid from fixture_ids);
commit;
select (select count(*) from public.bills) as bills_left,
       (select count(*) from public.customers) as customers_left,
       (select count(*) from public.devices) as devices_left,
       (select count(*) from public.journal_entries where bill_id is not null) as journal_rows_left,
       (select count(*) from public.audit_log where record_id in (select rid from fixture_ids)) as fixture_audit_left;
"@
$csql = "$env:TEMP\rls_cleanup.sql"
Set-Content -Path $csql -Value $cleanup -Encoding ASCII
& $pg -U postgres -h localhost -p 5433 -w -d salon -v ON_ERROR_STOP=1 -f $csql 2>&1 | ForEach-Object { "  $_" }

exit $rc
