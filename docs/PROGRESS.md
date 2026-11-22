# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | todo | 0 | - |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000) | todo | 0 | - |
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
- Total iterations used: 11
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-22, slice-2 remediation D)
- Total REQ IDs: 131
- Covered by automated test names/tags: 32 (unchanged set; SEC-03 tests now include the R8-1 typed wrong-key error and the ADR-005 boundary)
- Covered by manual test: 0
- Uncovered: 99 (ALL later slices: sync/screens/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-22, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 |
| MEDIUM | 3 (F25/F26 slice 3, F29 slice 14, F43 tag move pending conditions) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error |
| LOW/MINOR | 7 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note) | 6 historical + C9 + F33/F34 + F44/F45/F46 |

## Last Verification Summary (2026-11-22, slice-2 remediation D)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline 177/177 at recheck commit 039a4bb.
- R8-1 fixed tests-first (RED reproduced the raw `SQLite Error 26` with no mention of the key): a valid but wrong 32-byte key now fails with `LocalDatabaseKeyMismatchException` ("key does not match the database; restore the matching key or a backup. No file was changed."), no key material in any form, DB byte-identical, wrong key file untouched, no sidecar/temp files, and the original key reopens with data intact.
- ADR-005 records the wrong-key-vs-corruption decision and its pinned limit: a decrypt-breakable page 1 with the CORRECT key is misattributed to the key (SQLCipher cannot distinguish); data-page corruption with the correct key stays `LocalDatabaseIntegrityException`. `SEC03_R8_WrongKeyVersusCorruption_BoundaryIsPinned` pins both directions.
- Fresh-context subagent critic returned (no CRITICAL/HIGH): its two MEDIUMs fixed (ADR-005 staged; boundary test added), both LOWs fixed (exact file-set assertion; explicit staging). Full 179/179 (177 + 2 new), build 0/0, scan clean 416 files, hashes OK, trace 32 AUTO / 99 later uncovered. 122 added / 4 removed code+test lines, inside the ~150 cap.
- F40 is now FULLY closed (missing-key + mismatch clauses); R8-1 closed. The independent different-model re-check verdict (F37/F38/F40-missing/F41/F42 PASS, no new CRITICAL/HIGH) plus this remediation means the F43 tag-move conditions are met on the evidence side; the tag move itself is the NEXT ACTION.
- NOT verified here: slice-3 pull worker, real DPAPI on a second account/machine, backup/restore of the key pair (slice 11), any UI path.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1469 nodes, 3265 edges, 92 communities (2026-11-22). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.1 (outbox worker core), awaiting owner approval
- Slice 2 is done: `slice-2-done` was moved once (b29b493 -> d6bdf6a) under owner instruction on 2026-11-22; see the F43 EXECUTED entry in CRITIC_LOG. The tag will never move again.
- Iteration 3.1 scope (pending approval): the outbox push worker core in `desktop/Salon.Sync/` — pending-row batching per D4 (≤ 50 consecutive inserts of one table, `POST /rest/v1/{table}?on_conflict=id` with `Prefer: resolution=ignore-duplicates,return=minimal`), failure classes (network/backoff, auth, license, dependency, conflict, validation), inflight reset honoring retained attempts/next_attempt_at (F45), against the local PostgREST harness (ADR-001; not real GoTrue).
- The pull side of slice 3 MUST follow ADR-004: apply pulled rows only inside `LocalDatabase.BeginPullTransaction()` (BEGIN IMMEDIATE + defer_foreign_keys; commit is the integrity gate), bind Guids as typed parameters in any raw SQL (interpolated Guid literals silently match nothing — see TEST_EVIDENCE). First files: `desktop/Salon.Sync/`, `desktop/Salon.Data/LocalPullTransaction.cs` (contract), `desktop/Salon.Tests/OutboxTests.cs`.
- `opencode.json` stays uncommitted.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F43 conditions tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
