# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | in_progress (remediation C complete; old slice-2-done tag retained until final gate) | 7 | 2026-11-22 |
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
- Total iterations used: 10
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-22, slice-2 remediation C)
- Total REQ IDs: 131
- Covered by automated test names/tags: 32 (unchanged set; SEC-03/SYN-06 tests now include FK parity and the v3 upgrade)
- Covered by manual test: 0
- Uncovered: 99 (ALL later slices: sync/screens/functions/portal/mobile/hardening)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-22, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 |
| MEDIUM | 4 (F25/F26 slice 3, F29 slice 14, F43 tag move pending conditions) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40 + F41 real local FKs |
| LOW/MINOR | 7 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note) | 6 historical + C9 + F33/F34 + F44/F45/F46 |

## Last Verification Summary (2026-11-22, slice-2 remediation C)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline 173/173 at commit 2a13bd4.
- F41 fixed tests-first (RED reproduced 0 FKs / orphan accepted): all 75 in-scope /sql/02 foreign keys are declared verbatim in SalonDbContext and physically enforced (pragma_foreign_key_list parity + orphan insert rejected with SQLite 19). F42 mechanism extended to schema version 3: legacy no-FK DBs upgrade losslessly (branch/device/customer sentinels survive, missing `bills` healed empty), legacy orphans abort fail-closed deterministically.
- F31 rewritten on a real constraint: ADR-004 `LocalPullTransaction` (BEGIN IMMEDIATE + defer_foreign_keys); mirror answers mid-pull, self-heals when the parent arrives in the same transaction; unresolved orphan cannot commit; same insert rejected outright outside a pull. Slice 3's pull worker must use this contract.
- Fresh-context subagent critic RETURNED (first time in the slice): no CRITICAL/HIGH; its MEDIUM (untested healing claim) and four LOWs fixed, one LOW logged (R7-3). Full 177/177 (173 + 5 new − 1 tautology), build 0/0, scan clean 415 files, hashes OK, trace 32 AUTO / 99 later uncovered. Mutation check + 3 adversarial probes (incl. physical ON DELETE CASCADE) in TEST_EVIDENCE.
- F43 decision recorded in CRITIC_LOG: target = the `slice-2 remediation C` commit, move once only after a different-model independent re-check passes and 0 open CRITICAL/HIGH. NO tag moved in this session.
- Cap overage honestly recorded: ~704 code+test lines vs the ~400 cap (75 mechanical FK declarations + legacy-upgrade test machinery irreducible for F41+F42+F31 together).
- NOT verified here: slice-3 pull worker honoring ADR-004, different-model independent re-check, slice-6+ UI work, real logging services.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 1419 nodes, 3105 edges, 90 communities (2026-11-21). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
independent re-check by a different model, then move slice-2-done once
- Run an independent re-check of the WHOLE slice (commits f48d71b..HEAD, the `slice-2 remediation C: real local foreign keys and deferred pull transactions` commit) using a DIFFERENT model than the sessions/critics that wrote it, against master prompt section 3 and 4.1. The STEP 4 critic of remediation C (ses_e00831a12ffefO0IaKTKNnhtR3) is the same model and does NOT satisfy this gate.
- If it passes with no new CRITICAL/HIGH (open counts are currently 0 CRITICAL / 0 HIGH / 4 MEDIUM: F25/F26 slice 3, F29 slice 14, F43 tag move; see CRITIC_LOG F43 decision): move `slice-2-done` ONCE from `b29b4934ef3ba9ec5ccfffc5dc9b5a9825530637` to the remediation-C commit (`git log -1 --grep "slice-2 remediation C"`), mark slice 2 done, and never move it again. If it fails: fix first, re-target the new final commit with the same conditions.
- Then begin slice 3 (Salon.Sync). Its pull worker MUST follow ADR-004: apply pulled rows only inside `LocalDatabase.BeginPullTransaction()` (BEGIN IMMEDIATE + defer_foreign_keys; commit is the integrity gate), bind Guids as typed parameters in any raw SQL (interpolated Guid literals silently match nothing — see TEST_EVIDENCE), and honor the retained attempts/next_attempt_at on inflight reset (F45). First files: `desktop/Salon.Sync/`, `desktop/Salon.Data/LocalPullTransaction.cs` (contract), `desktop/Salon.Tests/OutboxTests.cs`.
- Do not begin slice 3 without explicit approval. Remediation C did NOT move any tag; `opencode.json` stays uncommitted.

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F43 conditions tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
