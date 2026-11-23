# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | in_progress | 5 | 2026-11-23 |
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
- Total iterations used: 16
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split (59 total including completed work), leaving 41 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan.

## Requirement Coverage (trace.py output, 2026-11-23, slice-3 remediation 3.3s)
- Total REQ IDs: 131
- Covered by automated test names/tags: 35 (SYN-04/SYN-06 now include the explicit model-FK parent-first pull order and three-pull real purchase/payable rebuild)
- Covered by manual test: 0
- Uncovered: 96 (later slices plus SYN-09 and remaining sync iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-23, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) |
| MEDIUM | 3 (F29 slice 14; R3R-8 owner slice 14; R3RR-5 bounded-backlog residual owner slice 14) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 |
| LOW/MINOR | 14 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost with R3R-8 owner slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 |

## Last Verification Summary (2026-11-23, slice-3 remediation 3.3s)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline **219/219**. Final full suite **220/220** (one new model-FK order regression plus the extended real-harness rebuild), build 0 warnings/0 errors, scan clean 430 files, SQL/master hashes OK, trace 35 AUTO / 96 later-slice uncovered (expected exit 1).
- RC-1 was reproduced tests-first: the EF audit reported `payable_payments must pull after purchases`, and real PostgREST returned `Dependency` for an empty PC with a purchase and payable payment. `PullWorker.PullOrder` now explicitly lists all 29 D4 tables in parent-first topological order; `CursorColumns` no longer derives iteration from the `HashSet`.
- `SYN06_PullOrder_MatchesEveryModelledForeignKey` checks exact membership, uniqueness, acyclicity/no self-reference and every modelled FK edge. The extended real-harness test proves purchases and payable payments persist and three complete pulls have no failure. The required swap mutation made the order test fail and was restored. Fresh-context independent critique found no CRITICAL/HIGH/MEDIUM/LOW finding.
- ADR-004 now states the actual explicit-list/tested rule and the absence of self/cyclic FKs. RC-2 stays LOW: protected update rows can pin a cursor and cause re-fetch cost but newer rows still arrive; it is backlogged with R3R-8 to slice 14 because permanent pending updates are the trigger and a targeted protected-key cursor redesign belongs with update delivery/hardening.
- RC-3 corrected the historical 3.3r count to 253 added / 62 removed = 315. RC-4 records that `SYN06_ProtectionSnapshot_IsAtomicWithPull` was removed because it pinned the superseded whole-pull transaction; per-page checkout, page persistence and schema-drift tests replace it without a skip.
- Actual non-fixture code + tests: **46 added / 3 removed = 49 changed lines**, within the ~150 cap. No 3.4 work, SQL/TFM/dependency change or tag was made. `opencode.json` remains excluded.
- Graphify rebuilt after final gates: **1841 nodes / 4394 edges / 104 communities**. It reported the pre-existing `mobile/linux/runner/my_application.h` syntax extraction warning; graphify is navigation, never test evidence.
- NOT verified here: conflict ID remap, PATCH/update delivery, drift/status, multi-point process kills/two-PC/wrong clocks, real GoTrue and UI.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1841 nodes, 4394 edges, 104 communities (2026-11-23, slice-3 remediation 3.3s). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.4 (id remap, high risk, Kimi)
- Implement only D4/SYN-09 customers-by-phone, products-by-barcode and service-categories-by-name remap in one local transaction. Preserve the explicit parent-first pull order, full-key protection, held cursors and ADR-004 per-page/no-network rules. Other 23505 conflicts remain dead.
- Then 3.5 owns PATCH protocol work; R3R-8 update visibility and RC-2 cursor re-fetch cost are explicitly backlogged to slice 14. 3.6 fault injection remains separate. No slice-3 tag exists or may be created here. `opencode.json` stays uncommitted.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F27/F28/F30/F36, F29 slice 14; R3R-8 + RC-2 owner slice 14; R3RR-5 bounded-backlog residual owner slice 14; R3R-10..14/18 LOW; R3R-1/R3R-2 and RC-1 closed with regressions).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
