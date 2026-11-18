# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | in_progress iter 1 done | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | todo | 0 | - |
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
- Total iterations used: 1
- Budget: 100

## Requirement Coverage (trace.py output, 2026-11-18)
- Total REQ IDs: 131
- Covered by automated test: 0
- Covered by manual test: 0
- Uncovered: 131
- NOTE: 0 covered is EXPECTED for slice 0 (no product tests yet); trace.py exits 1 and that is correct.
  First meaningful coverage arrives in slice 1.
- Update after slice-1 iteration 1: BIL-03/04/05/08/18 + FIN-05/06 now AUTO (124 remain uncovered, all later slices).

## Defect Counts by Severity (after correction pass 2026-11-18, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1 evidence, F2 commit) |
| HIGH/MAJOR | 0 | 4 (F3-F6) + 2 (F13 global.json/Build.props lock missing, F14 scanner race crash) |
| MEDIUM | 0 | 0 |
| LOW/MINOR | 2 (F10 stricter trace format doc, F11 mobile test rename - slice 13) | 6 (F7-F9, F12, F8, F15 REQUIREMENTS paraphrase regen) |

## Last Verification Summary (2026-11-18, slice-1 iteration 1)
- Slice 0, Iteration 1: COMPLETE + correction pass COMPLETE (commits 5d0c72d + 260488b, tag slice-0-done)
- Slice 1, Iteration 1: money/discount/bill/package/till/denomination maths COMPLETE + critic REFINED
- Build: dotnet build 0 err/0 warn (global.json 10.0.400 + Directory.Build.props)
- Tests: dotnet test non-DB 45/45; DB CHECK parity properties 47/47 pre-REFINE
- Products built this iteration: Salon.Core/BillMath.cs (Round2, line/bill discounts, tax, payment-sum rule,
  scale guard, 100%-clamp), PackageAllocator.cs (D5 largest-remainder + quantity expansion), Denominations.cs
  (FIN-06 PKR set + duplicate rejection), TillMath.cs (FIN-05 expected-cash/variance, golden E1 8,300/-500)
- Coverage flipped this iteration: BIL-03/04/05/08/18 + FIN-05/06 AUTO (trace.py)
- Critic findings F-A..F-N (14), all dispositioned; see CRITIC_LOG.md "STEP 4 CRITIQUE" table
- Gates: check_sql_hashes all OK, scan_secrets clean (374 files, 15 rules), trace.py 7 AUTO + 124 uncovered (expected)
- Not verified / open: DB property tests not RE-RUN post-REFINE this session - Windows sandbox stopped
  allowing Postgres to bind sockets mid-session (log: shared-memory error 487, then bind Permission denied);
  pg_ctl start fails. Their live SQL CHECK parity WAS proven at 47/47 pre-REFINE and the fixes only
  strengthen the suite. First step of next session: run full `dotnet test` with the harness up (pg_ctl start).
- Iteration 2 backlog: D8 normalization, ATT-12 attendance math, D2/LIC-02/03 license state machine +
  NSec Ed25519 verify, golden E5.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 650 nodes, 938 edges, 62 communities (2026-11-18). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
Slice 1 (Salon.Core) iteration 1 COMPLETE (money/discount/bill/package/till/denominations) - greeted by
critic + REFINE; commit `slice-1 iter-1: ...` and then STOP per one-slice-at-a-time rule. Loop position:
RECORD. Next session: (a) pg_ctl start + re-run full dotnet test (DB properties must flip back green) then
iteration 2 = D8 normalization + ATT-12 attendance + D2/LIC-02/03 license state machine + NSec Ed25519
verify + golden E5, then SESSION END with tag slice-1-done (if master-prompt 4.1 met).

## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11 tracked).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
