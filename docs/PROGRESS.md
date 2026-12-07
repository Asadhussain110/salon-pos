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
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | in_progress | 7 | 2026-12-07 |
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
- Total iterations used: 42 (slice 5 iteration 5.4b ATT-04 separation gate and STF-05 local PIN set/reset complete; queued RPC is 5.4c)
- Budget: 100 (hard cap)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Forward estimate: slice 5 = 10 (5.4c added by the cap-first split of 5.4b, including close-out review); slice 6 = 7; slice 7 = 4; slice 8 = 7; slice 9 = 6; slice 10 = 4; slice 11 = 5; slice 12 = 7; slice 13 = 6; slice 14 = 7. Including 42 iterations already used and 58 estimated remaining, projected total = **100/100**, leaving no contingency. Estimates do not permit skipped verification or weakened tests; any further split needs an owner decision.

## Requirement Coverage (trace.py output, 2026-12-07, slice 5.4b)
- Total REQ IDs: 131
- Covered by automated test names/tags: 57
- Covered by manual test: 0
- Uncovered: 74 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. ATT-01/ATT-04/ATT-06 and STF-05 are now scoped AUTO; queued server `set_staff_pin` remains 5.4c.

## Defect Counts by Severity (2026-12-07 slice 5.4b, see CRITIC_LOG.md)
| Severity | Open | Closed in 5.4b |
|----------|------|----------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | none |
| MEDIUM | 3 (F29 slice 14; R3RR-5 slice 14; X3-4 slice 14) | none |
| LOW/MINOR | 17 (F10; F11; F27; F28; F30; R7-3; R3R-10..R3R-14; R3R-18; RC-2; X3-9; X3-10; R4R-2 slice 14; R4S-7 slices 5.5/12) | none |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-07, slice 5 iteration 5.4b)
- Final gates on the exact final tree: harness PostgREST 3000/3001 HTTP 200; focused ATT/PIN/schema tests **36/36**; full .NET **388/388** (1 m 36 s), zero failed/skipped (370 baseline + 18); Deno **43/43** plus central baseline **18/18**; build **0 warnings / 0 errors**.
- ATT-01/ATT-04/ATT-06: pure gate allows PIN punching only in `pin` mode, refuses it in both fingerprint states with a clear reason, keeps PIN login available, fails closed on unknown methods, and shows/allows add-fingerprint only when fingerprint mode and vendor enablement agree. Add-fingerprint and PIN reset use the 5.3 password grant; add-fingerprint is refused before any password call when the gate is closed.
- STF-05: pure role matrix (owner any staff, manager helpers only, helpers none, inactive/missing actor refused) plus exact 4-8 ASCII digit boundary. Local set/reset writes BCrypt.Net-Next (work factor 6, pgcrypto-compatible) into SQLCipher `staff_private`, resets both `staff_private` counters and `pin_unlock_states`, and writes `staff_pin_audit` (schema v8) with actor/target/operation only. No PIN/hash appears in audit, result rendering or test output.
- Mutation check: temporarily allowed a manager to set manager/owner PINs -> `StaffPinTests` RED **2 failed / 10 passed**; exact restore -> **12/12** green, then full **388/388**. No test was deleted, skipped or weakened.
- Cap-first split: item 4 (queued `set_staff_pin`) is **5.4c**, not partially implemented. OPEN_QUESTIONS `STF05-RPC-OUTBOX` carries the exact v9 outbox-RPC design: envelope, single-row send, terminal scrub, pull protection and real-harness JWT proof. Local hashes therefore remain local-only until 5.4c.
- Self-critique (no reviewer dispatched by owner instruction): actor/target role bypass, inactive/missing actor, malformed PIN, PIN/hash leakage, lockout reset, audit schema and split-boundary risks checked against runtime evidence; **0 new CRITICAL / HIGH / MEDIUM / LOW** findings.
- Secret scan clean **510 files/15 rules**; SQL/master hashes OK; trace **57 AUTO / 74 UNCOVERED**, expected exit 1. Code+tests: **341 touched lines** (332 additions + 9 deletions), inside the firm ~350 cap; docs/evidence excluded.
- Graphify rebuilt after the final code changes; only the pre-existing mobile/linux header warning; no LLM. No `/sql/01..04`, master prompt, global.json, Directory.Build.props or tag changed. No push; `opencode.json` uncommitted/unchanged.
- Prior iteration summaries: see CRITIC_LOG.md slice 5 records (5.4 offline PIN/elevation, 305 lines; 5.3 per-actor sessions, 286 lines) and git history.

## Slice 5 carry-forward and current ownership
- **5.4b (owner cap-first split): COMPLETE for items 1-3.** ATT-04 pure separation gate, add-fingerprint visibility/password gate, STF-05 role/PIN policy and local bcrypt/lockout/audit effect. Item 4 is **5.4c**: queued `set_staff_pin` RPC with `staff_private` pull protection and terminal raw-PIN scrubbing; exact design in OPEN_QUESTIONS `STF05-RPC-OUTBOX`. Then 5.5.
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
Last rebuild: 2997 nodes, 7715 edges, 158 communities (2026-12-07, slice 5.4b). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning; no LLM used.

## NEXT ACTION
slice 5 iteration 5.4c: queued set_staff_pin RPC, staff_private pull protection and terminal PIN scrubbing, then 5.5

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 5.4b and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `in_progress`; iteration 5.4b is complete at **341 touched code+test lines** with owner items 1/2/3 delivered and item 4 split to 5.4c. Exact NEXT ACTION: **slice 5 iteration 5.4c: queued set_staff_pin RPC, staff_private pull protection and terminal PIN scrubbing, then 5.5**. Local PIN hashes/audit remain device-local until 5.4c; no queued RPC or server `verify_staff_pin` parity is claimed. Do not create or move any tag.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 388). Harness bootstrap: `& .\tools\harness\setup_harness.ps1`.
4. `opencode.json` stays uncommitted. 5.4c must follow OPEN_QUESTIONS `STF05-RPC-OUTBOX` exactly: schema v9 outbox op=rpc envelope, same-transaction enqueue, one-at-a-time actor-JWT RPC send, same-transaction terminal payload scrub, exact-PIN error redaction, pending/inflight/dead pull protection and real-harness manager/helper/verify proof. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 reset/reissue and STF06-PASSWORD forced-change design remain later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. Banner ViewModels remain 5.5; release signature verification/update application remain slice 11.
