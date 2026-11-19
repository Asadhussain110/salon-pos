# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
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
- Total iterations used: 2
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-18, slice-1 iter-2 final)
- Total REQ IDs: 131
- Covered by automated test names/tags: 22 (scope-limited by REQUIREMENTS row)
- Covered by manual test: 0
- Uncovered: 109 (ALL later slices: persistence/screens/sync/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-18, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 |
| MEDIUM | 0 | C6-C8 fixture/validation/claims documented + mutation validation |
| LOW/MINOR | 2 (F10 trace format doc, F11 mobile test rename - slice 13) | 6 historical + C9 |

## Last Verification Summary (2026-11-18, slice-1 iteration 2)
- Step0 blocking gate: all Postgres+PostgREST psql/HTTP healthy; baseline 53/53 after F20 oracle correction.
- Built D8 Normalization (PK five forms canonical,nonPK,CNIC digits+last4mask,wa.me URL) with SQL-identity tests.
- Built AttendanceMath + 4 live rpt_attendance parity cases: E5 night/leave/off/OT, duplicate missing pair, sparse schedule, no departure. ATT11 no payroll APIs.
- Built LicenseStateMachine + pinned NSec Ed25519 verify; five states/suspension, exact D2 ladders/deadlines, rollback/drift, checkout-only idle deferral,tamper/presence/microsecond validation.
- Golden E5 2026-11-02..08 (leave Wed, absent Thu, night Sun->Mon) now 2 isLate,late minutes40,OT75.
- Final dotnet test 127/127 no skips on live salon DB; dotnet build 0 errors/0 warnings.
- Fresh critic >=5 evidence findings, HIGH all reproduced/fixed, recritic no HIGH/CRITICAL. Counts:74 focused,17 targeted,127 final. Three adversarial groups:20 phone,44 license,10 attendance.
- Mutation isLate=false FAIL2/2 (golden+live SQL), then restored and final full run green.
- scan_secrets clean 389 files/15 rules; check_sql_hashes all OK; trace22 AUTO/109 later uncovered (exit1 expected); REQUIREMENTS exact descriptions 131/131.
- NOT verified: remote GoTrue/Edge signing/heartbeat calls,DPAPI, local persisted SQLite/auth/UI/hardware,admin/mobile. This is Pure Core validation only; no implication those later-slice requirements passed.
- Changed scope (tests+fixtures+docs) exceeded ~800 line guideline; reduce future iterations to smaller batches.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 973 nodes, 1875 edges, 67 communities (2026-11-18). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
STOP: Slice 1 iteration 2 Pure Core scope is verified and TAGGED slice-1-done at 0eac8fd.
A guardrail correction briefly moved this local tag; it was restored non-force to the verified implementation
iteration commit. Later c32fbd3 only updates this ledger's done/NEXT ACTION state, no product change.
No slice 2 implementation until approved. If approved, start Slice 2 iteration 1 PLAN in CRITIC_LOG:
first small subset = EF Core SQLite/SQLCipher schema/DPAPI key protection and schema tests; then
outbox/device identity/bill number/local dues+till mirrors in subsequent small batches. Use live SQLCipher
local DB only (no real Supabase), with requirement-tagged integration tests including rollback/crash paths.
F10 trace format doc and F11 mobile rename remain open LOW later work.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
