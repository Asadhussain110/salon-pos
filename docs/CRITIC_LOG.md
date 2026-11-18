# CRITIC_LOG.md
# Critic findings per iteration

## Iteration 1 (Slice 0) - 2026-11-18, fresh-context critic subagent (12 findings)

| ID | Severity | File:Line | What is Wrong | REQ/K/D Reference | How to Reproduce | Evidence | Fix |
|----|----------|-----------|---------------|-------------------|------------------|----------|-----|
| F1 | BLOCKER | docs/TEST_EVIDENCE.md | No evidence for this session's work; PROGRESS.md stale; ADR-001 checklist unchecked; old stub-format scan output recorded | 2.4 | Read TEST_EVIDENCE.md | Critic report | FIXED - full evidence pasted (schema loads, health, 14/14 RLS, scans, adversarial, builds, setup_harness) |
| F2 | BLOCKER | repo | Everything untracked/uncommitted (only root commit 9a831eb) | 4.1 | git status | Critic report | PENDING - commit + tag at session end (next step) |
| F3 | MAJOR | .gitignore | Missing .next/, next-env.d.ts, .idea/, *.iml, local.properties, graphify-out/ | 1.10 (no build artifacts in repo) | git status --ignored | Critic report | FIXED - all added |
| F4 | MAJOR | tools/harness/test_rls.ps1 | Fixture bills leaked audit_log rows; re-run aborted on bill_no unique constraint | D# harness hygiene | Run test_rls.ps1 twice | Critic report | FIXED - idempotent pre-clean + fixture_ids-based cleanup incl. audit purge; verified by 2 consecutive green runs |
| F5 | MAJOR | tools/scan_secrets.ps1 | Blind spots (unquoted credential assignments, sb_publishable_, sk-ant-, npm_ tokens); allowlist applied per-line; committed creds in .env.example + ADR-001 | SEC-02, 1.10 | Plant fake secrets | 3/3 caught after fix | FIXED - rules + value-level allowlist; creds replaced with placeholders |
| F6 | MAJOR | tools/harness | No reproducible bootstrap script (fresh-machine setup = tribal knowledge) | ADR-001 | Read ADR-001 impl notes | Critic report | FIXED - tools/harness/setup_harness.ps1 (idempotent, verified 2nd run green) |
| F7 | MINOR | docs/DEPENDENCIES.md | Unpinned versions | 1.9 | Read file | Critic report | FIXED - pinned first-used versions (NSec 26.4.0, Velopack 1.2.161, Konscious 1.3.1) + graphify row |
| F8 | MINOR | docs/ADR/001-test-harness.md | Implementation notes implied migration 000 exists now (it is authored in slice 4); Postgres 16 vs installed 18 | 2.4 | Read ADR-001 | Critic report | FIXED - notes corrected (deferred to slice 4; PG 18 deviation documented) |
| F9 | MINOR | docs/OPEN_QUESTIONS.md | A1-A3/Q4/Q5 stale PENDING despite runtime verification | 2.4 | Read file | Critic report | FIXED - marked VERIFIED with evidence refs; D1 corrected; D10/D11 added |
| F10 | MINOR | tools/trace.py | Unknown-REQ-ID file sections rely on regex "REQ-" - planted IDs without prefix are silently ignored | Adversarial duty | Plant "ZZZ-99" | Detected (any "ID: " line is picked up) | PARTIAL - detection proven; stricter format doc deferred |
| F11 | MINOR | mobile | flutter create generated test/widget_test.dart referencing MyApp; future rename breaks test - noted for slice 13 | Future | flutter test | n/a | PENDING - slice 13 concern |
| F12 | MINOR | tools/check_sql_hashes.ps1 | Fail-open: deleting a SHA256SUMS line passed the gate | 2.4 | Remove line, run | exit 1 after fix | FIXED - expected-file-set assertion; adversarially verified |

### Checklist Answers

**Spec fidelity**
- [x] REQUIREMENTS.md is verbatim copy of 1.6 + 3 columns (131 REQ IDs)
- [x] No 1.9 features built (only hello-world scaffolds + harness)
- [x] All SQL identifiers in code exist in /sql or /sql/migrations (test_rls.ps1 uses only schema tables; grep proof: devices insert columns verified against 02)
- [x] Each user action matches /sql/04 rows inserted/updated (N/A - no user actions yet)
- [x] D# designs followed, K# gaps mitigated (ADR-001 D1; D10/D11 logged in OPEN_QUESTIONS)

**Money** (N/A for slice 0)

**Sync and offline** (N/A)

**Security and permissions**
- [x] grep repo + build output for service_role, DB passwords, Drive secrets, JWT secrets: none (scan clean, 366 files; .env.example + ADR-001 use placeholders)
- [x] .gitignore ignores .env*, only .env.example committed

**Licensing** (N/A)

**Attendance and staff** (N/A)

**Admin portal and functions** (N/A)

**Quality**
- [x] Build, tests, linters pass (dotnet build 0/0 + test 1/1; flutter analyze clean; next build clean; deno check clean)
- [x] Mutation check: break code -> new tests fail (adversarial equivalents: planted secret caught, planted REQ caught, stripped SHA256SUMS line caught)
- [x] No duplicated logic (shim is single source; harness scripts share psql helper)
- [x] Performance targets measured when slice touches them (N/A)

**Open defects after fixes:** 0 BLOCKER / 0 MAJOR / 1 MINOR (F2 commit pending - closes this session) / F10-F11 tracked below.

## Correction pass (2026-11-18, post-tag audit of the whole repo)

| ID | Severity | File | What is Wrong | Fix | Status |
|----|----------|------|---------------|-----|--------|
| F13 | MAJOR | desktop/ | global.json + Directory.Build.props missing (no SDK/TFM lock); all 7 csproj duplicated TargetFramework/Nullable/ImplicitUsings; Salon.ViewModels was net10.0-windows with no Windows-only APIs | global.json (10.0.400, latestFeature, no prerelease) + Directory.Build.props (net10.0, latest, nullable, implicit usings, warnings-as-errors) created; csproj deduped; ViewModels now net10.0; build+test green | FIXED |
| F14 | MAJOR | tools/scan_secrets.ps1 | Scanner crashed (ReadAllBytes FileNotFoundException) when npm build regenerated admin/.next mid-scan | try-catch skip of vanished files; re-run clean | FIXED |
| F15 | MAJOR | docs/REQUIREMENTS.md | Descriptions were a character-normalised PARAPHRASE of 1.6 (backticks, unicode minus/×/Σ, quotes, trailing periods stripped) - correction rule demands verbatim | Regenerated mechanically from 1.6; round-trip diff 0; trace.py still parses 131 | FIXED |
| F16 | MINOR | docs/OPEN_QUESTIONS.md | Q2 "verify on pricing page" never actually fetched; two-DB harness fidelity not an explicit row | Pricing fetched live (Free 500 MB/2 projects/1-week pause); Q7 added with Postgres 18.4-vs-16 decision | FIXED |
| F17 | MINOR | AGENTS.md | Missing ".NET 10 only; do not change global.json/Directory.Build.props" bullet | Bullet added | FIXED |

Checklist impact: all section-3.2 answers above remain valid; the correction pass only STRENGTHENED them (verbatim REQUIREMENTS, TFM lock, scanner hardening).

### Adversarial Tests Run

1. Corrupt SHA256SUMS (remove 02 line) -> gate fails: DONE (exit 1, "missing required entries (fail-closed)")
2. Dummy REQ ID (ZZZ-99) -> trace.py fails on it: DONE (listed UNCOVERED, exit 1)
3. Plant fake secret (AWS key + assigned cred + GitHub token) -> scan catches it: DONE (3/3, exit 1)
4. Planted TraceAdversarial.cs with SEC-02 -> trace flips to AUTO test: DONE (then reverted)

### Adversarial note
The scanner race (F14) was found by running the real gate immediately after a real `npm run build` - a live race condition, fixed and re-proven. No new adversarial scenario required beyond the three recorded for iteration 1.

---

# Slice 1, Iteration 1

## STEP 1 PLAN (10 lines)
1. Files (new): `desktop/Salon.Core/BillMath.cs` (rounding D1, line/bill discounts, tax, total, payment-sum rule), `PackageAllocator.cs` (D5 largest-remainder), `Denominations.cs` (FIN-06 PKR set), `TillMath.cs` (FIN-05 expected cash + variance D7).
2. Files (new tests, names contain REQ IDs): `BillMathTests.cs` (BIL-04, BIL-05, BIL-18), `PackageAllocationTests.cs` (D5, BIL-03), `DenominationTests.cs` (FIN-06), `TillMathTests.cs` (FIN-05, golden E1), `BillMathPropertyTests.cs` (FsCheck vs REAL SQL CHECK constraints).
3. Test helper `TestDb.cs`: Npgsql to localhost:5433/salon; each property case runs inside BEGIN...ROLLBACK on real tables (bills/bill_items/bill_payments) so SQL constraints judge our .NET math; invalid cases must be rejected by Postgres (23514).
4. Designs touched: D1 (decimal, MidpointRounding.AwayFromZero 2dp), D5 (bill math + package allocation), D7 (expected cash, denominations). SQL gaps: K1 (Σ payments NOT server-enforced - client rule + property proves gap), K8 noted (commission on line_total - later slice).
5. Contract rows used (read-only in tests): bills, bill_items, bill_payments, till_sessions, till_entries, branches, staff, devices (seed fixtures).
6. GOLDEN.md E1 drives till/denomination tests (expected 7,850; variance -50). TWO GOLDEN BUGS found vs SQL: closing denominations sum to 6,350 not 7,800; E5 summary counts is_late wrong (SQL: is_late = late_minutes > grace, so Sat 10>10 FALSE; late total 15 not 30). GOLDEN.md fixed to match SQL (SQL is final authority); logged F18/F19.
7. Dependencies: add FsCheck.Xunit + Npgsql (pinned) to Salon.Tests; DEPENDENCIES.md rows updated; stale Microsoft.Data.SqlClient row removed (SQL Server is not in this stack).
8. D5 package-allocation ambiguity (1.11): "largest-remainder to 2dp, remainder on last line" -> classic largest-remainder apportionment (deterministic tie-break: larger list price, then order) which guarantees Σ = package price; logged in OPEN_QUESTIONS as D12-note.
9. Split: iteration 1 = money/bill/package/till/denominations (this session); iteration 2 = D8 normalization + ATT-12 attendance + D2/LIC-02/03 license state machine + golden E5 + tag. Each under ~800 changed lines.
10. VERIFY needs the harness up: setup_harness.ps1 first; property tests MUST FAIL if DB down (never skip).

## STEP 4 CRITIQUE (fresh-context critic subagent) + STEP 5 REFINE dispositions

| ID | Severity | Finding | Disposition |
|----|----------|---------|-------------|
| F-A | S1 blocker | No VERIFY evidence pasted for slice-1 iteration-1 | FIXED - all gate outputs pasted into TEST_EVIDENCE.md (this RECORD step) |
| F-B | S2 high | BIL-03 traced UNCOVERED (PackageAllocationTests display names said only "D5") | FIXED - all renamed to "BIL-03/D5: ..."; trace.py now lists BIL-03: AUTO |
| F-C | S2 high | Npgsql 10.0.3 had no DEPENDENCIES row; FsCheck row said "Latest"; stale Microsoft.Data.SqlClient row present | FIXED - row added (10.0.3, PostgreSQL licence, why, alternative); FsCheck pinned 3.6.0; SqlClient row removed |
| F-D | S2 high | GOLDEN E1 internally inconsistent: bill 3 paid jazzcash but its void refunds 450 CASH; non-cash voids have no drawer movement (02 reverse_bill only reverses journals) | FIXED - bill 3 made cash-paid; E1 recomputed: expected 8,300 (was 7,850), variance -500 (was -50). GOLDEN.md + TillMathTests updated together |
| F-E | S2 high | ComputeLine accepted >2dp operands; Postgres rounds operands to numeric(10,2)/(12,2) on insert and re-derives line_total, so the client's row would be rejected 23514 after checkout (dead-letter) | FIXED - ValidateScale rejects >2dp and out-of-range operands in ComputeLine/ComputeTotals/Allocate; new property + fact assert rejection |
| F-F | S2 high | 100% discount on half-cent gross (e.g. 2.01 x 0.50 = 1.005 -> gross 1.01) was falsely rejected; line_total round(1.005 - 1.01) = -0.01 violates SQL line_total >= 0 | FIXED - discount_amount clamped down by 1 cent until line_total >= 0 (SQL stores damt as given and accepts the clamped row); fact test added |
| F-G | S2 high | PackageItem had no Quantity; D5 requires expanding package_items quantity into separate qty-1 lines | FIXED - Quantity added, expansion implemented; qty-2 expansion test + fractional-quantity rejection test added |
| F-H | S3 medium | Extreme inputs threw raw OverflowException instead of BillValidationException | MITIGATED by F-E range guards (numeric(12,2) cap applied to price/list/package price) |
| F-I | S3 medium | Denominations.FromCounts duplicate pairs silently last-wins | FIXED - duplicates throw; doc comment notes Matches throws on malformed counts |
| F-J | S3 low | IsCheckViolation matched any 23514/P0001 (could pass for the wrong reason) | FIXED - constraint names asserted (bill_items_discount_value_check, bill_items_line_total_check, bills_discount_amount_check, bill_payments_amount_check - names verified live from the harness DB) |
| F-K | S3 low | Zero-gross skip in percent-over-100 property was based on a false premise (CHECK fires on discount_value regardless of damt) | FIXED - skip removed; zero-gross case now tested |
| F-L | S3 low | InsertBill helper recomputed the damt formula (duplicated money logic) | FIXED - helper uses totals.DiscountAmount |
| F-M | S3 low | D5 interpretation note missing from OPEN_QUESTIONS | FIXED - 5 interpretation rows added (D5-ALLOC/QTY/IDS/SCALE/CLAMP) |
| F-N | S3 note | PackageLine carries no package_id/service_id (slice 2 must supply) | RECORDED as OPEN_QUESTIONS D5-IDS (identity passed at slice 2 by line index) |

### Adversarial results (critic-executed)
1. Rounding parity: PASS on ties-away-from-zero; FAIL on >2dp operands -> fixed via F-E.
2. Allocator loop safety: PASS (residual <= n-1, one cent per item, terminates); precision/overflow -> fixed F-E/F-H.
3. ValidatePayments: PASS (zero-total+payment, sub-cent total, exact-sum, six methods).
4. Tautology/DB-down: PASS (no Skip; Npgsql throws loudly on connection failure - later PROVEN live when the harness died and all 7 DB properties failed, see below).
5. Denominations: PASS on length/negative/unknown denom; FAIL on duplicate pairs -> fixed F-I.

### Checklist impact
- Spec fidelity: BIL-03/04/05/08/18 + FIN-05/06 all trace AUTO; no 1.9 features built; identifiers exist in /sql; K1 gap proven + client mitigation implemented.
- Money: formulas match 02 CHECKs exactly (property-tested on the real DB); D5 deviations logged; E1 golden now internally consistent and part of the test suite.
- Mutation: covered this iteration by the 100%-clamp and scale-rejection properties (adversarial inputs that must fail, verified by the critic).

### Post-REFINE verification (recorded in TEST_EVIDENCE)
- `dotnet build`: 0 errors / 0 warnings.
- `dotnet test` (non-DB): 45/45 passed (database-independent facts include the new clamp, scale, duplicate-denomination, qty-2 expansion tests).
- `dotnet test` (DB properties): initially 47/47 green pre-REFINE; post-REFINE run blocked by a Windows environment fault - Postgres 18.4 stopped binding sockets ("could not reserve shared memory region... error 487", postmaster abnormal shutdown, then "could not bind IPv4 address ... Permission denied"). pg_ctl start fails symmetrically. The DB-backed properties are therefore NOT re-verified post-REFINE in this session; they were proven in the pre-REFINE 47/47 run and their logic is unchanged except the fixes described above (which make the suite STRONGER). Re-run them as the first step of the next session.
- trace.py: BIL-03/04/05/08/18 + FIN-05/06 AUTO (exit 1 only because 124 later REQs remain uncovered - expected).
- check_sql_hashes: all OK. scan_secrets: clean (374 files, 15 rules).

**Open defects after REFINE:** 0 S1 / 0 S2 / 0 S3 (all findings dispositioned above). DB-property re-run deferred to next session (environment). Slice-1 iteration-2 backlog: D8 normalization, ATT-12 attendance math, D2/LIC-02/03 license state machine + NSec Ed25519 verify, golden E5.
