# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions (activate, heartbeat, templates, create-staff-login, support-grant + token signing + migration 000) | in_progress | 5 | 2026-11-27 |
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
- Total iterations used: 26
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual: 11. Slice 4 so far: 4.1, 4.2, 4.3, 4.4, 4.4b = 5.)

## Requirement Coverage (trace.py output, 2026-11-27, slice-4 iteration 4.4b)
- Total REQ IDs: 131
- Covered by automated test names/tags: 47 (new scoped coverage: ADM-11 templates vendor-master read with D15 import contract)
- Covered by manual test: 0
- Uncovered: 84 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-25, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + X3-1 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) + FI-7 server-observed mid-send + X3-2/X3-3 + A44-1/A44-2 |
| MEDIUM | 4 (F29 slice 14; R3RR-5 bounded-backlog residual slice 14; X3-4 conditional post-remap field-convergence residual slice 14; X3-7 drift/status production wiring slice 5) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings + FI-1 real external kills + FI-6 audit cleanup + FI-8..FI-11 + X3-5 pull insert-or-ignore + X3-6 documented/tested restart contract + A44-3..A44-5 |
| LOW/MINOR | 16 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14; X3-9 transient-response taxonomy slice 14; X3-10 SQLite busy classification slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding + X3-8 stale page-rollback comment + X3-11 line-count audit + A44-6/A44-7 |

## Last Verification Summary (2026-11-27, slice-4 iteration 4.4b)
- STEP 0: both PostgREST preflights HTTP 200, baseline Deno **19/19**, baseline full .NET **281/281** (1 m 48 s).
- Tests-first RED: `deno check` failed TS2307 on the missing `templates/mod.ts` module before implementation. Final deno check clean, documented `tools/test_functions.ps1` **23/23** (19 + 4 new templates tests), full .NET **281/281** (1 m 12 s), secret scan clean **467 files/15 rules**, SQL/master hashes OK, trace **47 AUTO / 84 uncovered** (expected exit 1). Raw output in TEST_EVIDENCE.md.
- ADM-11/D15: pure injected `templates` handler reuses the 4.4 auth model by import (Ed25519 device token + active central device/salon + AES-decrypted salon service-role key + salon JWT verified server-side through real `my_staff_id()` + service-role caller re-read). Owner/manager only. New `TemplatesVendor` port reads exactly active central `service_templates`/`package_templates` (strict row validation, 5000-row fail-closed cap), derives the distinct sorted categories projection and embedded package-item entries, and never queries or returns salon business data.
- Response contract: every response carries `import_rule` (source='admin', id_field='admin_template_id', mode='add_missing', never_overwrite_local_prices) and rows carry `admin_template_id` + invariant-string default prices (ADR-008). Real two-DB integration returns only the seeded active vendor rows (inactive excluded) and refuses helper 403, forged salon JWT 401, wrong salon 403; the vendor list is never read for a refusal.
- Required mutation: letting a helper fetch templates (adding "helper" to the role guard) made both helper tests fail **2 passed / 2 failed**; exact guard restored and final gates green. Self-critic A48-1..A48-7 dispositioned (A48-5/A48-6 are owned OPEN_QUESTIONS notes ADM11-READONLY/ADM11-PACKAGE-ITEMS). Actual code+test count **266 changed lines** (265 additions + 1 deletion), ~6% over the ~250 cap, disclosed.
- NOT verified: real Supabase/GoTrue (documented auth shim; MANUAL_TESTS.md now says "real GoTrue not verified"), portal push/`template_pushes`, client import UI, live deployment, support-grant/migration 000 (4.5). Open defects unchanged: 0 CRITICAL / 0 HIGH / 4 MEDIUM / 16 LOW. No SQL, master prompt, `global.json`, `Directory.Build.props` or tag changed; `opencode.json` remains uncommitted.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2346 nodes, 5990 edges, 135 communities (2026-11-27, slice-4 iteration 4.4b). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 4 iteration 4.5: support-grant and migration 000. Owner-only 24-hour `support_grants` insert through the reused device-token + PostgREST-verified salon JWT model (ADM-13, audit-safe logging), plus the additive idempotent `public.schema_migrations(version,applied_at)` migration for central and salon under `/sql/migrations` applied only to the local harness (K12). Iteration 4.4b templates is green (Deno 23/23, .NET 281/281, 266 code+test lines) with read-only vendor master access, D15 import contract and the full refusal matrix; real GoTrue remains not verified. Deno command: `& .\tools\test_functions.ps1` (not bare `deno test`). Open MEDIUMs remain F29, R3RR-5, X3-4 residual → slice 14; X3-7 → slice 5. `opencode.json` stays uncommitted. Do not create or move any tag. Then NEXT is 4.6 end-to-end + independent review.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (slice 4 iterations 4.1-4.4b green: shared crypto/activate/heartbeat/create-staff-login/templates; 4.4b reuses the 4.4 auth model by import, returns only active central vendor rows with the D15 import contract, never reads salon business data; self-critic A48-1..A48-7 dispositioned with ADM11-READONLY/ADM11-PACKAGE-ITEMS owned in OPEN_QUESTIONS. NEXT is 4.5 support-grant + migration 000, then 4.6 end-to-end + independent review. Open MEDIUM: F29 + R3RR-5 + X3-4 residual owner slice 14, X3-7 owner slice 5. Open LOW includes prior F10/F11/F27/F28/F30/F36/R3R items plus X3-9/X3-10 owner slice 14; till approval caller/test owner slice 7.)
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
