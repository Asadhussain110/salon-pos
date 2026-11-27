# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000) | in_progress | 6 | 2026-11-27 |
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
- Total iterations used: 27
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual: 11. Slice 4 so far: 4.1, 4.2, 4.3, 4.4, 4.4b, 4.5 = 6.)

## Requirement Coverage (trace.py output, 2026-11-27, slice-4 iteration 4.5)
- Total REQ IDs: 131
- Covered by automated test names/tags: 48 (new scoped coverage: ADM-15 migration 000; ADM-13 grant lifecycle/logging added to existing heartbeat status)
- Covered by manual test: 0
- Uncovered: 83 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-27, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 + A44-1/A44-2 + A45-1 revoke guard |
| MEDIUM | 5 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5; A45-8 support-grant concurrent check/insert boundary → 4.6 reviewer + human SQL review) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract + A44-3..A44-5 + A45-2..A45-6 |
| LOW/MINOR | 16 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit + A44-6/A44-7 + A45-7 |

## Last Verification Summary (2026-11-27, slice-4 iteration 4.5)
- STEP 0: both PostgREST preflights HTTP 200, baseline Deno **23/23**, baseline full .NET **281/281** (2 m 2 s). Tests-first RED: TS2307 on missing `support-grant/mod.ts`; first generated run **24 passed / 3 failed**, refined through A45-1..A45-7.
- Final deno check clean, documented `tools/test_functions.ps1` **27/27** (23 + 4 support/migration tests), full .NET **281/281** (1 m 20 s), secret scan clean **473 files/15 rules**, SQL/master hashes OK, trace **48 AUTO / 83 uncovered** (expected exit 1). Raw output in TEST_EVIDENCE.md.
- ADM-13/SEC-07: owner-only create/status/revoke through reused device-token + PostgREST-verified salon JWT auth; exact 24 h, sequential second-active 409, real central `support_grants`, count/action/named-staff-UUID-only `support_access_log`, expired/revoked denial through real `has_support_grant`, and heartbeat reading a function-created grant. No grant ids, credentials or personal/free text in logs; audit outage blocks mutation.
- K12/ADM-15: additive idempotent forward-only migration 000 applied ONLY to local central+salon; one unchanged version/applied_at row after two applies, deterministic salon build inclusion (two identical SHA-256 builds), RLS enabled, service-role read allowed and anon/authenticated read+write denied through real salon PostgREST. Listed HUMAN REVIEW REQUIRED in SQL_CHANGE_REQUESTS.md.
- Required mutation: allowing a manager made pure and real denial tests fail **2 passed / 2 failed**; exact owner guard restored. Actual code+test count **268 changed lines** (262 additions + 6 deletions), inside ~400 cap. Graphify **2385 nodes / 6085 edges / 131 communities**.
- OPEN A45-8 MEDIUM: active-grant status check and insert are not transactional across isolates; sequential refusal is proven, strict concurrent singleton semantics need the proposed human-reviewed central RPC/advisory lock. Open defects: 0 CRITICAL / 0 HIGH / 5 MEDIUM / 16 LOW.
- NOT verified: real Supabase/GoTrue/deployment, desktop Allow Support (slice 5), portal diagnostics and D12 maintenance (slice 12). No 01..04, master prompt, `global.json`, `Directory.Build.props` or tag changed; `opencode.json` remains uncommitted.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2385 nodes, 6085 edges, 131 communities (2026-11-27, slice-4 iteration 4.5). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 iteration 4.6: end-to-end tests of all five functions, then the independent DeepSeek review. Start with docs/CRITIC_LOG.md A45-8 (support-grant concurrent check/insert boundary) and SQL_CHANGE_REQUESTS.md migration 000 + proposed transactional central RPC; do not apply any SQL outside the local harness. Iteration 4.5 is green (Deno 27/27, .NET 281/281, 268 code+test lines): owner-only exact-24h grant create/status/revoke, audit-safe real rows, heartbeat interoperability, and migration 000 idempotence/RLS/build inclusion. Deno command: `& .\tools\test_functions.ps1` (builds twice and checks identical output; not bare `deno test`). Open MEDIUMs: F29, R3RR-5, X3-4 residual → slice 14; X3-7 → slice 5; A45-8 → 4.6 reviewer/human SQL review. `opencode.json` stays uncommitted. Do not create or move any tag.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 4 iterations 4.1-4.5 green: shared crypto/activate/heartbeat/create-staff-login/templates/support-grant + migration 000. 4.5 adds owner-only 24 h grant lifecycle and count/action/named-actor logs, real heartbeat/expiry/revocation interoperability, and additive idempotent migration 000 in local central+salon/build with client RLS denial. A45-8 is the OPEN MEDIUM concurrent check/insert boundary for 4.6/human SQL review; other open MEDIUM: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 owner slice 5. NEXT is 4.6 all-five-function end-to-end tests then independent DeepSeek review. Open LOW includes prior F10/F11/F27/F28/F30/F36/R3R items plus X3-9/X3-10 owner slice 14; till approval caller/test owner slice 7.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
