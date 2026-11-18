# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | todo | 0 | - |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | todo | 0 | - |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | todo | 0 | - |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000) | todo | 0 | - |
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
- Total iterations used: 1
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-18)
- Total REQ IDs: 131
- Covered by automated test: 0
- Covered by manual test: 0
- Uncovered: 131
- NOTE: 0 covered is EXPECTED for slice 0 (no product tests yet); trace.py exits 1 and that is correct.
  First meaningful coverage arrives in slice 1.

## Defect Counts by Severity (after correction pass 2026-11-18, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1 evidence, F2 commit) |
| HIGH/MAJOR | 0 | 4 (F3-F6) + 2 (F13 global.json/Build.props lock missing, F14 scanner race crash) |
| MEDIUM | 0 | 0 |
| LOW/MINOR | 2 (F10 stricter trace format doc, F11 mobile test rename - slice 13) | 6 (F7-F9, F12, F8, F15 REQUIREMENTS paraphrase regen) |

## Last Verification Summary (2026-11-18, correction pass)
- Slice 0, Iteration 1: COMPLETE + correction pass COMPLETE
- Build: dotnet build 0 err/0 warn with new global.json + Directory.Build.props (10.0.400 pinned); flutter analyze clean; next build clean; deno check clean
- Tests: dotnet test 1/1; test_rls.ps1 14/14 (re-run fresh)
- Lint: N/A for slice 0 (no product lint configured yet)
- trace.py: 131 REQ IDs, 0 covered (expected), REQUIREMENTS.md regenerated verbatim from 1.6
- scan_secrets: clean (364 files, 15 rules; race-crash fixed)
- check_sql_hashes: all 5 OK (incl. MASTER_PROMPT.md integrity)
- Harness: setup_harness.ps1 idempotent green; PostgREST :3000/:3001 health 200
- Not verified: real GoTrue, real Edge Functions (see ADR-001 gates); WPF UI not launched (no screens built yet)

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 650 nodes, 938 edges, 62 communities (2026-11-18). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 0 is COMPLETE (correction pass done, all gates green, evidence in TEST_EVIDENCE.md,
committed, tagged slice-0-done). **Await human approval to start slice 1.**
When approved, a fresh session does:
1. Read docs/MASTER_PROMPT.md 1.6 slice-1 REQ rows + relevant D#/K# sections (1.7/1.8) + 1.10/1.11/2.4.
2. Confirm gates: tools\check_sql_hashes.ps1, tools\scan_secrets.ps1, tools\trace.py (expect 131 uncovered).
3. Harness warm-up (only if DBs not running): powershell -File tools\harness\setup_harness.ps1
4. PLAN slice 1 (TDD-first, money types), then GENERATE -> VERIFY -> CRITIQUE -> REFINE -> RECORD.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
