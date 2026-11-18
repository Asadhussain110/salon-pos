# check_sql_hashes.ps1 - Verifies SHA256SUMS for 01-04 SQL files
# Exit code: 0 = OK, 1 = mismatch or missing
# The expected file SET is asserted: removing a line from SHA256SUMS fails the gate
# (fail-closed, not fail-open).

param(
    [string]$SumsFile = "sql\SHA256SUMS"
)

$expectedFiles = @(
    "sql/01_admin_control.sql",
    "sql/02_salon_template.sql",
    "sql/03_admin_queries.sql",
    "sql/04_salon_queries.sql",
    "docs/MASTER_PROMPT.md"
)

if (-not (Test-Path $SumsFile)) {
    Write-Error "SHA256SUMS file not found: $SumsFile"
    exit 1
}

$lines = Get-Content $SumsFile | Where-Object { $_ -match "^\s*[a-f0-9]{64}\s+" }
$covered = @{}
foreach ($line in $lines) {
    $parts = $line -split "\s+", 2
    $covered[$parts[1].Trim()] = $true
}
$missingEntries = $expectedFiles | Where-Object { -not $covered.ContainsKey($_) }
if ($missingEntries.Count -gt 0) {
    Write-Error "SHA256SUMS is missing required entries (fail-closed): $($missingEntries -join ', ')"
    exit 1
}
$allOk = $true
# All paths in SHA256SUMS are repo-root relative (e.g. sql/01..., docs/MASTER_PROMPT.md)
$repoRoot = (Get-Location).Path

foreach ($line in $lines) {
    $parts = $line -split "\s+", 2
    $expectedHash = $parts[0].ToLower()
    $filePath = $parts[1].Trim()
    $fullPath = Join-Path $repoRoot ($filePath -replace "/", "\")
    
    if (-not (Test-Path $fullPath)) {
        Write-Error "Missing file: $filePath (looked at $fullPath)"
        $allOk = $false
        continue
    }
    
    $actualHash = (Get-FileHash $fullPath -Algorithm SHA256).Hash.ToLower()
    if ($actualHash -ne $expectedHash) {
        Write-Error "Hash mismatch for $filePath"
        Write-Error "  Expected: $expectedHash"
        Write-Error "  Actual:   $actualHash"
        $allOk = $false
    } else {
        Write-Host "OK: $filePath"
    }
}

if ($allOk) {
    Write-Host "All SQL file hashes verified."
    exit 0
} else {
    Write-Error "SHA256SUMS verification FAILED"
    exit 1
}
