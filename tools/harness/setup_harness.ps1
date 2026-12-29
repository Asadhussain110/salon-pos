# setup_harness.ps1 - One-shot, idempotent bootstrap of the local test harness (ADR-001).
# Reproduces from a fresh machine:
#   central DB on the existing Postgres service (5432)
#   salon DB  on a dedicated harness cluster (5433, trust auth, %LOCALAPPDATA%\salon-harness)
#   schema load (shim -> 01/02), seed fixtures, PostgREST configs + instances (3000/3001)
# Prerequisites (documented in docs/ADR/001-test-harness.md):
#   - Postgres 18 installed (EDB) with psql/pg_ctl/initdb in its bin dir
#   - postgrest.exe + libpq.dll/libssl-3-x64.dll/libcrypto-3-x64.dll/libintl-9.dll in
#     %LOCALAPPDATA%\salon-harness\pgrst (see ADR-001 "DLL requirements")
#   - central cluster's pg_hba.conf has loopback trust lines (see ADR-001 "pg_hba note")

$ErrorActionPreference = 'Stop'
# NOTICE lines are normal idempotent DDL chatter; keep them out of the error stream.
$env:PGOPTIONS = '-c client_min_messages=warning'
$pgBin = 'C:\Program Files\PostgreSQL\18\bin'
if (-not (Test-Path "$pgBin\psql.exe")) { $pgBin = (Get-Item (Get-Command psql).Source).DirectoryName }
$psql  = "$pgBin\psql.exe"
$pgctl = "$pgBin\pg_ctl.exe"
$initdb = "$pgBin\initdb.exe"
$harness = "$env:LOCALAPPDATA\salon-harness"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$secret = 'test-jwt-secret-change-in-production'   # test-only; must match ADR-001 + shim

# 0. Harness and migration SQL files must never start with a UTF-8 BOM: psql fails on it with a
#    cryptic syntax error whenever client_encoding is single-byte. Fail fast with
#    a clear message; Get-SqlLoadPath strips defensively as a safety net only.
foreach ($sqlFile in @((Get-ChildItem "$PSScriptRoot\*.sql") + (Get-ChildItem "$repoRoot\sql\migrations\*.sql"))) {
    $head = [System.IO.File]::ReadAllBytes($sqlFile.FullName)
    if ($head.Length -ge 3 -and $head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF) {
        throw "UTF-8 BOM at start of $($sqlFile.FullName). Re-save without BOM (PS 5.1: [System.IO.File]::WriteAllText with UTF8Encoding(`$false)); 'Set-Content -Encoding UTF8' writes one."
    }
}

function Get-SqlLoadPath {
    # Defensively strip a leading UTF-8 BOM before psql loads a .sql file:
    # with a single-byte client_encoding (e.g. WIN1252) psql sends the BOM bytes
    # to the server as "ï»¿" and fails with a cryptic syntax error on the first
    # statement (reproduced 2026-11-27, exit 3). /sql/01..04 are hash-locked and
    # must never be edited, so the strip writes a BOM-free temp copy instead.
    param([string]$File)
    $bytes = [System.IO.File]::ReadAllBytes($File)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        Write-Warning "UTF-8 BOM stripped from $File (re-save without BOM; PowerShell 5.1 Set-Content -Encoding UTF8 writes one)"
        $data = if ($bytes.Length -gt 3) { $bytes[3..($bytes.Length - 1)] } else { ,@() }
        $stripped = Join-Path $env:TEMP ("salon-harness-" + [guid]::NewGuid().ToString("N") + ".sql")
        [System.IO.File]::WriteAllBytes($stripped, [byte[]]$data)
        return $stripped
    }
    return $File
}

function Invoke-Psql {
    param([string]$Port, [string]$Db, [string]$File)
    $loadPath = Get-SqlLoadPath $File
    try {
        $previousPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & $psql -U postgres -h localhost -p $Port -w -d $Db -v ON_ERROR_STOP=1 -f $loadPath 2>&1
            $psqlExit = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $previousPreference
        }
        if ($psqlExit -ne 0) { throw "psql failed: $File on port $Port db $Db" }
    } finally {
        if ($loadPath -ne $File) { Remove-Item -LiteralPath $loadPath -Force -ErrorAction SilentlyContinue }
    }
}

function Wait-SalonReady {
    param([int]$Attempts = 1)
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        for ($attempt = 0; $attempt -lt $Attempts; $attempt++) {
            $null = & $psql -U postgres -h localhost -p 5433 -w -d postgres -At -c 'select 1;' 2> "$harness\salon-psql.err.log"
            if ($LASTEXITCODE -eq 0) { return $true }
            Start-Sleep -Milliseconds 500
        }
        return $false
    } finally {
        $ErrorActionPreference = $previous
    }
}

# 1. Central database (on the existing service at 5432)
$exists = & $psql -U postgres -h localhost -w -d postgres -At -c "select 1 from pg_database where datname = 'central';"
if (-not $exists) { & $psql -U postgres -h localhost -w -d postgres -c 'CREATE DATABASE central;' | Out-Null }
Invoke-Psql 5432 central "$repoRoot\tools\harness\supabase_shim.sql"
$centralLoaded = & $psql -U postgres -h localhost -w -d central -At -c "select 1 from information_schema.tables where table_schema = 'public' and table_name = 'admin_users';"
if (-not $centralLoaded) { Invoke-Psql 5432 central "$repoRoot\sql\01_admin_control.sql" } else { Write-Output 'central schema already loaded - skipping 01' }

# 2. Salon cluster (5433, dedicated, trust auth)
$salonData = "$harness\salon-db"
if (-not (Test-Path "$salonData\PG_VERSION")) {
    New-Item -ItemType Directory -Force -Path $harness | Out-Null
    & $initdb -D $salonData -U postgres -A trust -E UTF8 | Out-Null
}
$salonUp = Wait-SalonReady -Attempts 1
if (-not $salonUp) {
    # R5-15: a cluster that is still recovering from an interrupted shutdown can
    # take longer than the probe. If its postmaster is alive, wait for it instead
    # of starting a second postgres on the same data directory (which corrupts
    # the log/recovery cycle and makes the harness flap).
    $postmaster = "$salonData\postmaster.pid"
    $starting = $false
    if (Test-Path $postmaster) {
        $firstLine = Get-Content $postmaster -TotalCount 1 -ErrorAction SilentlyContinue
        $process = if ($firstLine -match '^\d+$') { Get-Process -Id ([int]$firstLine) -ErrorAction SilentlyContinue } else { $null }
        $starting = $process -and $process.ProcessName -eq 'postgres'
    }
    if ($starting) {
        $salonUp = Wait-SalonReady -Attempts 180
        if (-not $salonUp) { throw "salon cluster postmaster is running but port 5433 is not accepting connections" }
    }
}
if (-not $salonUp) {
    # R5-15: pg_ctl writes "another server might be running" to stderr on a warm
    # harness. Under EAP=Stop that becomes a terminating NativeCommandError when
    # the caller captures output. Start-Process redirects both native streams to
    # files, so no ErrorRecord enters PowerShell and no captured pipe can be
    # inherited by the detached postgres child.
    $pgArgs = "-D `"$salonData`" -l `"$salonData\postgres.log`" -o `"-p 5433`" start"
    $pg = Start-Process -FilePath $pgctl -ArgumentList $pgArgs -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput "$salonData\pg_ctl.out.log" -RedirectStandardError "$salonData\pg_ctl.err.log"
    # Start-Process -Wait also waits for descendants (postgres); wait only for pg_ctl.
    while (-not $pg.HasExited) { Start-Sleep -Milliseconds 250 }
    $salonUp = Wait-SalonReady -Attempts 180
    if (-not $salonUp) { throw "salon cluster did not come up on 5433" }
}
$exists = & $psql -U postgres -h localhost -p 5433 -w -d postgres -At -c "select 1 from pg_database where datname = 'salon';"
if (-not $exists) { & $psql -U postgres -h localhost -p 5433 -w -d postgres -c 'CREATE DATABASE salon;' | Out-Null }
Invoke-Psql 5433 salon "$repoRoot\tools\harness\supabase_shim.sql"
$salonLoaded = & $psql -U postgres -h localhost -p 5433 -w -d salon -At -c "select 1 from information_schema.tables where table_schema = 'public' and table_name = 'staff';"
if (-not $salonLoaded) {
    Invoke-Psql 5433 salon "$repoRoot\sql\02_salon_template.sql"
    Invoke-Psql 5433 salon "$repoRoot\tools\harness\seed_salon.sql"
} else {
    Write-Output 'salon schema already loaded - skipping 02 and seed'
}

Invoke-Psql 5433 salon "$repoRoot\sql\migrations\000_schema_migrations.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\005_bill_void_guard.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\006_helper_payout_guard.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\007_payroll_guards.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\008_payable_balance.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\009_dues.sql"
Invoke-Psql 5433 salon "$repoRoot\sql\migrations\010_money_directories.sql"

# 3. PostgREST configs (never committed - generated here)
foreach ($inst in @(
    @{ Conf = "$harness\central.conf"; Port = 5432; Db = 'central'; ApiPort = 3000 },
    @{ Conf = "$harness\salon.conf";   Port = 5433; Db = 'salon';   ApiPort = 3001 })) {
    @"
db-uri = "postgres://authenticator@localhost:$($inst.Port)/$($inst.Db)"
db-schemas = "public"
db-anon-role = "anon"
db-authenticated-role = "authenticated"
jwt-secret = "$secret"
server-host = "127.0.0.1"
server-port = $($inst.ApiPort)
"@ | Set-Content -Path $inst.Conf -Encoding ASCII
}

# 4. PostgREST instances (start only when that config's process is not running)
function Test-PostgrestRunning([string]$Name) {
    $pattern = [regex]::Escape("$Name.conf")
    [bool](Get-CimInstance Win32_Process -Filter "Name='postgrest.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match $pattern })
}
foreach ($inst in @(
    @{ Name = 'central'; ApiPort = 3000 },
    @{ Name = 'salon';   ApiPort = 3001 })) {
    if (-not (Test-PostgrestRunning $inst.Name)) {
        Start-Process -FilePath "$harness\pgrst\postgrest.exe" -ArgumentList "$($inst.Name).conf" `
            -WorkingDirectory $harness -WindowStyle Hidden `
            -RedirectStandardOutput "$harness\pgrst-$($inst.Name).log" `
            -RedirectStandardError  "$harness\pgrst-$($inst.Name).err.log"
    }
}

# 5. Health checks (retry each for up to 30 seconds before reporting FAILED)
$failed = $false
foreach ($p in 3000, 3001) {
    $deadline = (Get-Date).AddSeconds(30)
    $status = $null
    $lastError = $null
    do {
        try {
            $r = Invoke-WebRequest -Uri "http://127.0.0.1:$p/" -UseBasicParsing -TimeoutSec 5
            if ($r.StatusCode -eq 200) { $status = $r.StatusCode; break }
            $lastError = "HTTP $($r.StatusCode)"
        } catch { $lastError = $_.Exception.Message }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    if ($status) { Write-Output "PostgREST :$p -> HTTP $status" }
    else { Write-Output "PostgREST :$p -> FAILED after 30s: $lastError"; $failed = $true }
}
if ($failed) { exit 1 }
Write-Output 'Harness setup complete. Next: run tools\harness\test_rls.ps1'
