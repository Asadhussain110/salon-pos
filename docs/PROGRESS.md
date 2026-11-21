# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done) | 4 | 2026-11-21 |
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
- Total iterations used: 7
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-21, slice-2 iter-4 final)
- Total REQ IDs: 131
- Covered by automated test names/tags: 32 (iter-3's 28 + BIL-11 + SYN-08 + FIN-14 + FIN-15; FIN-05/ATT-12 were already AUTO)
- Covered by manual test: 0
- Uncovered: 99 (ALL later slices: sync/screens/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-21, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 |
| MEDIUM | 3 (F25/F26 slice 3, F29 mirrors in-memory perf - slice 14) | C6-C8 + F31 mid-pull orphan crash fixed + F32 purchase-unit_cost payload fix |
| LOW/MINOR | 6 (F10 trace doc, F11 mobile - slice 13, F27 rollback swallow, F28 wildcard divergence - slice 6 UI escapes, F30 Activate race - fail closed, F36 first-run key race - slice 5 single-instance) | 6 historical + C9 + F33 today-boundary + F34 cross-branch isolation fixed |

## Last Verification Summary (2026-11-21, slice-2 iteration 4 final + independent review - DONE)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline 152/152.
- Added `DeviceIdentityStore` (local-only singleton, fail closed on missing/revoked/drifted device), `BillNumberCounter` (BEGIN IMMEDIATE, committed before handing out, per-prefix, never reused), `LocalMirrors` (dues, open bills, expected till cash, attendance), `PRAGMA busy_timeout`, and local-only CHECK-constraint coverage.
- Focused suites 12/12; full suite 164/164 (152 baseline + 12 new); build 0 errors/0 warnings.
- Live parity proven: `customer_dues_list`, `customer_open_bills`, `till_expected` (6450 == 6450, +300 variance entry excluded), `rpt_attendance` row-by-row.
- Mutation check: Format truncation -> exact test failure -> restored. 3 adversarial scenarios mapped (3.3 #2 #3 #12).
- F31 mid-pull orphan-receipt crash found and fixed with a regression test; F28/F29/F30 logged.
- Code + tests 1,323 added lines (over ~800 cap; four mirrors each need a full parity dataset - accepted and recorded).
- scan_secrets clean 408 files/15 rules; check_sql_hashes all OK; trace 32 AUTO/99 later uncovered (exit 1 expected).
- NOT verified: push/pull, failure classes, dead-letter, id remap, drift, UI, migrations on existing DBs.
- END-OF-SLICE REVIEW: fresh-context subagent returned PASS-WITH-FINDINGS; F32 (MEDIUM, purchase_items.unit_cost wrongly stripped from outbox payload) fixed with per-entity exclusion + regression test; F33/F34 (LOW test gaps) fixed with today-boundary and cross-branch tests; F35 was the already-fixed F31; F36 LOW logged for slice 5. Full suite now 167/167. Verdict PASS-WITH-FINDINGS, 0 open CRITICAL/HIGH; all remaining MEDIUM owned by later slices. Master prompt 4.1 items 1-5 met; tag slice-2-done.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1357 nodes, 2907 edges, 80 communities (2026-11-21). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 3 iteration 1 (3.1): Salon.Sync outbox worker core. Slice 2 is DONE (tag slice-2-done, review verdict PASS-WITH-FINDINGS in CRITIC_LOG.md).
- Approved 6-iteration slice-3 plan (user): 3.1 UUIDv7 generator + outbox worker core (pending in seq order, depends_on, batch <=50 same-table inserts, POST /rest/v1/{table}?on_conflict=id with Prefer: resolution=ignore-duplicates,return=minimal, inflight reset at startup, per-actor session behind an interface - fake in tests).
- 3.1 tests first with SYN-01/SYN-02/SYN-03/SYN-04/SYN-10 IDs; prove against the REAL harness PostgREST that ignore-duplicates works under append-only grants/RLS and that a duplicate push never fires ledger triggers twice (assert journal row counts before/after a duplicate send); parents before children (bills before bill_items/bill_payments); restart with inflight rows re-sends with no duplicate effect; fault injection kill/throw between HTTP send and mark-done; SYN-10 guard test (no code path updates/deletes a money row); D1 payload test (no synced_at/unit_cost/commission_*).
- Mutation check required (break ordering or dedupe once, watch tests fail, restore). Skip the critic subagent for 3.1 (independent review at end of slice 3); ~400 changed lines cap (HIGH RISK).
- After 3.1: NEXT ACTION "slice 3 iteration 3.2: failure classes, retry, dead-letter". Tracked: F10/F11, F25-F27 (slice 3 scope), F28 (slice 6), F29 (slice 14), F30 (fail closed).

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
