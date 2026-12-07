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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 8 | 2026-12-08 |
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
- Total iterations used: 43 (slice 5 iteration 5.4c queued `set_staff_pin` transport/terminal scrub/exact-PIN redaction complete; pull protection + real-harness proof are 5.4d)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 11 (5.4d added by the cap-first split of 5.4c, including close-out review); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 43 iterations already used and 57 estimated remaining, projected total = **100/100**, leaving no contingency. Estimates do not permit skipped verification or weakened tests; any further split needs an owner decision.

## Requirement Coverage (trace.py output, 2026-12-08, slice 5.4c)
- Total REQ IDs: 131
- Covered by automated test names/tags: 57
- Covered by manual test: 0
- Uncovered: 74 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. STF-05 now also covers the queued `set_staff_pin` RPC, terminal scrub and exact-PIN redaction; `staff_private` pull protection and real PostgREST mock-JWT verification remain 5.4d.

## Defect Counts by Severity (2026-12-08 slice 5.4c, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.4c |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-08, slice 5 iteration 5.4c)
- Final gates on the exact final tree: harness PostgREST 3000/3001 HTTP 200; focused RPC/schema/PIN tests **21/21**; full .NET **394/394** (2 m 24 s), zero failed/skipped (388 baseline + 6); Deno **43/43** plus central baseline **18/18**; secret scan clean **512 files/15 rules**; SQL/master hashes OK; trace **57 AUTO / 74 UNCOVERED**, expected exit 1.
- STF-05 queued transport: schema v9 rebuilds the outbox CHECK as `op in ('insert','update','rpc')` preserving seq/rows/indexes/FKs; the local PIN hash, audit and `rpc` outbox row commit in one `BEGIN IMMEDIATE`; the worker sends RPC rows one at a time through `PushRpcAsync` with the acting manager/owner session and existing failure classes. No RPC row is table-batched.
- Terminal scrub: done and dead status changes replace the payload with `{"rpc":"set_staff_pin","params":{"p_staff":"<uuid>"}}` in the same SQLite transaction; retryable pending rows retain the PIN. A crash after send leaves the PIN only until the retry, which scrubs on done; a scrubbed dead retry is rejected before any HTTP call.
- Redaction: the exact PIN is removed before `SalonRestException` construction and again before storage; a hostile P0001 body echoing the PIN is absent from `Message`, `SafeMessage`, `error_message`, dead-letter projection and `ToString`. `OutboxMessage.ToString()` never renders payload.
- Mutation check: temporarily disabled the dead scrub -> `STF05_Worker_HostileEcho_DeadScrubs_RetryDoesNotSend` RED **1 failed / 0 passed**; exact restore -> **1/1**, then full **394/394**. No test was deleted, skipped or weakened.
- Cap-first split: items 1-4 are **5.4c**; items 5 (`staff_private` pull protection pending/inflight/dead/done) and 6 (real PostgREST mock-JWT manager/helper/refusal/repeat proof) are **5.4d**. The preserved 5.4d test files are at `C:\Users\Asad\AppData\Local\Temp\opencode\5_4d\`; OPEN_QUESTIONS `STF05-RPC-OUTBOX` carries the remaining exact design.
- Self-critique (no reviewer dispatched by owner instruction): envelope forgery, wrong-actor/batching, terminal PIN survival, hostile server echo, scrubbed-dead retry, crash-after-send and v9 rebuild risks checked against runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings.
- Secret scan clean **512 files/15 rules**; SQL/master hashes OK; trace **57 AUTO / 74 UNCOVERED**, expected exit 1. Code+tests: **402 touched lines** (about-400 cap); docs/evidence excluded.
- Graphify rebuilt after the final code changes; only the pre-existing mobile/linux header warning; no LLM. No `/sql/01..04`, master prompt, global.json, Directory.Build.props or tag changed. No push; `opencode.json` uncommitted/unchanged.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.4b local PIN set/reset, 341 lines; 5.4 offline PIN/elevation, 305 lines; 5.3 per-actor sessions, 286 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.4c (owner cap-first split): COMPLETE for items 1-4.** Schema v9 `rpc` outbox, same-transaction local hash/audit/enqueue, one-at-a-time actor-JWT `set_staff_pin` send, same-transaction terminal payload scrub and exact-PIN redaction. Items 5-6 are **5.4d**: `staff_private` pull protection (pending/inflight/dead/done) and real-harness manager/helper/refusal/repeat verification; preserved tests in `C:\Users\Asad\AppData\Local\Temp\opencode\5_4d\`. Then 5.5.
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
Last rebuild: 3042 nodes, 7888 edges, 146 communities (2026-12-08, slice 5.4c). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.4d: staff_private pull protection (pending/inflight/dead/done) and real-harness manager/helper/refusal/repeat verification, then 5.5

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.4c and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.4c is complete at **402 touched code+test lines** with owner items 1-4 delivered and items 5-6 split to 5.4d. Exact NEXT ACTION: **slice 5 iteration 5.4d: staff_private pull protection (pending/inflight/dead/done) and real-harness manager/helper/refusal/repeat verification, then 5.5**. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 394). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. 5.4d must restore the preserved tests from `C:\Users\Asad\AppData\Local\Temp\opencode\5_4d\` (`StaffPinRpcTests.full.cs` contains the four-state pull-protection test; `OutboxPushWorkerHarnessTests.full.cs` contains the manager/helper/refusal/repeat proof), re-apply them to the current tree, run them RED/GREEN as needed, then run the full gates. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue and STF06-PASSWORD forced-change design remain later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Banner ViewModels remain 5.5; release signature verification/update application remain slice 11.
