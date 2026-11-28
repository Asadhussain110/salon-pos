# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions + central migrations 000/001/002/003 | in_progress (independent re-check required; no slice-4 tag) | 13 | 2026-11-28 |
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | todo | 0 | - |
| 6 | Desktop checkout, sharing, printing, drawer, barcode, hardware adapters | todo | 0 | - |
| 7 | Desktop till (open/close/approve, top-up, withdrawal, multi-PC late records) | todo | 0 | - |
| 8 | Desktop money screens (payouts, expenses, payables, suppliers/purchases, dues, write-off, advances, salary/commission, void) | todo | 0 | - |
| 9 | Desktop staff, commission rules, schedules, leaves, PIN/fingerprint attendance, enrolment | todo | 0 | - |
| 10 | Desktop owner reports + data export | todo | 0 | - |
| 11 | Desktop backup/restore, auto-update client | todo | 0 | - |
| 12 | Admin portal | todo | 0 | - |
| 13 | Mobile app | todo | 0 | - |
| 14 | Hardening (E1-E8, perf, a11y, installer, docs) | todo | 0 | - |

## Iteration Counter
- Total iterations used: 34
- Budget: 100
- Slice 4 actual: 13 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c). Slice 5 has not started.

## Requirement Coverage (trace.py output, 2026-11-28, remediation 4.8)
- Total REQ IDs: 131
- Covered by automated test names/tags: 51
- Covered by manual test: 0
- Uncovered: 80 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-28, see CRITIC_LOG.md)
| Severity | Open | Closed in remediation 4.8 |
|----------|------|---------------------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | R4S-1 activation stranding |
| MEDIUM | 4 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14; X3-7 slice 5) | R4S-2/R4S-3/R4S-4/R4S-5/R4S-6/R4S-8/R4S-10/R4S-11 |
| LOW/MINOR | 18 (F10; F11; F27; F28; F30; F36; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5/12) | R4S-9/R4S-12/R4S-13/R4S-14 + R4R-1/R4R-3 |
| UNTRIAGED | R4-V1..R4-V3 (old details/reproductions absent; owner slice-4 DeepSeek re-check) | none |

## Last Verification Summary (2026-11-28, remediation 4.8a/b/c)
- R4S-1: configuration and signing precede redemption; 15-minute same-code/same-fingerprint recovery returns the same device with a fresh token; different fingerprints and expired retry windows refuse generically (ADR-010, central migration 002).
- R4S-5/R4S-6: per-salon advisory lock makes device count+insert atomic; revoked fingerprints never clear portal revocation. Reviewer probes were RED before fixes and GREEN afterward.
- SEC-09: migration 003 atomically reserves failures; 20 parallel failures produce ten 400/ten 429/ten rows. IPv4, mapped IPv6 and equivalent IPv6 share canonical buckets; rightmost proxy-appended XFF is used; infrastructure failures are 500 with count-only fallback logs.
- R4S-2/R4S-8/R4S-9/R4S-11/R4S-12/R4S-13/R4S-14 fixed as logged. R4S-7 remains owned by slices 5/12; R4R-2 by slice 14; R4-V1..V3 require the missing source findings.
- Required mutation checks: each reverted R4S-1/R4S-5/R4S-6 fix made its matching probe FAIL; sources were restored in `finally`.
- Restored Deno: **42/42 three times** (17/17/19 s), zero failures. Full .NET: **281/281** (1 m 24 s), zero skips. Baseline was Deno 33/33 and .NET 281/281.
- Harness BOM probe in `sql/migrations` exited 1 before DB work; normal setup exited 0 with both PostgREST ports 200. Secret scan clean **479 files/15 rules**; SQL/master hashes OK; salon build includes only migration 000.
- Graphify rebuilt: **2428 nodes, 6196 edges, 137 communities**. One pre-existing mobile Linux header parser warning; no slice-4 source parse failure.
- Code+tests: 4.8a 133/23, 4.8b 119/24, 4.8c 115/52 added/removed lines; **367/99 total**, each below the ~400-line iteration cap (SQL/docs/evidence excluded).
- Central migrations 002/003 are additive/idempotent/forward-only, applied twice only locally and listed HUMAN REVIEW REQUIRED in SQL_CHANGE_REQUESTS.md. No `/sql/01..04`, master prompt, `global.json`, `Directory.Build.props` or tag changed; `opencode.json` remains uncommitted.
- NOT VERIFIED: real Supabase/GoTrue/Edge deployment, real ingress XFF behavior, production v1-secret re-encryption, desktop/portal UI. Slice 4 is not tagged pending independent re-check.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2428 nodes, 6196 edges, 137 communities (2026-11-28, remediation 4.8). `graphify-out/` is gitignored.

## NEXT ACTION
independent re-check of R4S-1..R4S-6 by DeepSeek, then tag slice-4-done once

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md remediation 4.8 and TEST_EVIDENCE.md final section. Run no test concurrently with another session.
2. The exact NEXT ACTION is above: independent DeepSeek re-check of R4S-1..R4S-6, not slice 5. Create `slice-4-done` only once that re-check and master-prompt 4.1 approve it; never move an existing tag.
3. Reviewer must also obtain/record the missing R4-V1..R4-V3 source details before those untriaged IDs can be dispositioned honestly.
4. Deno command: `& .\tools\test_functions.ps1` (currently 42); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 281). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
5. `opencode.json` stays uncommitted. Central migrations 002/003 require human review before any real deployment. R4S-7 reset/reissue belongs to slices 5/12; R4R-2 optional audit-harness cleanup belongs to slice 14.
