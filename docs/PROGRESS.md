# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | in_progress (remediation; old slice-2-done tag retained until final gate) | 5 | 2026-11-21 |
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
- Total iterations used: 8
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-21, slice-2 remediation A)
- Total REQ IDs: 131
- Covered by automated test names/tags: 32 (iter-3's 28 + BIL-11 + SYN-08 + FIN-14 + FIN-15; FIN-05/ATT-12 were already AUTO)
- Covered by manual test: 0
- Uncovered: 99 (ALL later slices: sync/screens/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-21, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37 |
| MEDIUM | 7 (F25/F26 slice 3, F29 slice 14, F39/F40/F41/F43 remediation B/C) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades |
| LOW/MINOR | 9 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, F44/F45/F46 remediation B/C) | 6 historical + C9 + F33 today-boundary + F34 cross-branch isolation |

## Last Verification Summary (2026-11-21, slice-2 remediation A)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline 167/167.
- F37 reproduced red: live server expected 5450.00 vs offline 6450 after cash salary 1000. ADR-002 now keeps salary unreplicated, subtracts same-PC local-only cash markers, exposes `IsEstimate=true`, and pins another-PC +1000 estimate divergence. Server `till_expected` is required at close.
- F42: `schema_version` + ordered idempotent upgrade step creates `local_cash_payments` on existing DBs; version-1 sentinel survives and two reopens are idempotent. `EnsureCreated` is bootstrap only.
- Focused 5/5; full suite 169/169; build 0 errors/0 warnings; code+tests 289 changed lines, inside the ~400 cap.
- scan_secrets clean 412 files/15 rules; check_sql_hashes all OK; trace 32 AUTO/99 later uncovered (exit 1 expected).
- Graphify rebuilt: 1408 nodes, 3072 edges, 87 communities. No global.json/Directory.Build.props/SQL/master-prompt edits; opencode.json remains uncommitted.
- F37/F42 closed by the listed tests; F39-F41/F43-F46 deliberately remain for remediation B/C. Slice is still remediation-in-progress and the old tag has NOT moved; 4.1 is not yet claimed.
- NOT verified here: slice-7 actual close/server-refresh UI, slice-8 marker integration, real multi-PC sync, and schema versions beyond 2.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1408 nodes, 3072 edges, 87 communities (2026-11-21). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 2 remediation B (NO slice 3; do NOT move `slice-2-done`). Start at the `slice-2 remediation: F37...F42...` commit after the session-end commit; read remediation A in CRITIC_LOG/TEST_EVIDENCE first.
- F39/F40/F44/F45/F46, about 400 code+test lines: document and test bill-number-before-write ordering/gap-never-reuse; fail missing key over existing DB with "key missing, restore from backup" and never create a replacement key; test exact staff_private outbox payload/logging decision; decide and test whether inflight reset keeps attempts; remap duplicate finding IDs with an old→new note.
- First files/tests: `desktop/Salon.Data/BillNumberCounter.cs` + `DeviceAndBillNumberTests.cs`; `LocalDatabase.cs` + `LocalDatabaseTests.cs`; `Outbox/OutboxPayload.cs` + `OutboxTests.cs`; `docs/OPEN_QUESTIONS.md`; `docs/CRITIC_LOG.md`.
- Remediation C then owns F41 real `/sql/02` FKs in a new ordered local schema step plus F31's documented mid-pull orphan behavior, final full gate, F43's ONE tag move and 4.1 review. Do not start slice 3 until explicit approval.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
