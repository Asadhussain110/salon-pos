# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | in_progress | 4 | 2026-11-21 |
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
- Total iterations used: 6
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-21, slice-2 iter-3 final)
- Total REQ IDs: 131
- Covered by automated test names/tags: 28 (slice-1 22 + SEC-03 + SEC-06 + SYN-01 + SYN-02 + SYN-03 + SYN-06)
- Covered by manual test: 0
- Uncovered: 103 (ALL later slices: persistence/screens/sync/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-21, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 |
| MEDIUM | 2 (F25 open-recovery assumption, F26 crash simulation - both slice 3) | C6-C8 fixture/validation/claims documented + mutation validation |
| LOW/MINOR | 3 (F10 trace format doc, F11 mobile test rename - slice 13, F27 rollback swallow) | 6 historical + C9 |

## Last Verification Summary (2026-11-21, slice-2 iteration 3)
- Step0 blocking gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline `dotnet test` 141/141.
- Added the D4 outbox entity, UUIDv7 ids, snake_case/string-money payload, and `LocalWriteSession` (`BEGIN IMMEDIATE`).
- Focused outbox suite 11/11; full live suite 152/152 (141 baseline + 11 new); build 0 errors/0 warnings.
- Proved commit/rollback together, concurrent-writer blocking, update path, forbidden-table guard, D4 schema, UUIDv7 shape, and startup inflight→pending recovery.
- Code + tests only: 576 added / 0 removed lines (high-risk sync foundation; ~800 cap).
- scan_secrets clean 403 files/15 rules; check_sql_hashes all OK; trace 28 AUTO/103 later uncovered (exit 1 expected).
- NOT verified: push/pull, failure classes, dead-letter, id remap, device identity, bill counter, local mirrors, UI.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1149 nodes, 2255 edges, 75 communities (2026-11-21). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 2 iteration 4 (2.4): device identity, bill-number counter, local mirrors, then the end-of-slice independent review.
- Device identity: local-only singleton (`device_id`, `branch_id`, `bill_prefix`) loaded from the replicated `devices` row; fail closed if missing.
- Bill counter: local-only atomic counter per device, `PREFIX-000001`, `BEGIN IMMEDIATE`, never reused, survives crash; prove concurrent callers get distinct numbers.
- Local mirrors: customer dues, open bills per customer, expected till cash and attendance from replicated tables, each with a parity test; reuse Slice 1 till/attendance math.
- Then run the fresh-context independent review, fix CRITICAL/HIGH, update all docs, rebuild graphify, commit and tag `slice-2-done` only if 4.1 is fully met. F10/F11/F25-F27 remain tracked.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
