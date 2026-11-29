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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 1 | 2026-11-29 |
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
- Total iterations used: 36 (slice 5 iteration 5.1 complete; 5.2 next)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 6; slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including the 35 iterations already used, projected total = **94/100**, leaving 6 iterations of contingency. Estimates do not permit skipped verification or weakened tests; split work and revise the estimate honestly if scope grows.

## Requirement Coverage (trace.py output, 2026-11-29, slice 5.1)
- Total REQ IDs: 131
- Covered by automated test names/tags: 51
- Covered by manual test: 0
- Uncovered: 80 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-29 slice 5.1 reviewed, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.1 |
|----------|------|---------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 4 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14; X3-7 slice 5.2) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | F36 single-instance guard + deterministic first-key race recovery |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-11-29, slice 5 iteration 5.1 reviewed)
- Baseline gate: `slice-4-done`=44552bd; harness PostgREST 3000/3001 HTTP 200; Deno **43/43** and full .NET **281/281**. Slice 5 marked `in_progress`; six-iteration plan and 94/100 forward budget are recorded.
- Tests were RED first, then **21/21 focused**. Final full .NET **302/302** (1 m 5 s), zero skips; final Deno **43/43** (17 s), central content baseline **18/18**; build **0 warnings / 0 errors**.
- Activation client accepts committed Deno tokens and enforces canonical base64url, Ed25519, fresh-token expiry and signed device/branding/features before storage. Tamper, encoding-only tamper, wrong kid/algorithm, expired token and device mismatch fail closed. Responses are limited to 64 KiB; malformed/status/transport cases never persist.
- Real Windows DPAPI passed. Cancellation and Windows rename failure preserve prior activation with no temp residue. F36 CLOSED: synchronized first-key creators read the atomic winner, and a real two-process WPF probe kept the first running while the second exited 0; first cleanup also exited 0.
- Independent review found **3 HIGH + 3 MEDIUM** (A51-1..6); all were refined and independently closed (A51-2 rejected as outside LIC-02/D13's HTTPS trust boundary). Final review: **0 open findings**, handoff to 5.2 approved.
- Signature-skip mutation: **6 failed / 48 passed**, exact restore green. Secret scan clean **485 files/15 rules**; SQL/master hashes OK; trace **51 AUTO / 80 UNCOVERED**, expected exit 1. Graphify rebuilt **2542 nodes / 6411 edges / 150 communities**.
- Code+tests: **448 changed lines (460 added / 12 removed)**, 12% over ~400 after six reviewer findings added 12 regression cases and real App composition. No `/sql/01..04`, master prompt, framework file, vector, dependency or tag changed; `opencode.json` remains uncommitted.
- NOT VERIFIED: hosted Edge/GoTrue/cloud proxy interop and production credentials. Real WPF single-instance behavior is verified; activation workflow UI, heartbeat, staff sessions/PIN, finish-setup and desktop/portal UI remain unverified. Central migrations 000-004 still require human review before deployment.
- Initial pre-review commit `7fb4438`; refinement commit `a99f5a8`. Final verified code+tests: **448 changed lines (460 added / 12 removed)**. NEXT ACTION remains exactly `slice 5 iteration 5.2: heartbeat client and license state`. `slice-4-done` remains at **44552bd**; no slice-5 tag exists and none was created or moved.

## Slice 5 carry-forward and current ownership
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM, owner 5.2):** finish wrong-clock drift handling and `device_sync_status` wiring in desktop sync/auth.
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
Last rebuild: 2542 nodes, 6411 edges, 150 communities (2026-11-29, slice 5.1 reviewed). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.2: heartbeat client and license state

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.1 and TEST_EVIDENCE.md top section. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.1 activation client is complete at 448 code+test lines with independent review closed. Exact NEXT ACTION: slice 5 iteration 5.2 heartbeat client and license state. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 302). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue belongs to slices 5.5/12; R4R-2 optional audit-harness cleanup belongs to slice 14.
