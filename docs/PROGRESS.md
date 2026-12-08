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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 12 | 2026-12-08 |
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
- Total iterations used: 47 (slice 5 iteration 5.6b branding/feature flags/UXX-03 states complete; NEXT is slice 5 independent review (DeepSeek, own session))
- Budget: 250 (hard cap; raised from 100 by owner amendment 2026-12-08 — see BUDGET_AMENDMENT.md)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate (owner-directed, 2026-12-08 amendment): 47 used + ≈150 remaining = ≈197/250, ≈53 headroom. Remaining breakdown is the envelope in BUDGET_AMENDMENT.md (slice 5 remainder 1 = independent review; 6=18; 7=10; 8=18; 9=14; 10=10; 11=12; 12=16; 13=12; 14=14; remediation/regression 25). This replaces the old 56-remaining / 101-of-100 estimate, which the owner judged too low for slices 6–14. Planning figures, not commitments; the cap is a ceiling, not a target. Estimates do not permit skipped verification or weakened tests.

## Requirement Coverage (trace.py output, 2026-12-08, slice 5.6b)
- Total REQ IDs: 131
- Covered by automated test names/tags: 60
- Covered by manual test: 0
- Uncovered: 71 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. 5.6b added LIC-07/LIC-08 AUTO and kept UXX-03 AUTO; the +2 AUTO versus 5.6 are LIC-07 and LIC-08.

## Defect Counts by Severity (2026-12-08 slice 5.6b, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.6b |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slice 9/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-08, slice 5 iteration 5.6b)
- Scope: reviewed and restored the three preserved Part A files from `%TEMP%\opencode\5_6b` (`FeatureFlags.cs` 24, `BrandingViewModel.cs` 46, `BrandingFeatureTests.cs` 117) plus one new SEC-01/LIC-07 non-disclosure test; **187 code+test lines**, inside the firm ~250 cap. Tests were copied first and failed to compile before production restore.
- Final gates on the exact final tree: full .NET **422/422** (411 baseline + 11), zero failed/skipped (1 m 37 s); Deno **43/43** plus central baseline **18/18**; secret scan clean **524 files/15 rules**; SQL/master hashes OK; trace **60 AUTO / 71 UNCOVERED**, expected exit 1 (LIC-07/LIC-08 now AUTO, UXX-03 retained).
- Branding: trimmed display_name bounded to 120 and absolute https-only logo_url bounded to 2048, both HTML-escaped; loading/content/empty/error/offline states; the ViewModel has no fetch path and exposes no activation token/anon key/device id.
- Feature flags: pure gate for exactly fingerprint, barcode, cash_drawer, thermal_printer, inventory, multi_branch; unknown/missing/false/null off; `printer_port`-style per-PC hardware choices cannot be enabled by the token.
- UXX-03: 5.5 banner and finish-setup state surfaces re-asserted in the same suite; WPF visuals remain unclaimed.
- Mutation check: letting unknown flags through (`Known.Contains(flag) || true`) made `LIC08_FeatureGate_KnownOnly` RED (**1 failed**); exact restore (SHA256 match) plus timestamp-forced rebuild GREEN 11/11; no residual mutation.
- Self-critique (no reviewer dispatched by owner instruction): logo validation, unknown/per-PC flags, secret non-disclosure, escaped bounds, 5.5 state surfaces and scanner false positive checked against runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** product findings. The scanner flag was a test fixture variable name, fixed without weakening a rule.
- NOT VERIFIED: WPF visuals, real GoTrue/email (ADR-001), live backup/restore transport (slice 11; D10 local restore/outbox contract tested only), real deployment.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.6 Part B fault/security, 334 lines; 5.5 banners/finish-setup, 347 lines; 5.4d pull protection/real-harness PIN proof, 350 lines; 5.4c queued RPC/scrub/redaction, 402 lines; 5.4b local PIN set/reset, 341 lines; 5.4 offline PIN/elevation, 305 lines; 5.3 per-actor sessions, 286 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.6b: COMPLETE for LIC-07/LIC-08/UXX-03.** `FeatureFlags` pure six-flag gate, `BrandingViewModel` bounded/escaped branding with all states and no fetch path, and 5.5 banner/finish-setup state re-assertion are in `BrandingFeatureTests` (11 tests). **NEXT is slice 5 independent review (DeepSeek, own session)**; do not start slice 6 until the owner approves the review outcome. R4S-7 desktop request model remains deferred to slice 9 (owner recorded in CRITIC_LOG.md); ADR-013 stands.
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

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 3267 nodes, 8548 edges, 156 communities (2026-12-08, slice 5.6b). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning (command exits 1 on that warning after writing the graph); no LLM used.

## NEXT ACTION
slice 5 independent review (DeepSeek, own session)

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.6b and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.6b is complete at **187 code+test lines** with 11 branding/feature/UXX-03 tests. Exact NEXT ACTION: **slice 5 independent review (DeepSeek, own session)**. Review the full slice-5 scope and diff against MASTER_PROMPT section 3 and 4.1; do not create or move any tag, and do not start slice 6 until the owner approves the review outcome.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 422). Harness bootstrap: `& .\tools\harness\setup_harness.ps1` (idempotent, 30s health retry, start-if-stopped, NOTICE suppressed).
4. `opencode.json` stays uncommitted. 5.6b committed `FeatureFlags.cs`, `BrandingViewModel.cs` and `BrandingFeatureTests.cs`; Part A temp files are no longer needed for resume. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 desktop request model is deferred to slice 9 (owner in CRITIC_LOG.md) and its Edge operation is slice 12; ADR-013 stands; STF06-PASSWORD forced-change design remains later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Branding/feature-flag ViewModels are delivered; WPF visual binding remains later and is not verified; release signature verification/update application remain slice 11. Budget is now **250** (owner amendment 2026-12-08, BUDGET_AMENDMENT.md); 47 used, projected ≈197/250, so no later iteration has to be merged or dropped to fit the cap. No verification may be skipped.
