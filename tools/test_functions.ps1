# Reproducible Deno gate for the local two-PostgREST harness (PowerShell 5.1).
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$psql = $env:SALON_HARNESS_PSQL
if (-not $psql) {
    $pgBin = 'C:\Program Files\PostgreSQL\18\bin'
    if (Test-Path "$pgBin\psql.exe") { $psql = "$pgBin\psql.exe" }
    elseif (Get-Command psql -ErrorAction SilentlyContinue) { $psql = (Get-Command psql).Source }
}
if (-not $psql -or -not (Test-Path $psql)) { throw 'PostgreSQL psql.exe not found; set SALON_HARNESS_PSQL.' }
$psql = (Resolve-Path $psql).Path
foreach ($port in 3000, 3001) {
    try { $response = Invoke-WebRequest -Uri "http://127.0.0.1:$port/" -UseBasicParsing -TimeoutSec 10 }
    catch { throw "harness not running on PostgREST port $port; run tools/harness/setup_harness.ps1 first" }
    if ($response.StatusCode -ne 200) { throw "harness not running: PostgREST port $port returned $($response.StatusCode)" }
}
$env:SALON_HARNESS_PSQL = $psql
$centralFixtureTables = @('activation_codes','admin_users','announcements','app_releases','devices','error_logs','license_payments','licenses','package_templates','plans','reminders_log','salon_health','salon_secrets','salons','service_templates','support_access_log','support_grants','template_pushes')
function Get-CentralFixtureBaseline {
    $query = ($centralFixtureTables | ForEach-Object { "select '$_',count(*),md5(coalesce(string_agg(md5(row_to_json(t)::text),'' order by md5(row_to_json(t)::text)),'')) from public.$_ t" }) -join ' union all '
    $rows = & $psql -U postgres -h 127.0.0.1 -p 5432 -w -d central -At -c $query
    if ($LASTEXITCODE -ne 0) { throw 'Could not read central fixture baseline' }
    $counts = @{}
    foreach ($row in $rows) { $parts = $row -split '\|',3; $counts[$parts[0]] = "$($parts[1])|$($parts[2])" }
    return $counts
}
$centralBefore = Get-CentralFixtureBaseline
$python = "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe"
if (-not (Test-Path $python)) { $python = (Get-Command python -ErrorAction Stop).Source }
& $python "$repoRoot\tools\build_salon_sql.py"
if ($LASTEXITCODE -ne 0) { throw 'Salon SQL build failed' }
$firstBuildHash = (Get-FileHash "$repoRoot\sql\build\02_salon_template.full.sql" -Algorithm SHA256).Hash
& $python "$repoRoot\tools\build_salon_sql.py"
if ($LASTEXITCODE -ne 0 -or (Get-FileHash "$repoRoot\sql\build\02_salon_template.full.sql" -Algorithm SHA256).Hash -ne $firstBuildHash) { throw 'Salon SQL build is not idempotent' }
Write-Output "Salon SQL build twice unchanged: $firstBuildHash"
& deno test --allow-net=127.0.0.1:3000,127.0.0.1:3001 --allow-env=SALON_HARNESS_PSQL --allow-read --allow-run="$psql" `
    "$repoRoot\supabase\functions\shared\mod_test.ts" `
    "$repoRoot\supabase\functions\activate\mod_test.ts" `
    "$repoRoot\supabase\functions\heartbeat\mod_test.ts" `
    "$repoRoot\supabase\functions\create-staff-login\mod_test.ts" `
    "$repoRoot\supabase\functions\templates\mod_test.ts" `
    "$repoRoot\supabase\functions\support-grant\mod_test.ts" `
    "$repoRoot\supabase\functions\e2e\mod_test.ts"
$denoExit = $LASTEXITCODE
if ($denoExit -ne 0) { exit $denoExit }
$centralAfter = Get-CentralFixtureBaseline
$changes = @($centralFixtureTables | Where-Object { $centralBefore[$_] -ne $centralAfter[$_] } | ForEach-Object { "$_=$($centralBefore[$_])->$($centralAfter[$_])" })
if ($changes.Count -ne 0) { throw "Central fixture baseline drift (admin_audit_log excluded): $($changes -join ', ')" }
Write-Output 'Central fixture content baseline unchanged: 18/18 tables (admin_audit_log excluded).'
exit 0
