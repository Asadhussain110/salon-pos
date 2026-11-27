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
exit $LASTEXITCODE
