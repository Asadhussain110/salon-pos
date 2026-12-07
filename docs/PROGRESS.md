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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 9 | 2026-12-08 |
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
- Total iterations used: 44 (slice 5 iteration 5.4d `staff_private` pull protection + real-harness `set_staff_pin` proof complete; NEXT is 5.5 branding/banners/finish-setup)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 11 (5.4d added by the cap-first split of 5.4c, including close-out review); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 43 iterations already used and 57 estimated remaining, projected total = **100/100**, leaving no contingency. Estimates do not permit skipped verification or weakened tests; any further split needs an owner decision.

## Requirement Coverage (trace.py output, 2026-12-08, slice 5.4d)
- Total REQ IDs: 131
- Covered by automated test names/tags: 57
- Covered by manual test: 0
- Uncovered: 74 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. STF-05 now also covers `staff_private` pull protection (pending/inflight/dead/done), one-of-two-staff full-key protection, cursor holdback/release, real PostgREST mock-JWT manager/helper/refusal/repeat verification and local-set-to-pull hash convergence.

## Defect Counts by Severity (2026-12-08 slice 5.4d, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.4d |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-08, slice 5 iteration 5.4d)
- Final gates on the exact final tree: hardened harness setup twice (PostgREST 3000/3001 HTTP 200 both runs, 30s health retry, start-if-stopped, psql NOTICE suppressed); focused RPC/pull tests **22/22**; full .NET **398/398** (1 m 17 s), zero failed/skipped (394 baseline + 4); Deno **43/43** plus central baseline **18/18**; secret scan clean **512 files/15 rules**; SQL/master hashes OK; trace **57 AUTO / 74 UNCOVERED**, expected exit 1.
- Pull protection: the existing generic `ProtectedRows(table,record_id)` already covers `staff_private` RPC rows. Pending/inflight/dead keep the local `pin_hash` and lockout counters and hold the table cursor; `done` releases the next pull. Tests cover all four states, two staff with only one protected, and a protected row that later becomes done.
- Real harness proof: a manager sets a helper PIN through the outbox worker and the stored server hash verifies through `verify_staff_pin`; manager-target-manager/owner and helper callers are refused by the server and go dead with the PIN scrubbed; a repeated worker send is a no-op with the hash unchanged; a direct repeat still verifies with one row.
- End to end: local set, queue, real send, scrub, then a real owner pull leaves the local helper hash equal to the server hash. No PIN, server hash or JWT appears in payloads, stored errors, dead-letter listings or test output; assertions are boolean so failures cannot render them. Fixture restore disables the `updated_at` trigger inside one transaction.
- Mutation check: `done`-only protection made both pull-protection tests RED (**2 failed / 5 passed**, server hashes overwrote pending/dead local hashes); exact restore -> **22/22**, then full **398/398**. No test was deleted, skipped or weakened.
- Self-critique (no reviewer dispatched by owner instruction): overwrite, sibling isolation, cursor release, real role refusal, repeat, leak, fixture-restore and harness-startup risks checked against runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings.
- Code+tests: **350 touched lines** (about-400 cap); docs/evidence/fixtures and the 35-line `setup_harness.ps1` hardening excluded. No production code change was needed.
- Graphify rebuilt after the final code changes: **3061 nodes / 7998 edges / 163 communities**; only the pre-existing mobile/linux header warning; no LLM. No `/sql/01..04`, master prompt, global.json, Directory.Build.props or tag changed. No push; `opencode.json` uncommitted/unchanged.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.4c queued RPC/scrub/redaction, 402 lines; 5.4b local PIN set/reset, 341 lines; 5.4 offline PIN/elevation, 305 lines; 5.3 per-actor sessions, 286 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.4d: COMPLETE.** `staff_private` pull protection (pending/inflight/dead/done, one-of-two staff, cursor holdback/release), real PostgREST mock-JWT manager/helper/refusal/repeat proof, local-set-to-pull hash convergence and no-leak checks. The existing generic `ProtectedRows` needed no production change; tests and evidence are in `StaffPinRpcTests`, `OutboxPushWorkerHarnessTests` and TEST_EVIDENCE.md.
- **5.4c (owner cap-first split): COMPLETE for items 1-4.** Schema v9 `rpc` outbox, same-transaction local hash/audit/enqueue, one-at-a-time actor-JWT `set_staff_pin` send, same-transaction terminal payload scrub and exact-PIN redaction. Items 5-6 were delivered in **5.4d**. Then 5.5.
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
Last rebuild: 3061 nodes, 7998 edges, 163 communities (2026-12-08, slice 5.4d). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.5: branding, banners, finish-setup

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.4d and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.4d is complete at **350 touched code+test lines** (plus 35 harness-hardening lines) with pull protection, real-harness proof and end-to-end convergence delivered. Exact NEXT ACTION: **slice 5 iteration 5.5: branding, banners, finish-setup**. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 398). Harness bootstrap: `& .\tools\harness\setup_harness.ps1` (idempotent, 30s health retry, start-if-stopped, NOTICE suppressed).
4. `opencode.json` stays uncommitted. 5.4d restored the preserved tests from `C:\Users\Asad\AppData\Local\Temp\opencode\5_4d\`, added the two-staff/end-to-end cases and proved them RED/GREEN with a done-only mutation. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue and STF06-PASSWORD forced-change design remain later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Banner ViewModels remain 5.5; release signature verification/update application remain slice 11.
