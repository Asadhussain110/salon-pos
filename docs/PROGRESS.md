# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | in_progress | 1 | 2026-11-22 |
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
- Total iterations used: 12
- Budget: 100
- Slice 3-14 estimate: 47 iterations (58 total including completed work), leaving 42 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan.

## Requirement Coverage (trace.py output, 2026-11-22, slice-3 iteration 3.1)
- Total REQ IDs: 131
- Covered by automated test names/tags: 34 (+2: SYN-04, SYN-10; existing SYN-01/02/03 now have real push/crash evidence)
- Covered by manual test: 0
- Uncovered: 97 (later slices plus SYN-05/SYN-09 and remaining sync iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-22, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 |
| MEDIUM | 1 (F29 slice 14) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed |
| LOW/MINOR | 7 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note) | 6 historical + C9 + F33/F34 + F44/F45/F46 |

## Last Verification Summary (2026-11-22, slice-3 iteration 3.1 — HIGH RISK)
- Step0 gate: `slice-2-done` = d6bdf6a; harness healthy (both schemas loaded, PostgREST 3000/3001 HTTP 200); baseline 179/179. Only pre-existing `opencode.json` was modified and it remains excluded.
- Outbox worker core: seq/depends_on ordering, unavailable-actor skipping, <=50 same-table/same-actor inserts, per-actor JWT interface, exact ignore-duplicates REST contract, server-set payload removal, SYN-10 insert-only guards, and durable inflight/done transitions.
- REAL salon PostgREST + mock owner JWT: out-of-seq bill children pushed bills -> bill_items -> bill_payments. Duplicate sends left one bill/item/payment and 2 journal entries/4 lines unchanged under append-only grants/RLS. After-send cancellation -> inflight attempts=5/backoff retained -> reopen pending -> repush done attempts=6 with one server row (F26).
- Eight new tests; focused 8/8 and 21/21; final full **187/187**, build 0/0, scan clean 421 files, hashes OK, trace 34 AUTO / 97 later uncovered. Ordering mutation failed the real test with HTTP 400 and was restored. Outbox F25 single-owner contract and F26 crash injection closed for slice-3 scope.
- Actual code + tests: **635 added / 0 removed = 635 changed lines** (HIGH RISK; ~800 ceiling). No new solution dependency, SQL/master/TFM/global/props changes or UI.
- NOT verified here: failure classes/backoff calculation, dead-letter, pull/cursors, ID remap, PATCH, drift/status, multi-point process kills/two-PC/wrong clocks, real GoTrue, and any UI path. Independent review is due at slice-3 exit (critic skipped for 3.1 by owner instruction).


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1593 nodes, 3573 edges, 102 communities (2026-11-22, slice-3 iteration 3.1). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.2: failure classes, retry, dead-letter
- Start with `desktop/Salon.Sync/OutboxPushWorker.cs`, `SalonRestClient.cs` and focused `desktop/Salon.Tests/OutboxPushWorkerTests.cs`; implement D4 network/5xx/429 backoff (2 s..5 min with jitter), auth/license/dependency/conflict/validation classes, batch-to-single-row isolation and manager/owner dead-letter view/retry/audited resolve. Never delete money rows.
- 3.1 is green and committed separately: worker core, real RLS/ledger dedupe, restart crash gap, payload and SYN-10 guards. 635 code+test lines, HIGH RISK. Later 3.3 pull MUST use `LocalDatabase.BeginPullTransaction()` exactly as ADR-004 and bind raw Guids as typed parameters.
- Slice 2 tag remains immutable at d6bdf6a. `opencode.json` stays uncommitted.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F27/F28/F30/F36, F29 slice 14; outbox F25/F26 closed in 3.1).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
