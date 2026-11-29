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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 2 | 2026-11-30 |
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
- Total iterations used: 37 (slice 5 iteration 5.2 cap-first complete; 5.2b next)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 7 (5.2b added by the owner's cap-first split); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 37 iterations already used and 58 estimated remaining, projected total = **95/100**, leaving 5 iterations of contingency. Estimates do not permit skipped verification or weakened tests; split work and revise the estimate honestly if scope grows.

## Requirement Coverage (trace.py output, 2026-11-30, slice 5.2)
- Total REQ IDs: 131
- Covered by automated test names/tags: 51
- Covered by manual test: 0
- Uncovered: 80 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-30 slice 5.2 reviewed, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.2 |
|----------|------|---------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | A52-1 salon binding; A52-2 older/equal-time replay; A52-3 concurrent max_seen decrease |
| MEDIUM | 4 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14; X3-7 slice 5.2b) | A52-4 future backup; A52-5 refresh oracle; A52R-1 unbounded lock retry |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-11-30, slice 5 iteration 5.2 reviewed)
- Baseline gate: harness PostgREST 3000/3001 HTTP 200; Deno **43/43** and full .NET **302/302**. Final focused **33/33**, full .NET **335/335** (1 m 47 s), zero skips; final Deno **43/43** (24 s), central content baseline **18/18**; build **0 warnings / 0 errors**.
- Cap-first items **1/3/4/8** are complete: D14 counts-only heartbeat client, NSec-verified atomic token refresh, stored-token offline license provider, and real Deno central-harness proof of refreshed/59-day/61-day/revoked/suspended behavior. Direct hosted Edge/GoTrue/proxy interop remains unverified (ADR-001).
- Refresh validation binds salon/device/branding/features/server state, rejects older and differing equal-time replay, and preserves the exact prior activation with zero saves on every invalid response. Responses are bounded to 256 KiB; errors/results contain no token, key or fingerprint.
- Real Windows DPAPI `max_seen_utc` uses explicit activation-only initialization, temp+flush+replace, per-path cross-instance/process locking and bounded acquisition. Monotonicity, five-minute rollback checkout denial, stale +14/+30-day states, tamper/deletion fail-closed and persistent-lock failure are tested.
- Independent critique produced A52-1..5; re-critique added equal-time replay and A52R-1. Every HIGH was RED before remediation; final re-critique reports **0 open findings** and approves the cap-first handoff to 5.2b.
- Rollback-skip mutation: **3 failed / 66 passed**, exact restore green. Secret scan clean **488 files/15 rules**; SQL/master hashes OK; trace **51 AUTO / 80 UNCOVERED**, expected exit 1. Graphify rebuilt **2644 nodes / 6752 edges / 146 communities**.
- Code+tests: **528 changed lines** (522 new-file lines + 3 added/3 removed helper lines), 32% over ~400 after seven reviewer findings/remediations. No `/sql/01..04`, master prompt, framework file, vector, dependency or tag changed; `opencode.json` remains uncommitted.
- **5.2b handoff (items 2/5/6/7):** startup/4-hour scheduler with backoff/no-overlap, ViewModel idle orchestration, production drift acknowledgement and real-count `device_sync_status` composition (X3-7), and announcement/release banner data. These are NOT VERIFIED and not claimed complete. 5.3 per-actor sessions starts only after 5.2b.
- Pre-review commit `2125759`; final remediation/record commit follows this approved re-critique. `slice-4-done` remains at **44552bd**; no slice-5 tag exists and none was created or moved.

## Slice 5 carry-forward and current ownership
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM, owner 5.2b):** finish wrong-clock drift handling and `device_sync_status` wiring in desktop sync/auth; heartbeat now returns measured drift data, but production composition is deliberately not claimed in 5.2.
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
Last rebuild: 2644 nodes, 6752 edges, 146 communities (2026-11-30, slice 5.2 reviewed). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.2b: scheduler, idle license/drift status wiring and notices

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.2 and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; cap-first iteration 5.2 is complete at 528 code+test lines with independent re-critique closed. Exact NEXT ACTION: slice 5 iteration 5.2b — scheduler, idle license/drift status wiring and notices. Complete items 2/5/6/7 and X3-7 before 5.3 per-actor sessions. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 335). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue belongs to slices 5.5/12; R4R-2 optional audit-harness cleanup belongs to slice 14.
