# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000/central migration 001) | in_progress | 8 | 2026-11-27 |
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
- Total iterations used: 29
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual: 11. Slice 4 so far: 4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening = 8.)

## Requirement Coverage (trace.py output, 2026-11-27, slice-4 iteration 4.6)
- Total REQ IDs: 131
- Covered by automated test names/tags: 50 (new scoped coverage: ADM-05 real payment trigger/restoration; ADM-06 central block/unblock heartbeat/token claims)
- Covered by manual test: 0
- Uncovered: 81 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-27, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 + A44-1/A44-2 + A45-1 revoke guard |
| MEDIUM | 4 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract + A44-3..A44-5 + A45-2..A45-6 + A45-8 local singleton RPC |
| LOW/MINOR | 16 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit + A44-6/A44-7 + A45-7 |

## Last Verification Summary (2026-11-27, slice-4 iteration 4.7 — harness hardening)
- 4.6 recap (evidence in TEST_EVIDENCE.md): all five handlers green, real all-five-function chain, E3/E8 lifecycles, generic security matrix, exact rate limit, migration 001 singleton proof (10 parallel creates = one 200/nine 409), 33/33 Deno, 281/281 .NET.
- 4.7: committed UTF-8 BOM removed from `tools/harness/supabase_shim.sql` (blob-traced to slice-0 commit 5d0c72d; psql fails on it under single-byte client_encoding — reproduced exit 3). `setup_harness.ps1` now strips a leading BOM defensively when loading any .sql and fails fast with a clear message on harness .sql BOMs (both proven adversarially). Writer audit: only `-Encoding ASCII` writers exist in repo scripts, so no repo writer can reintroduce a BOM.
- Stability: deno 2.9 runs test modules sequentially by default (`--parallel` opt-in), ruling out cross-file contention; the Deno `psql()` helper now retries the PostgREST check 3× and reports the underlying error + exit code/stderr instead of a generic "harness not running".
- Determinism: central DB snapshots before/after 3 consecutive `tools\test_functions.ps1` runs are identical; `error_logs` went 30→0 (NULL-salon refused rows now deleted by the extended create-staff-login/e2e cleanups). Suite: **33/33 × 3 runs** (53.4/20.4/24.4 s), full .NET **281/281** (2 m 15 s), secret scan clean **475 files/15 rules**, SQL/master hashes OK, trace **50 AUTO / 81 uncovered** (expected exit 1). 61 changed code/script lines (cap ~100).
- Fresh-context critic subagent launched on the 4.7 diff; checkpoint committed "review pending" per owner instruction. The critic was LOST (provider capacity exhausted, no findings) — no findings recorded, no self-review substituted; the 4.7 diff (commit 32d35dc) is verified green but UNREVIEWED and is folded into the NEXT ACTION independent review.
- OPEN defects: **0 CRITICAL / 0 HIGH / 4 MEDIUM / 16 LOW** (F29/R3RR-5/X3-4 → slice 14; X3-7 → slice 5). NOT verified: real Supabase/GoTrue/deployment, desktop/portal UI, and the original flaky 3-failure Deno run was not reproduced this session (fix is evidence-based on the swallowed-timeout mechanism). No 01..04, master prompt, `global.json`, `Directory.Build.props` or tag changed; `opencode.json` remains uncommitted.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2396 nodes, 6148 edges, 135 communities (2026-11-27, slice-4 iteration 4.7). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 independent review (DeepSeek, own session)


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 4 iterations 4.1-4.7 green: all five handlers, migration 000 and central migration 001; 4.7 removed the committed shim BOM, hardened setup_harness (defensive strip + fail-fast guard) and the Deno psql helper (3x retried connection check with real errors), and made the suite leave central pristine (error_logs 30→0). The 4.7 fresh-context critic was LOST to a provider capacity error before returning any findings — the 4.7 diff (commit 32d35dc) is verified green but UNREVIEWED and must be covered by the independent review. NEXT is the slice 4 independent DeepSeek review in its own session, then the 4.1 exit gate. Open MEDIUMs: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 owner slice 5. Deno command: `& .\tools\test_functions.ps1`; `opencode.json` stays uncommitted; do not create or move any tag.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
