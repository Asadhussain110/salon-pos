# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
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
- Total iterations used: 21
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual so far: 3.1, 3.2, 3.2b, 3.3, 3.3r, 3.3s, 3.4, 3.5, 3.6, 3.6b, 3.7 = 11.)

## Requirement Coverage (trace.py output, 2026-11-24, slice-3 iteration 3.7)
- Total REQ IDs: 131
- Covered by automated test names/tags: 36 (SYN-07 is API/test-level drift/counts-only status coverage; production scheduler/caller wiring remains slice 5)
- Covered by manual test: 0
- Uncovered: 95 (later slices)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-24, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 |
| MEDIUM | 4 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract |
| LOW/MINOR | 16 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit |

## Last Verification Summary (2026-11-24, slice-3 iteration 3.7; close-out gate 2026-11-25)
- Close-out gate (2026-11-25, before tag): harness PostgREST 3000/3001 HTTP 200; full suite **280/280** (1 m 34 s); check_sql_hashes OK; scan_secrets clean 444 files; trace 36 AUTO / 95 later-slice uncovered (expected exit 1). Independent re-check verdict PASS (0 open CRITICAL/HIGH). Tag `slice-3-done` created once at `1d6ef29`. Output in TEST_EVIDENCE.md close-out section.
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline **270/270**. Final full suite **280/280** in 1 m 38 s, build 0 warnings/0 errors, scan clean 444 files, SQL/master hashes OK, trace 36 AUTO / 95 later-slice uncovered (expected exit 1).
- X3-1/X3-2/X3-3 first reproduced as **0 passed / 8 failed**, then fixed to **8/8**. Real PostgREST theories cover pulled customers/products/categories, local bills/dues preservation, locally-created and direct remap-guard terminal conflicts, and app_state/bills/forged-money shape isolation with valid rows behind them. Each product fix was separately reverted: its tests failed 3/3, 1/1 and 3/3 respectively; exact fixes were restored before the final 280/280.
- X3-5 pull money rows are insert-or-ignore (`Expected 1 / Actual 999` RED, then green); X3-6 restart scheduling contract is documented/tested; X3-4 convergence limit and X3-7 unwired production callers are corrected/backlogged with owners. X3-12 has a real unbalanced-fixture self-test; removing its ledger assertion failed 1/1 before restore. X3-8 comment and X3-11 counts are corrected; X3-9/X3-10/X3-13 have owners/reasons.
- Actual 3.7 code+test count: **357 changed lines (337 additions + 20 deletions)**, inside the ~400 cap. X3-1..X3-3 checkpoint commit `d44cf0c`; final remediation RECORD follows the green gate. `opencode.json` remains uncommitted and no tag was created/moved.
- X3-11 mechanical corrections: **3.1 = 711 changed lines; 3.5 = 935 changed lines (928+7); 3.6b = 394 changed lines (368+26)**. The end-of-slice review's 1 CRITICAL + 2 HIGH were real at `2707351`; current 0-open-CRITICAL/HIGH rows refer only to this remediated tree pending independent re-check.
- Graphify rebuilt: **2134 nodes / 5553 edges / 123 communities** (one generated mobile C++ header syntax warning). NOT verified: real GoTrue, production drift/status scheduler and UI banners (slice 5), immediate post-remap non-key-field convergence (documented slice-14 residual), and slice-7 approval UI/caller. No slice-4 work started.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2134 nodes, 5553 edges, 123 communities (2026-11-24, slice-3 iteration 3.7). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 iteration 4.1 planning (Edge Functions, Kimi), awaiting owner approval. Slice 3 closed 2026-11-25: tag `slice-3-done` created once (no -f) at `1d6ef29` after the independent re-check PASS; final gate re-run 280/280, hashes/scan/trace all as expected (TEST_EVIDENCE.md close-out section). Open MEDIUMs carried forward: F29, R3RR-5, X3-4 residual → slice 14; X3-7 → slice 5. `opencode.json` stays uncommitted. Do not start slice 4 work before owner approval.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 3 closed and tagged: independent re-check of 3.7 PASS, 0 open CRITICAL/HIGH. Open MEDIUM: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 production drift/status wiring owner slice 5. Open LOW includes prior F10/F11/F27/F28/F30/F36/R3R items plus X3-9/X3-10 owner slice 14; till approval caller/test owner slice 7. X3-1/X3-2/X3-3/X3-5/X3-6/X3-8/X3-11/X3-12 are remediated with focused and full-suite evidence and an independent re-check. Tag `slice-3-done` exists at `1d6ef29`.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
