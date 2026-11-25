# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000) | in_progress | 3 | 2026-11-25 |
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
- Total iterations used: 24
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual so far: 3.1, 3.2, 3.2b, 3.3, 3.3r, 3.3s, 3.4, 3.5, 3.6, 3.6b, 3.7 = 11.)

## Requirement Coverage (trace.py output, 2026-11-25, slice-4 iteration 4.3)
- Total REQ IDs: 131
- Covered by automated test names/tags: 42 (new scoped coverage: LIC-09 heartbeat announcements/release rollout; ADM-13 support-grant status; LIC-02/06/10 and SEC-06 heartbeat coverage extended)
- Covered by manual test: 0
- Uncovered: 89 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-25, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 |
| MEDIUM | 4 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract |
| LOW/MINOR | 16 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit |

## Last Verification Summary (2026-11-25, slice-4 iteration 4.3)
- STEP 0 passed: central/salon harness PostgREST 3000/3001 HTTP 200; Deno **9/9** and baseline full suite **281/281**. Only `opencode.json` was initially modified and remains uncommitted.
- Tests-first RED: missing heartbeat Deno module and missing C# heartbeat vector both failed. Final Deno check clean, documented `tools/test_functions.ps1` **14/14**, full .NET **281/281** (1 m 36 s). All raw output is in TEST_EVIDENCE.md.
- LIC-02/06/10: pure injected heartbeat + real central PostgREST adapter accepts valid/59-day tokens, rejects 61-day/tampered/wrong-kid/wrong-algorithm/unknown/revoked tokens with one generic shape, never signs/writes for revoked devices, and returns a fresh C#-verifiable token/server_time/state/branding/features. Suspended salons get `suspended=true`.
- D14/SEC-06: strict bounded request validation stores only device/health counts, version, numeric drift/last seen and backup fields. Active announcements, deterministic rollout-filtered newest release with stored sha256/signature passthrough, and real support-grant status are green. No application logs or integration `error_logs` rows contain client secrets/content.
- Reproducible test gate resolves `SALON_HARNESS_PSQL` or the harness PostgreSQL path, preflights both ports, and scopes `--allow-run` to that binary. Mutation `60`→`61` days failed **0/1** and was restored. STEP 4 self-critic A43-1..A43-6 all closed, including future-backup rejection and immediate revoked-device refusal.
- Actual 4.3 code+test count: **385 changed lines** (365 additions + 20 deletions), inside the ~400 cap; all scope items fit, no 4.3b split. Open defect counts unchanged: 0 CRITICAL / 0 HIGH / 4 MEDIUM / 16 LOW.
- NOT verified: live deployed environment startup, real Supabase/GoTrue or UI; templates/create-staff-login (4.4), support-grant creation/migration 000 and remaining slice-4 work. No SQL, master prompt, `global.json`, `Directory.Build.props` or tag changed.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2255 nodes, 5803 edges, 128 communities (2026-11-25, slice-4 iteration 4.3). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 iteration 4.4: templates and create-staff-login. Start from CRITIC_LOG slice-4 plan item 4.4 and TEST_EVIDENCE 4.3; implement authenticated device-token access to active `service_templates`/`package_templates`, then owner/manager-guarded staff login creation using encrypted `salon_secrets` without exposing the salon service-role key. Iteration 4.3 heartbeat is green (Deno 14/14, .NET 281/281, 385 code+test lines) with real central PostgREST, bounded token expiry/revocation, count-only health, announcements/releases/support status and a C#-verified handler token. Deno command: `& .\tools\test_functions.ps1` (not bare `deno test`). Open MEDIUMs remain F29, R3RR-5, X3-4 residual → slice 14; X3-7 → slice 5. `opencode.json` stays uncommitted. Do not create or move any tag.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 4 iteration 4.3 heartbeat green with real central PostgREST, bounded 60-day token acceptance, revoked refusal, count-only health, announcements/release rollout/support status and handler-produced C# token; self-critic A43-1..A43-6 all closed; external reviewer after commit per owner. NEXT is 4.4 templates + create-staff-login. Slice 3 closed/tagged at `1d6ef29`; open MEDIUM: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 owner slice 5. Open LOW includes prior F10/F11/F27/F28/F30/F36/R3R items plus X3-9/X3-10 owner slice 14; till approval caller/test owner slice 7.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
