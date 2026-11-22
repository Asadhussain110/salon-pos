# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | in_progress | 4 | 2026-11-23 |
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
- Total iterations used: 15
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split (59 total including completed work), leaving 41 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan.

## Requirement Coverage (trace.py output, 2026-11-23, slice-3 iteration 3.3)
- Total REQ IDs: 131
- Covered by automated test names/tags: 35 (SYN-06 now includes D4 pull cursors, atomic unsent protection and real empty-PC rebuild)
- Covered by manual test: 0
- Uncovered: 96 (later slices plus SYN-09 and remaining sync iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-23, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 |
| MEDIUM | 1 (F29 slice 14) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 |
| LOW/MINOR | 7 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 |

## Last Verification Summary (2026-11-23, slice-3 iteration 3.3)
- Step0 gate: harness healthy (both schemas loaded, PostgREST 3000/3001 HTTP 200); baseline **199/199**. Pre-existing `opencode.json` remains excluded.
- Six initial tests cover cursor persistence/overlap and a 1000-row fake-client page boundary, pending/dead protection and LWW safe logs, whole-pull deferred-FK rollback, exact D4 table/void-cursor/sync-down guards, reused failure classes, and REAL PostgREST empty-PC rebuild with every-table counts, real keyset pagination, repeat pull and `customer_dues_list`/`till_expected` parity. Independent REFINE adds three focused regression tests and strengthens the real fixture with 1000 same-timestamp HTTP rows, composite-key paging and a real void pull: final **208/208** (199 baseline + 9).
- Local schema v5 persists per-table/column cursors. All rows and cursors in a run commit through one `LocalDatabase.BeginPullTransaction()`; raw values (including Guids) are typed parameters. Pending/inflight/dead rows are protected; unprotected mutable rows use server `updated_at` LWW and structured no-PII overwrite logs.
- `/sql/02` cursor gaps are explicit in OPEN_QUESTIONS: relation tables use full natural-key keyset pulls, leaves use `created_at`, and mutable till sessions use `updated_at`. No forbidden/ledger/audit table is pulled.
- Mutation allowing a pull to overwrite pending/dead rows failed the focused test (`Expected Pending local / Actual Server ...`) and was restored. Final focused 12/12; full **208/208**, build 0/0, scan clean 430 files, hashes OK, trace 35 AUTO / 96 later uncovered. Graphify: 1828 nodes/4296 edges/106 communities.
- Actual non-fixture code + tests after mandatory independent CRITICAL/HIGH remediation: **508 added / 12 removed = 520 changed lines**; the 100-line real-harness integration test/fixture is excluded as directed and counted separately. This exceeds the ~400 cap by 120 rather than leaving R33-1..R33-5 unfixed; all requested 3.3 scope is implemented and no 3.3b handoff remains.
- A later repeat exposed a transient Windows Postgres socket refusal; setup restored both HTTP 200 endpoints and the real focused test again passed 1/1. Post-REFINE focused pull/schema tests are 12/12. This environmental interruption is recorded, not hidden.
- NOT verified here: conflict ID remap, PATCH/drift/status, multi-point process kills/two-PC/wrong clocks, real GoTrue, and any UI path.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1828 nodes, 4296 edges, 106 communities (2026-11-23, slice-3 iteration 3.3). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.4: conflict ID remap (D4/SYN-09, high risk)
- Start from `desktop/Salon.Sync/PullWorker.cs`, `OutboxPushWorker` conflict classification and `LocalWriteSession`; implement customers-by-phone, products-by-barcode and service-categories-by-name server lookup and one-transaction local ID remap across business rows, local references and pending outbox payloads.
- Preserve 3.3 unsent-local protection, schema-v5 pull cursors and ADR-004 transaction rules. Other 23505 conflicts (`bill_no`, `bill_prefix`, CNIC) remain dead; do not widen remap targets.
- Then 3.5 PATCH/drift/status and 3.6 fault injection remain separate. Slice 2 tag remains immutable at d6bdf6a. No slice-3 tag exists or may be created here. `opencode.json` stays uncommitted.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F27/F28/F30/F36, F29 slice 14; outbox F25/F26 closed in 3.1).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
