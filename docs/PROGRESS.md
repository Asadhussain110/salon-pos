# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000/central migration 001) | in_progress | 10 | 2026-11-28 |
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
- Total iterations used: 31
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual: 11. Slice 4 so far: 4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review = 10.)

## Requirement Coverage (trace.py output, 2026-11-28, slice-4 independent review)
- Total REQ IDs: 131
- Covered by automated test names/tags: 50 (new scoped coverage: ADM-05 real payment trigger/restoration; ADM-06 central block/unblock heartbeat/token claims)
- Covered by manual test: 0
- Uncovered: 81 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-28, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 + A44-1/A44-2 + A45-1 revoke guard |
| MEDIUM | 4 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract + A44-3..A44-5 + A45-2..A45-6 + A45-8 local singleton RPC |
| LOW/MINOR | 19 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14; R4R-1 unowned-row cleanup scope, R4R-2 append-only admin_audit_log growth, R4R-3 fixed BOM temp filename - all harness hygiene) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit + A44-6/A44-7 + A45-7 |

## Last Verification Summary (2026-11-28, slice-4 independent review — 3e78a33 + 32d35dc)
- Scope: owner-directed review of ONLY the clock injection and cleanup changes in `3e78a33` and `32d35dc`. All other agent sessions were closed first; the suite was run strictly sequentially.
- Verdict: **0 CRITICAL / 0 HIGH** in both commits. Clock injection is correct and deterministic (one captured instant drives request, handler, token, grant and verify clocks; the handler path has no real-clock read). Cleanup is correct for its intent. Three LOW findings logged: R4R-1 (cleanup deletes some unowned `error_logs`/`app_releases` rows), R4R-2 (`admin_audit_log` grows +83 rows per suite run, so central is not row-identical), R4R-3 (BOM-strip temp copy uses a fixed basename and is never deleted). R4-V1..R4-V6 known from the prior hardening review (0 CRITICAL/HIGH) and not repeated.
- Probes: +1s drift injection made the exact line-138 assertion fail (`"4:-2"` vs `"4:-3"`), proving the oracle; unowned sentinels proved the cleanup ownership scope; BOM fail-fast exited 1 before DB work; psql 18 under WIN1252 reproduced the BOM failure (exit 3) and the strip fixed it (exit 0).
- VERIFY: setup_harness **exit 0 twice** (7 s / 6 s); Deno suite **33/33 x3 before** probes (Deno 13/12/12 s) and **33/33 x3 after** (17/15/15 s) — **0 failures in 6/6**, no flakiness; central fixture tables all 0 after the suite (plans=3, schema_migrations=2 baseline) with `admin_audit_log` growing as recorded; salon DB clean (6 seed users/staff); trace 50 AUTO / 81 uncovered (exit 1 expected), secret scan clean 475 files/15 rules, SQL/master hashes OK.
- Exit-gate position: these two commits are **approved** for the master-prompt 4.1 exit gate on clock-injection/cleanup grounds. NOT verified here: .NET suite (unaffected; last recorded 281/281), real Supabase/GoTrue/deployment, desktop/portal UI. No tag created or moved; `opencode.json` remains uncommitted.

## Verification Summary (2026-11-28, slice-4 stabilisation 2 — deterministic heartbeat harness test)
- Baseline on 528cb90: documented suite passed 33/33 ×5; heartbeat alone failed 1/10 with `Invalid license chronology`. Under four parallel psql CPU workers the exact line-135 assertion failed 3/5 (real test 29/8/8 s), proving the reported flake rather than guessing.
- Cause: line 135 expected real `devices` health `"4:-2"`; `Date.now()+2s` request time raced the later handler clock, so >500 ms changed rounded drift to -3. Separate `Date.now()` calls also broke exact 14-day token chronology in heartbeat and support-grant. The assertion now prints expected and actual; one captured instant drives request/handler/token/grant/verify clocks, and fixture-specific announcement/release rows have owned names and fixed timestamps.
- Performance evidence: every `psql()` repeated a PostgREST health request and spawned psql. Instrumented loaded create-staff-login took 29 s (health up to 5078 ms, spawn up to 5410 ms). Successful health checks are now memoised per database and failures evicted; comparable loaded real test was 12 s. No timeout or assertion changed.
- VERIFY: post-fix loaded heartbeat **5/5 runs green** (real test 2/3/4/9/4 s), focused heartbeat+support **9/9**, documented task **33/33 ×5** (Deno 20/18/17/16/20 s), full .NET **281/281** (2 m 20 s), secret scan clean **475 files/15 rules**, SQL/master hashes OK, trace **50 AUTO / 81 uncovered** (expected exit 1). 46 changed code/test lines (cap ~100); full raw output in TEST_EVIDENCE.md.
- STEP 4 was self-critique (six evidence-backed findings closed) because the owner requires commit BEFORE any reviewer. The 4.7 diff (32d35dc) was UNREVIEWED at that point (closed by the 2026-11-28 independent review above); this stabilisation diff and 4.7 were both handed to that review. No slice-exit/tag claim.
- OPEN defects at that point: **0 CRITICAL / 0 HIGH / 4 MEDIUM / 16 LOW** (now 19 LOW after R4R-1..R4R-3; F29/R3RR-5/X3-4 → slice 14; X3-7 → slice 5). NOT verified: real Supabase/GoTrue/deployment and desktop/portal UI. No 01..04, master prompt, `global.json`, `Directory.Build.props` or tag changed; `opencode.json` remains uncommitted.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2398 nodes, 6151 edges, 141 communities (2026-11-28, slice-4 independent review; no code topology change). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 exit gate (master prompt 4.1); optional LOW harness hygiene R4R-1/R4R-2 may be fixed before or after the gate


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 4 iterations 4.1-4.7, stabilisation 2, and the independent review of 3e78a33 + 32d35dc). The review found 0 CRITICAL / 0 HIGH in the clock-injection and cleanup changes and approved both commits for the 4.1 exit gate; it logged R4R-1..R4R-3 (LOW, harness hygiene) and treated R4-V1..R4-V6 as known from the prior hardening review. Evidence: Deno 33/33 x3 before and x3 after probes (0 failures in 6/6), setup_harness twice green, central fixture tables clean (append-only admin_audit_log grows +83/run). NEXT is exactly `slice 4 exit gate (master prompt 4.1)`. Open MEDIUMs: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 owner slice 5. Deno command: `& .\tools\test_functions.ps1`; `opencode.json` stays uncommitted; do not create or move any tag.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
