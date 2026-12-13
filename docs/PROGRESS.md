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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | done (tag slice-5-done, created once 2026-12-12) | 16 | 2026-12-12 |
| 6 | Desktop checkout, sharing, printing, drawer, barcode, hardware adapters | in_progress | 1 (6.1) | 2026-12-13 |
| 7 | Desktop till (open/close/approve, top-up, withdrawal, multi-PC late records) | todo | 0 | - |
| 8 | Desktop money screens (payouts, expenses, payables, suppliers/purchases, dues, write-off, advances, salary/commission, void) | todo | 0 | - |
| 9 | Desktop staff, commission rules, schedules, leaves, PIN/fingerprint attendance, enrolment | todo | 0 | - |
| 10 | Desktop owner reports + data export | todo | 0 | - |
| 11 | Desktop backup/restore, auto-update client | todo | 0 | - |
| 12 | Admin portal | todo | 0 | - |
| 13 | Mobile app | todo | 0 | - |
| 14 | Hardening (E1-E8, perf, a11y, installer, docs) | todo | 0 | - |

## Iteration Counter
- Total iterations used: 53 (slice 6 iteration 6.1 complete; slice 5 complete at 52; `slice-5-done` created once 2026-12-12)
- Budget: 250 (hard cap; raised from 100 by owner amendment 2026-12-08 - see BUDGET_AMENDMENT.md)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Slice 5 actual: 16 (5.1, 5.2, 5.2b, 5.2c, 5.3, 5.4, 5.4b, 5.4c, 5.4d, 5.5, 5.6, 5.6b, 5.7a, 5.7c, 5.7b, close-out 52). Line counts: 5.7a = 316 code+test (172 probe + 144); 5.7c = 413 plus a 63-line harness follow-up; 5.7b = 411 total (AppComposition 168, App shell 70, tests 162 including fixtures). 5.7a is inside ~350; the 5.7c/5.7b cap variances are recorded in CRITIC_LOG.md rather than hidden. Close-out 52 is docs only (evidence, WPF smoke test, owners, tag).
- Slice 6 actual: 6.1 = 977 added / 42 removed code+test lines (over the firm ~300 cap; recorded variance: two independent high-risk fixes plus the independent reviewer's universal-gate, activation-path and resume remediation; no verification was skipped).
- Forward estimate (owner-directed, 2026-12-08 amendment): 53 used + ~148 remaining = ~201/250, ~49 headroom. Remaining breakdown is the envelope in BUDGET_AMENDMENT.md (6=18; 7=10; 8=18; 9=14; 10=10; 11=12; 12=16; 13=12; 14=14; remediation/regression 25). This replaces the old 56-remaining / 101-of-100 estimate, which the owner judged too low for slices 6-14. Planning figures, not commitments; the cap is a ceiling, not a target. Estimates do not permit skipped verification or weakened tests.

## Requirement Coverage (trace.py output, 2026-12-13, slice 6 iteration 6.1)
- Total REQ IDs: 131
- Covered by automated test names/tags: 60
- Covered by manual test: 0
- Uncovered: 71 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. Remediation added regression tests for existing slice-5 REQs (LIC-01/02/03/05/06/07/09, SEC-01/03/04/07, STF-05, SYN-01/05/07, UXX-03/04) without changing the 60/71 totals; LIC-06 is now also exercised through the real composition root. Close-out 52 is docs only; counts unchanged. Slice 6.1 adds R5R-4/R5R-1 tests under existing REQ IDs (SYN-01/03, LIC-02/05/06), so totals remain 60/71.

## Defect Counts by Severity (2026-12-13 slice 6 iteration 6.1, see CRITIC_LOG.md)
| Severity | Open | Closed in remediation |
|----------|------|-----------------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | R5-1, R5-2, R5-3 |
| MEDIUM | 3 pre-existing (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | R5-4, R5-5, R5-6, R5-7, R5-8 |
| LOW/MINOR | 19 (17 pre-existing + R5-9 slice 14 + R5R-2 slice 14) | R5-10..R5-16; R5R-1 and R5R-4 closed in 6.1; R5R-3 closed in close-out |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-13, slice 6 iteration 6.1)
- Scope: R5R-4 production sync-loop hosting and R5R-1 future-`issued_at` skew. `AppComposition` constructs and starts one `SyncLoop` with exactly one push task and one pull task: startup pull, push after any committed local write via `LocalWriteTransaction`/`LocalDatabase.BusinessWriteCommitted`, timer wakeups, a universal writer-priority mutual-exclusion gate that cancels an in-flight sync and never overlaps it, licence-write pause for both loops with resume on licence change/successful heartbeat, D4 backoff, and clean shutdown. `IOutboxPushRunner`/`IPullRunner` are the worker surfaces. `LicenseStateMachine.IssuedAtSkewTolerance` = 5 minutes; activation checks the local UTC clock and heartbeat checks both the PC clock and response `server_time`; exactly +5 is accepted and +6 is rejected.
- Final gates: full .NET **464/464**, zero failed/skipped (1 m 51 s); Deno **43/43** plus central baseline **18/18**; secret scan clean **530 files/15 rules**; SQL/master hashes OK; trace **60 AUTO / 71 UNCOVERED**, expected exit 1. Real output in TEST_EVIDENCE.md.
- Mutation checks: removing the production `PushPendingAsync` call made 7 R5R-4 tests fail (restored green); removing either future-`issued_at` check made the corresponding R5R-1 test fail (restored green). RED output in TEST_EVIDENCE.md.
- Graphify rebuilt to **3538 nodes / 9553 edges / 194 communities**.
- NOT VERIFIED: Windows WPF smoke test (still not run by a human), real GoTrue, hosted Supabase, Edge runtime, hardware (printer, drawer, scanner, fingerprint), live backup/restore transport (slice 11), real deployment.
- Prior iteration summaries: see CRITIC_LOG.md slice 6 record and slice 5 close-out.

## Slice 5 carry-forward and current ownership
- **Slice 5: COMPLETE (tag `slice-5-done`, created once 2026-12-12).** Independent re-check PASS (0 CRITICAL / 0 HIGH / 0 MEDIUM); close-out 52 added the WPF smoke test (R5R-3 closed), the Not Verified list and owner records. `AppComposition` wires the slice-5 services and `Salon.App` is a thin caller; activation initializes/repairs max_seen, binds the token salon, and recovers finish-setup; sessions bind JWT `sub` to the staff auth user; branding exposes plain + escaped names; SYN-07's failed-round assertion is non-vacuous. R5R-2 is slice 14; R5-9 stays slice 14; N1-N7 keep their owners. R4S-7 desktop request model remains deferred to slice 9 (ADR-013 stands).
- **Slice 6 iteration 6.1: COMPLETE.** R5R-4 and R5R-1 are CLOSED (REQUIREMENTS.md). `AppComposition` hosts `SyncLoop` (one push + one pull task) and exposes the worker surfaces for tests; local writes raise `LocalDatabase.BusinessWriteCommitted` and `LocalWriteSession`/`BillNumberCounter` mark the open write transaction so sync never starts during one. `LicenseStateMachine.IssuedAtSkewTolerance` = 5 minutes (OPEN_QUESTIONS R5R-1-SKEW). NEXT is slice 6 iteration 6.2 checkout ViewModel.
- **5.6b: COMPLETE for LIC-07/LIC-08/UXX-03.** `FeatureFlags` pure six-flag gate, `BrandingViewModel` bounded/escaped branding with all states and no fetch path, and 5.5 banner/finish-setup state re-assertion are in `BrandingFeatureTests` (11 tests). Its presentation scope is now consumed by `AppComposition`; WPF visual binding remains slice 6 and is not verified.
- **5.5: COMPLETE for owner items 3-4.** `BannerListViewModel` (UXX-04) and D13 `FinishSetupService`/`FinishSetupViewModel`, with role/branch/main-till/global-prefix rules, atomic device+outbox insert and local identity activation. Its remaining presentation scope was delivered in 5.6b.
- **R4S-7 (LOW, owner 9/12):** ADR-013 records the decision: explicit owner/manager reissue through the `create-staff-login` family with a fresh one-time temporary password, no email dependency; create retry remains 409. Desktop request model deferred from the 5.6 cap split to slice 9 (staff/PIN screens); Edge operation slice 12.
- **F30 (LOW, owner 5.5): RECHECKED at finish-setup.** The device row is inserted locally with its outbox row, then `DeviceIdentityStore.Activate` reads that row; `GetRequired` remains the fail-closed guard for missing/revoked/mismatched identity. No auto-repair was added.
- **5.4d: COMPLETE.** `staff_private` pull protection (pending/inflight/dead/done, one-of-two staff, cursor holdback/release), real PostgREST mock-JWT manager/helper/refusal/repeat proof, local-set-to-pull hash convergence and no-leak checks. The existing generic `ProtectedRows` needed no production change; tests and evidence are in `StaffPinRpcTests`, `OutboxPushWorkerHarnessTests` and TEST_EVIDENCE.md.
- **5.4c (owner cap-first split): COMPLETE for items 1-4.** Schema v9 `rpc` outbox, same-transaction local hash/audit/enqueue, one-at-a-time actor-JWT `set_staff_pin` send, same-transaction terminal payload scrub and exact-PIN redaction. Items 5-6 were delivered in **5.4d**. Then 5.5.
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM): CLOSED in 5.2b reviewed** by production HeartbeatCycle drift/ack/counts/status composition, synchronized worker activity and durable outbox error events; actual WPF/ViewModel presentation remains separately owned by 5.6b.
- **F29 (MEDIUM, owner slice 14):** replace full-table in-memory dues/open-bill mirror reads with measured bounded queries.
- **R3RR-5 (MEDIUM, owner slice 14):** design and measure keyset/bounded-backlog pending-outbox reads while preserving blocked-dependency semantics.
- **X3-4 (MEDIUM, owner slice 14):** design and regression-test immediate canonical field merge after ID remap for two-PC unsent edits; ADR-006 currently documents conditional convergence only.

## Slice 6 notes
- 6.1 COMPLETE (R5R-4/R5R-1): production sync loop + 5-minute future-`issued_at` skew; .NET 464/464, Deno 43/43, scans/hashes/trace green; mutation RED/restore recorded. 977 added / 42 removed code+test lines; cap variance recorded in CRITIC_LOG.md.
- WPF smoke test partially run by owner 2026-12-12 (launch, single-instance, clean exit passed); relaunch pending; full UI checks wait for 6.8.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 3538 nodes, 9553 edges, 194 communities (2026-12-13, slice 6 iteration 6.1). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning was printed; the graph was still written and this run exited 0. No LLM used.

## NEXT ACTION
slice 6 iteration 6.2: checkout ViewModel

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 6 iteration 6.1 and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `done` (tag `slice-5-done`, created once 2026-12-12). Slice 6 iteration 6.1 is COMPLETE: R5R-4 and R5R-1 are closed with mutation RED/restore evidence; `AppComposition` now hosts one push loop + one pull loop and the 5-minute future-`issued_at` skew rule is in activation/heartbeat. Exact NEXT ACTION: **slice 6 iteration 6.2: checkout ViewModel**. R5R-2 stays slice 14; R5-9 stays slice 14; N1-N7 keep their owners.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 464). Harness bootstrap: `& .\tools\harness\setup_harness.ps1` (idempotent, bounded readiness retry, waits for a live postmaster instead of starting a duplicate, Start-Process file-redirected pg_ctl, 30s PostgREST health retry).
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 desktop request model is deferred to slice 9 (owner in CRITIC_LOG.md) and its Edge operation is slice 12; ADR-013 stands; STF06-PASSWORD forced-change design remains later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. WPF visual binding remains slice 6 and is not verified; the Windows WPF smoke test is in MANUAL_TESTS.md marked not yet run by a human. Release signature verification/update application remain slice 11. Budget is **250** (owner amendment 2026-12-08, BUDGET_AMENDMENT.md); 53 used, projected ~201/250, so no later iteration has to be merged or dropped to fit the cap. No verification may be skipped.
