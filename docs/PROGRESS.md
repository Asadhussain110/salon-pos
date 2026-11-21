# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | in_progress (remediation; old slice-2-done tag retained until final gate) | 6 | 2026-11-21 |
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
- Total iterations used: 9
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-21, slice-2 remediation B)
- Total REQ IDs: 131
- Covered by automated test names/tags: 32 (iter-3's 28 + BIL-11 + SYN-08 + FIN-14 + FIN-15; FIN-05/ATT-12 were already AUTO)
- Covered by manual test: 0
- Uncovered: 99 (ALL later slices: sync/screens/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-21, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 |
| MEDIUM | 5 (F25/F26 slice 3, F29 slice 14, F41/F43 remediation C) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40 |
| LOW/MINOR | 6 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5) | 6 historical + C9 + F33/F34 + F44/F45/F46 |

## Last Verification Summary (2026-11-21, slice-2 remediation B)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline 169/169 at commit 44a0d4d.
- F40 existing-DB/missing-key bug reproduced red, then fixed with exact `LocalDatabaseKeyMissingException` ("key missing, restore from backup"), no generated replacement/temp key, original-key restore, and first-run creation coverage.
- F39 ADR-003 + abandoned checkout test prove bill/outbox rollback and permanent gap D1-000001→D1-000002. F44 exact eight-field staff_private payload and safe rendering tested. F45 KEEP attempts/backoff decision pinned. F46 duplicate IDs mapped to R2-O1..R2-O3 with unique current F32/F33/F34 definitions.
- Focused suites 30/30; final full suite 173/173; build 0 errors/0 warnings; code+tests 123 changed lines.
- scan_secrets clean 413 files/15 rules; check_sql_hashes all OK; trace 32 AUTO/99 later uncovered (exit 1 expected).
- Deliberately removing the F40 guard reproduced SQLite error 26; restored and green. Fresh-context review unavailable (service error), so self-critique is documented and no independent pass/4.1 claim is made.
- Graphify rebuilt: 1419 nodes, 3105 edges, 90 communities. No SQL/master/global.json/Directory.Build.props edits; opencode.json remains uncommitted. No tag moved.
- F39/F40/F44/F45/F46 closed; F41/F43 remain remediation C. Current CRITICAL/HIGH open count is 0 at this writing.
- NOT verified here: slice-6 two-commit checkout UI orchestration, real logging services/support/export projections, slice-3 worker honoring backoff, and final independent slice review.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1419 nodes, 3105 edges, 90 communities (2026-11-21). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
remediation C: F41 real foreign keys, F43 tag decision, then independent re-check and tag
- Start from the new `slice-2 remediation B: ...` commit after session-end. F41 first: configure real `/sql/02` foreign keys in the EF local model and add a NEW ordered/idempotent local schema upgrade (version 3; never edit versions 1-2), preserving existing data and F31's mid-pull orphan behavior with a documented safe pull mechanism and tests.
- First files: `desktop/Salon.Data/SalonDbContext.cs`, `LocalSchema.cs`, `LocalDatabase.cs`, `LocalMirrors.cs`; `desktop/Salon.Tests/LocalDatabaseTests.cs`, `LocalDataSchemaTests.cs`, `LocalMirrorParityTests.cs`. Prove actual `pragma_foreign_key_list` rows and real constraint enforcement, not tautologies.
- Then final full verification + 4.1 checklist + independent re-check. F43: only on the final remediation commit after all findings are closed/owned and the suite is green, evaluate the one permitted tag move from old `b29b4934ef3ba9ec5ccfffc5dc9b5a9825530637` to that final commit and record old/new/reason in CRITIC_LOG. Never move it again.
- Do not begin slice 3 without explicit approval. Remediation B did NOT move any tag.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
