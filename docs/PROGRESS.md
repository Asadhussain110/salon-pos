# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | in_progress | 2 | 2026-11-22 |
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
- Total iterations used: 13
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split (59 total including completed work), leaving 41 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan.

## Requirement Coverage (trace.py output, 2026-11-22, slice-3 iteration 3.2)
- Total REQ IDs: 131
- Covered by automated test names/tags: 35 (+1: SYN-05; dead-letter view/retry/resolve remains scoped to 3.2b)
- Covered by manual test: 0
- Uncovered: 96 (later slices plus SYN-09 and remaining sync iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-22, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 |
| MEDIUM | 1 (F29 slice 14) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 |
| LOW/MINOR | 7 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note) | 6 historical + C9 + F33/F34 + F44/F45/F46 |

## Last Verification Summary (2026-11-22, slice-3 iteration 3.2 — HIGH RISK)
- Step0 gate: harness healthy (both schemas loaded, PostgREST 3000/3001 HTTP 200); baseline **187/187**. HEAD 611e1ee; pre-existing `opencode.json` remains excluded.
- D4 classification: unlimited deterministic network/429/5xx backoff (2 s..5 min + capped jitter); one auth refresh then per-actor pause/banner; local-app_state license pause/resume; dependency bound 3; remap-vs-dead conflicts; validation-to-dead with bounded redacted server message. Failed batches isolate one by one; unrelated rows finish and dependants wait.
- REAL salon PostgREST produced P0001 credit validation, 23503 FK dependency, 23505 customer conflict and read-only RLS license denial. Network/429/5xx/auth paths use fakes. Stored errors were proven free of planted phone/CNIC/JWT/PIN hash.
- Six new tests; focused 14/14; final full **193/193**, build 0/0, scan clean 423 files, hashes OK, trace 35 AUTO / 96 later uncovered. Dependency→validation mutation failed the real test and was restored.
- Actual code + tests: **355 added / 43 removed = 398 changed lines**, inside the 400 HIGH RISK cap. The permitted split hands dead-letter view/retry/audited resolve to 3.2b. No new dependency/schema/SQL/master/TFM/global/props change and no tag.
- NOT verified here: dead-letter view/retry/resolve, pull/cursors, ID remap, PATCH, drift/status, multi-point process kills/two-PC/wrong clocks, real GoTrue, and any UI path.
- Independent reviewer returned 4 HIGH + 1 MEDIUM (R32-1..R32-5), then one follow-up HIGH (R32-6). Owner checkpoint `898d760` preserves the 398-line/193-test state. Remediation adds **119 code+test lines**: focused 14/14, full 193/193, build 0/0, scan clean 423, hashes OK. A real customer-count race found by full verify was fixed by serializing all real-harness classes. The same reviewer confirmed **R32-1..R32-6 CLOSED; no remaining CRITICAL/HIGH**. Graphify: 1653 nodes/3764 edges/101 communities.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1653 nodes, 3764 edges, 101 communities (2026-11-22, slice-3 iteration 3.2 review follow-up). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.2b: dead-letter view, retry, audited resolve (then 3.3 pull worker ADR-004)
- Add the manager/owner dead-letter read model plus retry and mark-resolved with a non-empty note and attributable actor/audit record. Never delete money rows and never expose payload/phone/CNIC/PIN/token in projections. Start from the dead rows produced by `OutboxPushWorker`.
- Independent findings R32-1..R32-6 are closed and the 119-line remediation is committed separately from checkpoint 898d760. After 3.2b, proceed to `slice 3 iteration 3.3: pull worker (ADR-004)` using `LocalDatabase.BeginPullTransaction()` and typed Guid parameters.
- Slice 2 tag remains immutable at d6bdf6a. No slice-3 tag exists. `opencode.json` stays uncommitted.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F27/F28/F30/F36, F29 slice 14; outbox F25/F26 closed in 3.1).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
