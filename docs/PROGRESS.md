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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 5 | 2026-11-30 |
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
- Total iterations used: 40 (slice 5 iteration 5.3 per-actor sessions complete; 5.4 offline PIN unlock and elevation next)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 8 (5.2c added by the owner's second cap-first split); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 40 iterations already used and 57 estimated remaining, projected total = **97/100**, leaving 3 iterations of contingency. Estimates do not permit skipped verification or weakened tests; split work and revise the estimate honestly if scope grows.

## Requirement Coverage (trace.py output, 2026-11-30, slice 5.3)
- Total REQ IDs: 131
- Covered by automated test names/tags: 53
- Covered by manual test: 0
- Uncovered: 78 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. SEC-04 is scoped online-auth coverage only; PIN throttling remains 5.4.

## Defect Counts by Severity (2026-11-30 slice 5.3, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.3 |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-11-30, slice 5 iteration 5.3)
- Baseline and final gates: harness PostgREST 3000/3001 HTTP 200; Deno **43/43** plus central baseline **18/18**; full .NET baseline **352/352**, final **361/361** (1 m 19 s), zero skips; build **0 warnings / 0 errors**.
- D3 per-actor sessions: first online email/password sign-in against the salon Auth contract; memory-only access tokens; per-staff/per-PC DPAPI refresh-token files; atomic temp+flush+replace rotation; invalid/reused refresh requires password without a retry loop; per-actor single-flight refresh; two-actor isolation; existing highest-role sync-down selector integrated. Real GoTrue remains **not verified** (ADR-001).
- Four save-step fault injections (protect/write/flush/rename) preserve the previous token and leave no temp file. Real Windows DPAPI round-trip and credential/file/error redaction pass. Existing Salon.Sync one-401-refresh/pause behavior remains green; offline PIN unlock/throttling and STF-05 remain 5.4.
- Self-critique (no reviewer dispatched by owner instruction): five adversarial risk classes checked with runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings. STF06-PASSWORD forced-change flow remains explicit in OPEN_QUESTIONS, not silently claimed.
- Mutation check: drop keep-previous-token rule -> RED **3 failed / 6 passed** (write/flush/rename; protect fires earlier), exact restoration -> focused **9/9** and full **361/361**.
- Secret scan clean **495 files/15 rules**; SQL/master hashes OK; trace **53 AUTO / 78 UNCOVERED**, expected exit 1 (new scoped SEC-04 AUTO; STF-05 still UNCOVERED).
- Code+tests: **286 lines** (150 production + 136 tests), inside the firm ~350 cap; all six scope items delivered, no 5.3b split. No `/sql/01..04`, master prompt, framework, dependency or tag changed. No push; `opencode.json` uncommitted/unchanged.
- Graphify rebuilt **2883 nodes / 7439 edges / 146 communities**; one pre-existing mobile/linux runner header syntax warning; no LLM used. Actual WPF sign-in presentation and hosted GoTrue interop are not claimed. NEXT ACTION is 5.4 offline PIN unlock and elevation.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.2c notices, 266 additions + 11 deletions; 5.2b scheduler/status, 507 lines) and git history.

## Slice 5 carry-forward and current ownership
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
Last rebuild: 2883 nodes, 7439 edges, 146 communities (2026-11-30, slice 5.3). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.4: offline PIN unlock and elevation

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.3 and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.3 is complete at **286 code+test lines**, with all six per-actor-session scope items delivered and no 5.3b split. Exact NEXT ACTION: **slice 5 iteration 5.4: offline PIN unlock and elevation**. SEC-04 AUTO is scoped to online invalid-refresh/no-loop behavior only; real GoTrue and hosted rate limits remain not verified. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 361). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue and STF06-PASSWORD forced-change design remain later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Banner ViewModels remain 5.5; release signature verification/update application remain slice 11.
