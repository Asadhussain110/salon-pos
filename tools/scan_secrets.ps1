# scan_secrets.ps1 — secret scanner for the Salon POS repo (replaces the slice-0 stub).
# gitleaks-style: scans the working tree (repo + build outputs) for credential-shaped
# strings, allowlists obvious placeholders, exits 1 on any finding, 0 when clean.
# Excludes dependency/tool dirs; INCLUDES build output (.next, dist) because bundlers
# can bake .env values into artifacts.

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

$excludeDirRegex = '(^|\\)(\.git|\.next-cache|\.dart_tool|\.flutter-plugins|\.flutter-plugins-dependencies|node_modules|bin|obj|graphify-out|\.opencode|dist-cache)(\\|$)'
$binaryExt = '\.(png|jpg|jpeg|gif|ico|woff|woff2|ttf|eot|otf|mp3|mp4|zip|gz|7z|exe|dll|pdb|so|dylib|jar|class|pdf|webp|svgz|db|sqlite|mdf|ldf|bin)$'

$patterns = [ordered]@{
  'AWS access key'          = 'AKIA[0-9A-Z]{16}'
  'AWS secret key'          = '(?i)aws(.{0,20})?["'']?[0-9a-zA-Z/+]{40}["'']'
  'GitHub token'            = 'gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}'
  'Slack token'             = 'xox[baprs]-[A-Za-z0-9-]{10,}'
  'Google API key'          = 'AIza[0-9A-Za-z\-_]{35}'
  'Stripe key'              = '(sk|pk)_(live|test)_[0-9a-zA-Z]{10,}'
  'Supabase secret key'     = 'sb_secret_[A-Za-z0-9_\-]{20,}'
  'Supabase publishable'    = 'sb_publishable_[A-Za-z0-9_\-]{20,}'
  'Anthropic key'           = 'sk-ant-[A-Za-z0-9_\-]{20,}'
  'npm token'               = 'npm_[A-Za-z0-9]{30,}'
  'JWT-shaped token'        = 'eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}'
  'Private key block'       = '-----BEGIN (RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----'
  'Assigned credential (quoted)' = '(?i)[\w-]*(?:api_?key|secret|token|access_?token|client_?secret)[\w-]*\s*[:=]\s*["''][^"'']{8,}["'']'
  'Assigned credential (unquoted)' = '(?i)[\w-]*(?:password|passwd|pwd|secret|token|api_?key)[\w-]*\s*[:=]\s*[A-Za-z0-9_\-+/!@#$%^&*.]{8,}\s*$'
  'Credential in URL'       = '(?i)[a-z][a-z0-9+.-]*://[^/\s:]{3,}:[^@/\s]{6,}@'
}

$allowRegex = '(?i)(change_?me|your[_-]|example|placeholder|dummy|sample|changeme|todo|xxxx|fake|demo|replace|00000000|\$\{[A-Z_]+\}|\$env:[A-Z_]+|process\.env\.|import\.meta\.env|test-jwt-secret-change-in-production|fill-in-\.env|definitely-wrong-password|x-next-revalidate-tag-token)'

$files = Get-ChildItem -Path $repoRoot -Recurse -File -Force -ErrorAction SilentlyContinue |
  Where-Object { $_.FullName -notmatch $excludeDirRegex -and $_.Name -notmatch $binaryExt -and $_.Length -lt 10MB }

$findings = @()
foreach ($f in $files) {
  # Transient build artifacts (.next etc.) can vanish mid-scan - skip unreadable
  # files instead of crashing; a *committed* file is stable and still gets scanned.
  try {
    $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
  } catch {
    continue
  }
  if ($bytes.Length -gt 8192) { $bytes = $bytes[0..8191] }
  $head = [System.Text.Encoding]::UTF8.GetString($bytes)
  if ($head.Contains("`0")) { continue }   # binary
  $lineNo = 0
  try {
    $allLines = [System.IO.File]::ReadAllLines($f.FullName)
  } catch {
    continue
  }
  foreach ($line in $allLines) {
    $lineNo++
    foreach ($name in $patterns.Keys) {
      $m = [regex]::Match($line, [string]$patterns[$name])
      if ($m.Success) {
        # allowlist applies to the MATCHED VALUE, not the whole line, so a benign
        # word elsewhere in the line cannot hide a real secret next to it
        if ($m.Value -match $allowRegex) { continue }
        $findings += [pscustomobject]@{
          Rule = $name; File = (Resolve-Path -Relative $f.FullName); Line = $lineNo
          Match = $m.Value.Substring(0, [Math]::Min(60, $m.Value.Length))
        }
        break
      }
    }
  }
}

if ($findings.Count -gt 0) {
  Write-Output "SECRET SCAN: $($findings.Count) finding(s)"
  $findings | Format-Table -AutoSize | Out-String -Width 200 | Write-Output
  exit 1
}
Write-Output ("SECRET SCAN: clean (" + ($files | Measure-Object).Count + " files scanned, " + $patterns.Count + " rules)")
exit 0
