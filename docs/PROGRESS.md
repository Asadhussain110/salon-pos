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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 11 | 2026-12-08 |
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
- Total iterations used: 46 (slice 5 iteration 5.6 Part B fault/security tests complete; NEXT is 5.6b branding/feature flags/UXX-03 states after the owner cap split)
- Budget: 250 (hard cap; raised from 100 by owner amendment 2026-12-08 — see BUDGET_AMENDMENT.md)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate (owner-directed, 2026-12-08 amendment): 46 used + ≈151 remaining = ≈197/250, ≈53 headroom. Remaining breakdown is the envelope in BUDGET_AMENDMENT.md (slice 5 remainder 2; 6=18; 7=10; 8=18; 9=14; 10=10; 11=12; 12=16; 13=12; 14=14; remediation/regression 25). This replaces the old 56-remaining / 101-of-100 estimate, which the owner judged too low for slices 6–14. Planning figures, not commitments; the cap is a ceiling, not a target. Estimates do not permit skipped verification or weakened tests.

## Requirement Coverage (trace.py output, 2026-12-08, slice 5.6)
- Total REQ IDs: 131
- Covered by automated test names/tags: 58
- Covered by manual test: 0
- Uncovered: 73 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. 5.6 added fault/security coverage under already-covered LIC/SEC IDs; UXX-03 branding states remain 5.6b.

## Defect Counts by Severity (2026-12-08 slice 5.6, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.6 |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 8/9/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-08, slice 5 iteration 5.6 Part B)
- Owner cap split: combined Part A+B measured 506 code+test lines, over the firm ~400 cap. Part B (fault/security) delivered at **334 lines** in `Slice5FaultTests.cs`; Part A (branding/feature flags/UXX-03 states) handed off as **5.6b** with its three green files preserved in `%TEMP%\opencode\5_6b`.
- Final gates on the exact final tree: full .NET **411/411** (402 baseline + 9), zero failed/skipped (1 m 17 s); Deno **43/43** plus central baseline **18/18**; secret scan clean **521 files/15 rules**; SQL/master hashes OK; trace **58 AUTO / 73 UNCOVERED**, expected exit 1.
- Faults: tampered/truncated stored token fails closed; clock rollback blocks checkout and new writes; revoked heartbeat 401 saves nothing and the offline ladder reaches locked; consumed refresh token + kill before atomic save asks password once without a loop; D10 restore registers a new central device/new prefix while restored unsent outbox payloads keep the original device_id; max_seen deletion fails closed through the provider; two PCs/two actors isolate sessions and sync-down.
- Security: captured Console/exception/activation/PIN renderings and DPAPI refresh-file bytes contain no token, anon key, raw machine fingerprint, activation code, email, password or PIN.
- Mutation check: removing `!rollback` from `IsCheckoutAllowed` made `LIC06_ClockMovedBack_BlocksCheckout` RED (**1 failed**); exact restore GREEN 9/9 then full 411/411, no residual diff.
- Self-critique (no reviewer dispatched by owner instruction): revocation/lock, refresh no-loop, D10 reuse, secret capture, fail-closed paths and cap handoff checked against runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings.
- NOT VERIFIED: WPF visuals (5.6b), real GoTrue/email (ADR-001), live backup/restore transport (slice 11; D10 local restore/outbox contract tested only), real deployment.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.5 banners/finish-setup, 347 lines; 5.4d pull protection/real-harness PIN proof, 350 lines; 5.4c queued RPC/scrub/redaction, 402 lines; 5.4b local PIN set/reset, 341 lines; 5.4 offline PIN/elevation, 305 lines; 5.3 per-actor sessions, 286 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.5: COMPLETE for owner items 3-4.** `BannerListViewModel` (UXX-04) and D13 `FinishSetupService`/`FinishSetupViewModel`, with role/branch/main-till/global-prefix rules, atomic device+outbox insert and local identity activation. **5.6b owns the remaining presentation scope:** LIC-07 branding, LIC-08 feature flags and remaining UXX-03 state/WPF polish. R4S-7 desktop request model is deferred to slice 8 or 9 (owner recorded in CRITIC_LOG.md); ADR-013 stands.
- **R4S-7 (LOW, owners 8/9/12):** ADR-013 records the decision: explicit owner/manager reissue through the `create-staff-login` family with a fresh one-time temporary password, no email dependency; create retry remains 409. Desktop request model deferred from the 5.6 cap split to slice 8 or 9 with the staff-login UI; Edge operation slice 12.
- **F30 (LOW, owner 5.5): RECHECKED at finish-setup.** The device row is inserted locally with its outbox row, then `DeviceIdentityStore.Activate` reads that row; `GetRequired` remains the fail-closed guard for missing/revoked/mismatched identity. No auto-repair was added.
- **5.4d: COMPLETE.** `staff_private` pull protection (pending/inflight/dead/done, one-of-two staff, cursor holdback/release), real PostgREST mock-JWT manager/helper/refusal/repeat proof, local-set-to-pull hash convergence and no-leak checks. The existing generic `ProtectedRows` needed no production change; tests and evidence are in `StaffPinRpcTests`, `OutboxPushWorkerHarnessTests` and TEST_EVIDENCE.md.
- **5.4c (owner cap-first split): COMPLETE for items 1-4.** Schema v9 `rpc` outbox, same-transaction local hash/audit/enqueue, one-at-a-time actor-JWT `set_staff_pin` send, same-transaction terminal payload scrub and exact-PIN redaction. Items 5-6 were delivered in **5.4d**. Then 5.5.
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM): CLOSED in 5.2b reviewed** by production HeartbeatCycle drift/ack/counts/status composition, synchronized worker activity and durable outbox error events; actual WPF/ViewModel presentation remains separately owned by 5.6b.
- **F29 (MEDIUM, owner slice 14):** replace full-table in-memory dues/open-bill mirror reads with measured bounded queries.
- **R3RR-5 (MEDIUM, owner slice 14):** design and measure keyset/bounded-backlog pending-outbox reads while preserving blocked-dependency semantics.
- **X3-4 (MEDIUM, owner slice 14):** design and regression-test immediate canonical field merge after ID remap for two-PC unsent edits; ADR-006 currently documents conditional convergence only.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 3230 nodes, 8467 edges, 164 communities (2026-12-08, slice 5.6). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning (command exits 1 on that warning after writing the graph); no LLM used.

## NEXT ACTION
slice 5 iteration 5.6b: branding, feature flags and remaining UXX-03 states

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.6 and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.6 Part B is complete at **334 code+test lines** with nine fault/security tests. Exact NEXT ACTION: **slice 5 iteration 5.6b: branding, feature flags and remaining UXX-03 states**. Restore the three preserved Part A files from `%TEMP%\opencode\5_6b` into `desktop/Salon.Core`, `desktop/Salon.ViewModels` and `desktop/Salon.Tests`; they were green (10 tests) before the cap split. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 411). Harness bootstrap: `& .\tools\harness\setup_harness.ps1` (idempotent, 30s health retry, start-if-stopped, NOTICE suppressed).
4. `opencode.json` stays uncommitted. 5.6 added `Slice5FaultTests` only; Part A files are preserved in temp, not committed. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 desktop request model is deferred to slice 8 or 9 (owner in CRITIC_LOG.md) and its Edge operation is slice 12; ADR-013 stands; STF06-PASSWORD forced-change design remains later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. WPF binding/branding/feature flags remain 5.6b; release signature verification/update application remain slice 11. Budget is now **250** (owner amendment 2026-12-08, BUDGET_AMENDMENT.md); 46 used, projected ≈197/250, so no later iteration has to be merged or dropped to fit the cap. No verification may be skipped.
