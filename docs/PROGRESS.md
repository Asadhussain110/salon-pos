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
- Total iterations used: 35
- Budget: 100
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out). Slice 5 has not started.

## Requirement Coverage (trace.py output, 2026-11-29, close-out)
- Total REQ IDs: 131
- Covered by automated test names/tags: 51
- Covered by manual test: 0
- Uncovered: 80 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-29 close-out, see CRITIC_LOG.md)
| Severity | Open | Closed in close-out |
|----------|------|---------------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 4 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14; X3-7 slice 5) | R4C-5/R4C-6/R4C-7 |
| LOW/MINOR | 18 (F10; F11; F27; F28; F30; F36; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5/12) | R4C-1/R4C-2/R4C-3/R4C-4; R4R-1 claim corrected and genuinely closed |
| UNTRIAGED | 0 | R4-V1..R4-V3 record-only disposition (details never committed; BOM guard + sequential-run mitigation) |

## Last Verification Summary (2026-11-29, close-out)
- R4C-1/R4C-2 reproduced on the unmodified suite: `error_logs 0→3`, `app_releases 0→1`; the new baseline gate then failed `3→6` / `1→2`. Exact owned-marker cleanup and the corrected beta sha256 key kept all 18 central fixture tables flat for three green runs (their historical baseline was 9/3, not zero).
- R4C-3: uppercase-stored revoked-fingerprint test was RED (42 passed/1 failed), then GREEN with additive central migration 004; code stays unused, revocation unchanged and one device remains. Migration 004 is local-only and HUMAN REVIEW REQUIRED.
- R4C-4: merged-NOTICE setup changed from exit 1 to exit 0; a deliberate real missing-table psql error still exited 1 and the shim hash was restored.
- Independent critique found R4C-5/R4C-6/R4C-7 (case-variant duplicate ordering, direct RPC coverage, count-only baselines); all were refined. Both RPC-specific reversions turned the test RED, and a same-count plan-content mutation turned the hash gate RED; sources/data were restored.
- Restored Deno: **43/43 three times** (17/20/18 s), zero failures and `Central fixture content baseline unchanged: 18/18` each time. Full .NET: **281/281** (1 m 9 s), zero skips. Baseline before changes was Deno 42/42 and .NET 281/281.
- Secret scan clean **480 files/15 rules**; SQL/master hashes OK; trace **51 AUTO / 80 UNCOVERED**, exit 1 expected. Salon build still includes only migration 000; migration 004 applied twice locally by the central harness.
- R4-V1..R4-V3 closed record-only: original details never committed; mitigated by the BOM guard covering `sql/migrations` and the one-test-run-at-a-time rule. R4R-1's earlier FIXED and zero-row interpretations are explicitly corrected in CRITIC_LOG.md and TEST_EVIDENCE.md.
- Code+test/scripts: **62 added / 8 removed lines** (SQL/docs/evidence excluded), below the ~100-line cap. No assertion was lowered; no `/sql/01..04`, master prompt, framework file or tag changed; `opencode.json` remains uncommitted.
- NOT VERIFIED: real Supabase and GoTrue, the real Edge runtime, and migrations 000-004 awaiting human review before any deployment; real ingress XFF, production v1-secret re-encryption and desktop/portal UI also remain unverified.
- `slice-4-done` was created once at **44552bd** after the green close-out; the following tag-note/ledger commit contains no product changes.

## Slice 5 carry-forward (planning only; slice 5 not started)
- **X3-7 (MEDIUM, owner slice 5):** finish wrong-clock drift handling and `device_sync_status` wiring in desktop sync/auth.
- **R4S-7 (LOW, owners slices 5/12):** add a safe manager/owner temporary-password reset or reissue flow for a lost successful create-staff-login response; creation retry remains 409.
- **F29 (MEDIUM, owner slice 14):** replace full-table in-memory dues/open-bill mirror reads with measured bounded queries.
- **R3RR-5 (MEDIUM, owner slice 14):** design and measure keyset/bounded-backlog pending-outbox reads while preserving blocked-dependency semantics.
- **X3-4 (MEDIUM, owner slice 14):** design and regression-test immediate canonical field merge after ID remap for two-PC unsent edits; ADR-006 currently documents conditional convergence only.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2435 nodes, 6204 edges, 144 communities (2026-11-29, close-out). `graphify-out/` is gitignored.

## NEXT ACTION
slice 5 iteration 5.1 planning (desktop auth, activation, licensing; Kimi), awaiting owner approval

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md close-out and TEST_EVIDENCE.md final section. Run no test concurrently with another session.
2. Slice 4 is done at tag `slice-4-done` (44552bd). Do not start implementation: the exact NEXT ACTION is slice 5 iteration 5.1 planning (desktop auth, activation, licensing; Kimi), awaiting owner approval.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 281). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue belongs to slices 5/12; R4R-2 optional audit-harness cleanup belongs to slice 14.
