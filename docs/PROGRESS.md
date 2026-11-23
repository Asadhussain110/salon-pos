# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | in_progress | 9 | 2026-11-24 |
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
- Total iterations used: 19
- Budget: 100
- Slice 3-14 estimate: 48 iterations including the 3.2b dead-letter split and 3.6b fault-injection split (60 total including completed work), leaving 40 for remediation/final gate; breakdown in CRITIC_LOG slice-3 plan. (Slice 3 actual so far: 3.1, 3.2, 3.2b, 3.3, 3.3r, 3.3s, 3.4, 3.5, 3.6 = 9.)

## Requirement Coverage (trace.py output, 2026-11-24, slice-3 iteration 3.6)
- Total REQ IDs: 131
- Covered by automated test names/tags: 36 (SYN-07 now includes the measured HTTP-Date drift feeding the D2 rules and the counts-only `device_sync_status` upsert)
- Covered by manual test: 0
- Uncovered: 95 (later slices)
- `trace.py` exits 1; EXPECTED before final project gate. Full output in TEST_EVIDENCE.md.

## Defect Counts by Severity (2026-11-24, see CRITIC_LOG.md)
| Severity | Open | Closed |
|----------|------|--------|
| CRITICAL/BLOCKER | 0 | 2 (F1/F2) + R33-1/R33-2 + other historical |
| HIGH/MAJOR | 0 | Iter1 all + F20 + C1-C4 + F21-F23 + F37/F38 + R32-1..R32-4 + R32-6 + R32b-1 + R33-3/R33-4 + R3R-1/R3R-2 + RC-1 (3.3s explicit order + real three-pull regression green) |
| MEDIUM | 3 (F29 slice 14; R3RR-5 bounded-backlog residual owner slice 14; FI-1 external-child-process kill harness owner 3.6b) | C6-C8 + F31 + F32 purchase-unit_cost payload + F42 local schema upgrades + F39/F40/F41 + R8-1 wrong-key typed error + outbox F25/F26 + F43 tag move executed + R32-5 + R32b-2 + R33-6 + R3R-3..R3R-7 + R3R-9 + R3RR-1..R3RR-4 + R3RR-6/R3RR-7 + R3R-8 + SC-1 + independent 3.6a pagination/targeted-pull/audit/mirror findings |
| LOW/MINOR | 14 (F10, F11 slice 13, F27, F28 slice 6, F30, F36 slice 5, R7-3 legacy-sim fidelity note, R3R-10..R3R-14, R3R-18, RC-2 cursor re-fetch cost, trigger now reduced since updates push, owner slice 14) | 6 historical + C9 + F33/F34 + F44/F45/F46 + R32b-3 + FI-2..FI-4 + independent seed-reproducibility finding |

## Last Verification Summary (2026-11-24, slice-3 iteration 3.6)
- Step0 gate: harness healthy (PostgREST 3000/3001 HTTP 200); baseline **247/247**. Final full suite **256/256** (9 new real-PostgREST cases), build 0 warnings/0 errors, scan clean 440 files, SQL/master hashes OK, trace 36 AUTO / 95 later-slice uncovered (expected exit 1).
- 3.6a delivered the owner's split: eight push/pull fault points with same-file restart/drain and duplicate bill/items/payment sends, all ending at one shared invariant oracle (server/journal counts, decimal cash, per-bill + global trial balance, canonical linkage, field mirrors, FK/orphans, drained outbox). Real 1001-row second-page `AfterKey`, second-bill-item mid-page and bill-payment pre-cursor faults are pinned; audit count is unchanged 59916 before/after the focused suite.
- Required mutation removed the real idempotency header: after-send, mid-batch and duplicate-send scenarios failed (3/9), then the exact header was restored. Independent reviewer returned no CRITICAL/HIGH; its pagination/table-target/audit/mirror/reproducibility findings are closed. FI-1 (a REAL external child process is not yet killed) remains the sole new MEDIUM and is explicitly handed to 3.6b; current tests use escaping process-death exceptions + disposal/reopen.
- Actual code+test count: **320 changed lines** including the independent-review follow-up, inside the ~400 cap. Checkpoint commit `3063ec7`; review fixes are in the following iter-6 commit. No product bug was exposed and no tag was created/moved.
- Graphify rebuilt after final gates: **2040 nodes / 5149 edges / 113 communities**. NOT verified: real OS-process kills (FI-1), network loss, both two-PC orders, integrated wrong clocks, license mid-queue and salon-DB outage (3.6b); real GoTrue and UI/heartbeat scheduling remain later slices.


## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 2040 nodes, 5149 edges, 113 communities (2026-11-24, slice-3 iteration 3.6). There is no `build`
subcommand - `update <path>` for code, `/graphify --update` (assistant) for docs.
(graphify-out/ is gitignored; excluded from scan + hash gate; `python -m graphify --help` for all commands)

## NEXT ACTION
slice 3 iteration 3.6b: real external-child-process kill/restart (FI-1) plus remaining fault injection (seeded network loss, both two-PC sync orders/E2, ±2h clocks, license denial mid-queue, salon DB outage/recovery), reusing SyncFaultInjectionTests.AssertSyncInvariants. Then **slice 3 end-of-slice independent review (DeepSeek), then the 4.1 exit gate**. The review must cover 3.4 `db3751c`, 3.5, 3.6 `3063ec7` + its review-follow-up commit and 3.6b. `opencode.json` stays uncommitted; do not create or move any tag.


## How to Resume (fresh session)
1. Read /docs/PROGRESS.md (this file) - slice table + NEXT ACTION.
2. Read /docs/CRITIC_LOG.md (open findings: F10, F11, F27/F28/F30/F36, F29 slice 14; R3RR-5 owner slice 14; RC-2 owner slice 14, trigger reduced since updates now push; R3R-10..14/18 LOW; FI-1 external-child-process harness MEDIUM owner 3.6b; 3.4 independent review never returned, while 3.6a independent iteration review is complete with no CRITICAL/HIGH; mandatory DeepSeek exit review follows 3.6b).
3. Read /docs/TEST_EVIDENCE.md for what is proven vs not verified.
4. Read only the master-prompt sections the current step needs (AGENTS.md SESSION START list).
5. Query graphify (see commands above) before grepping big files; use docs/CONTRACT.md for schema facts.
6. State one line: "Slice N, iteration M, STEP X of the loop."
7. Harness is NOT a service: salon cluster (5433) dies on reboot - run tools\harness\setup_harness.ps1.
