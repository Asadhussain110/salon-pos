# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | in_progress | 2 | 2026-11-20 |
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
- Total iterations used: 4
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-20, slice-2 iter-2 final)
- Total REQ IDs: 131
- Covered by automated test names/tags: 25 (slice-1 22 + SEC-03 + SYN-02 + SYN-06)
- Covered by manual test: 0
- Uncovered: 106 (ALL later slices: persistence/screens/sync/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-20, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 |
| MEDIUM | 0 | C6-C8 fixture/validation/claims documented + mutation validation |
| LOW/MINOR | 2 (F10 trace format doc, F11 mobile test rename - slice 13) | 6 historical + C9 |

## Last Verification Summary (2026-11-20, slice-2 iteration 2)
- Step0 blocking gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline `dotnet test` 135/135.
- Built 18 core D4 entities + EF Core `SalonDbContext` with snake_case mapping, composite keys, UTC timestamps, decimal money, Guid ids.
- Focused `EntityRoundTripTests` 4/4; full live suite 139/139 (135 baseline + 4 new); build 0 errors/0 warnings.
- Schema parity: every entity table and column name exactly matches `/sql/02`; forbidden tables have no entity.
- Code + tests only: 277 added / 2 removed lines (mechanical entity iteration; ~800 cap).
- scan_secrets clean 395 files/15 rules; check_sql_hashes all OK; trace 25 AUTO/106 later uncovered (exit 1 expected).
- Critic subagent skipped by owner instruction; independent review runs at end of slice 2.
- NOT verified: remaining 11 D4 entities, outbox, device identity, bill counter, local mirrors, UUIDv7 generator, server idempotency, pull cursors, token DPAPI, migrations, UI.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1108 nodes, 2156 edges, 68 communities (2026-11-20). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 2 iteration 2b (2.2b): remaining entities.
- Add the remaining 11 D4 replicate-list entities to `Salon.Data`: staff_private, staff_schedule, staff_leaves, receivable_payments, receivable_writeoffs, payable_payments, purchases, purchase_items, stock_movements, attendance_logs, staff_advances.
- Keep the same snake_case/schema-parity/round-trip/forbidden-table test pattern; do NOT add outbox, device identity, bill counter or mirrors.
- After 2.2b, proceed to slice 2 iteration 3 (2.3): outbox and single-transaction write path. F10/F11 remain open LOW later work.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
