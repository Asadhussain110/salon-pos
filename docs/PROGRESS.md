# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions + central migrations 000/001/002/003/004 | done (tag slice-4-done at 44552bd, created once 2026-11-29) | 14 | 2026-11-29 |
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 6 | 2026-12-03 |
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
- Total iterations used: 41 (slice 5 iteration 5.4 offline PIN unlock, durable lockout and elevation complete; 5.4b next)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 9 (5.4b added by the cap-first split of 5.4); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 41 iterations already used and 58 estimated remaining, projected total = **99/100**, leaving 1 iteration of contingency. Estimates do not permit skipped verification or weakened tests; split work and revise the estimate honestly if scope grows.

## Requirement Coverage (trace.py output, 2026-12-03, slice 5.4)
- Total REQ IDs: 131
- Covered by automated test names/tags: 54
- Covered by manual test: 0
- Uncovered: 77 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. SEC-04 now includes real-pgcrypto-vector offline PIN verification, local 4th/5th/6th boundaries, exact five-minute expiry, restart persistence and success reset; server `verify_staff_pin` remains separate/unmodified. ATT-04 and STF-05 are 5.4b.

## Defect Counts by Severity (2026-12-03 slice 5.4, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.4 |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-03, slice 5 iteration 5.4)
- Final gates on the exact final tree: harness PostgREST 3000/3001 HTTP 200; focused offline-PIN + schema-v7 tests **12/12**; full .NET **370/370** (2 m 9 s), zero failed/skipped (361 baseline + 9); Deno **43/43** plus central baseline **18/18**; build **0 warnings / 0 errors**.
- D3/SEC-04 offline PIN: real pgcrypto bcrypt vector through SQLCipher; BCrypt.Net-Next 4.2.0 verification only; 4-8 ASCII digit boundary; local-only `pin_unlock_states` schema v7 with transactional UPSERT reset; fifth failure locks exactly five minutes; sixth cannot verify early; close/reopen persistence; success/expiry reset; inactive staff refusal. Server `verify_staff_pin` counters remain separate and unchanged.
- D9 single-action elevation: active helper session + active manager/owner PIN; callback receives named actor/action once; no grant/token/actor persisted; helper PINs cannot elevate; wrong PINs share local lockout. ATT-06/PIN-reset password reauthentication re-reads active manager/owner role then calls the 5.3 password grant; PINs never enter that path.
- Malformed cached hash fails closed with a fixed redacted error (no PIN/hash/inner detail); SEC-01/SEC-06 result/exception redaction tests. Prior sixth-attempt mutation was RED and exactly restored; final-tree focused re-run confirms the restored state. No test deleted, skipped or weakened.
- Self-critique (no reviewer dispatched by owner instruction): six adversarial risk classes checked with runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings. ATT-04 separation and STF-05 queued set/reset split to **5.4b** before implementation (OPEN_QUESTIONS `STF05-RPC-OUTBOX`: typed RPC outbox, staff_private pull protection, terminal raw-PIN scrubbing).
- Secret scan clean **499 files/15 rules**; SQL/master hashes OK; trace **54 AUTO / 77 UNCOVERED**, expected exit 1. Code+tests: **305 touched lines** (276 new + 21 additions + 8 deletions; net +289), inside the firm ~350 cap; docs/evidence excluded.
- Graphify rebuilt **2939 nodes / 7586 edges / 154 communities**; only the pre-existing mobile/linux header warning; no LLM. No `/sql/01..04`, master prompt, global.json, Directory.Build.props or tag changed. No push; `opencode.json` uncommitted/unchanged.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.3 per-actor sessions, 286 lines; 5.2c notices, 266 additions + 11 deletions; 5.2b scheduler/status, 507 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.4b (owner cap-first split):** ATT-04 pure login-vs-attendance separation gate and STF-05 manager/owner PIN set/reset via a typed `set_staff_pin` RPC outbox operation with `staff_private` pull protection and terminal raw-PIN scrubbing; then 5.5. See OPEN_QUESTIONS `STF05-RPC-OUTBOX`.
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM): CLOSED in 5.2b reviewed** by production HeartbeatCycle drift/ack/counts/status composition, synchronized worker activity and durable outbox error events; actual WPF/ViewModel presentation remains separately owned by 5.5.
- **R4S-7 (LOW, owners 5.5/12):** add a safe manager/owner temporary-password reset or reissue flow for a lost successful create-staff-login response; creation retry remains 409.
- **F30 (LOW, owner 5.5):** recheck local device activation/pull race at finish-setup; `GetRequired` remains the fail-closed guard.
- **F29 (MEDIUM, owner slice 14):** replace full-table in-memory dues/open-bill mirror reads with measured bounded queries.
- **R3RR-5 (MEDIUM, owner slice 14):** design and measure keyset/bounded-backlog pending-outbox reads while preserving blocked-dependency semantics.
- **X3-4 (MEDIUM, owner slice 14):** design and regression-test immediate canonical field merge after ID remap for two-PC unsent edits; ADR-006 currently documents conditional convergence only.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2939 nodes, 7586 edges, 154 communities (2026-12-03, slice 5.4). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.4b: ATT-04 separation gate and STF-05 PIN set/reset (queued set_staff_pin), then 5.5

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.4 and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.4 is complete at **305 touched code+test lines** with owner items 1/2/4 delivered and the cap-first 5.4b split recorded. Exact NEXT ACTION: **slice 5 iteration 5.4b: ATT-04 separation gate and STF-05 PIN set/reset (queued set_staff_pin), then 5.5**. SEC-04 AUTO includes offline PIN lockout; server `verify_staff_pin` stays separate; real GoTrue remains not verified. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 370). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. 5.4b must add a typed RPC outbox operation, protect the target `staff_private` row from pull while pending, and scrub raw PIN on every terminal outcome; do not queue a fake table update or call `set_staff_pin` directly. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue and STF06-PASSWORD forced-change design remain later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Banner ViewModels remain 5.5; release signature verification/update application remain slice 11.
