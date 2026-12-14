# PROGRESS.md
# Slice tracking, iteration counter, coverage, defect counts

## Slice Status

| Slice | Name | Status | Iterations | Last Updated |
|-------|------|--------|------------|--------------|
| 0 | Foundation + Test Harness | done (tag slice-0-done) | 1 | 2026-11-18 |
| 1 | Salon.Core (money, discounts, bill math, normalization, till math, attendance math, license state machine, denominations) | done (tag slice-1-done) | 2 | 2026-11-18 |
| 2 | Salon.Data (EF Core SQLite/SQLCipher, entities, outbox, device identity, bill counter, local mirrors) | done (tag slice-2-done at d6bdf6a, moved once 2026-11-22) | 8 | 2026-11-22 |
| 3 | Salon.Sync (push, pull, cursors, failure classes, dead-letter, id remap, drift, status) | done (tag slice-3-done at 1d6ef29, created once 2026-11-25) | 11 | 2026-11-25 |
| 4 | Edge Functions + central migrations 000/001/002/003/004 | done (tag slice-4-done at 44552bd, created once 2026-11-29) | 14 | 2026-11-29 |
| 5 | Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners | done (tag slice-5-done, created once 2026-12-12) | 16 | 2026-12-12 |
| 6 | Desktop checkout, sharing, printing, drawer, barcode, hardware adapters | in_progress | 6 (6.1, 6.2, 6.3, 6.3b, 6.4a, 6.4a2) | 2026-12-14 |
| 7 | Desktop till (open/close/approve, top-up, withdrawal, multi-PC late records) | todo | 0 | - |
| 8 | Desktop money screens (payouts, expenses, payables, suppliers/purchases, dues, write-off, advances, salary/commission, void) | todo | 0 | - |
| 9 | Desktop staff, commission rules, schedules, leaves, PIN/fingerprint attendance, enrolment | todo | 0 | - |
| 10 | Desktop owner reports + data export | todo | 0 | - |
| 11 | Desktop backup/restore, auto-update client | todo | 0 | - |
| 12 | Admin portal | todo | 0 | - |
| 13 | Mobile app | todo | 0 | - |
| 14 | Hardening (E1-E8, perf, a11y, installer, docs) | todo | 0 | - |

## Iteration Counter
- Total iterations used: 58 (slice 6 iteration 6.4a2 complete; slice 5 complete at 52; `slice-5-done` created once 2026-12-12)
- Budget: 250 (hard cap; raised from 100 by owner amendment 2026-12-08 - see BUDGET_AMENDMENT.md)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Slice 5 actual: 16 (5.1, 5.2, 5.2b, 5.2c, 5.3, 5.4, 5.4b, 5.4c, 5.4d, 5.5, 5.6, 5.6b, 5.7a, 5.7c, 5.7b, close-out 52). Line counts: 5.7a = 316 code+test (172 probe + 144); 5.7c = 413 plus a 63-line harness follow-up; 5.7b = 411 total (AppComposition 168, App shell 70, tests 162 including fixtures). 5.7a is inside ~350; the 5.7c/5.7b cap variances are recorded in CRITIC_LOG.md rather than hidden. Close-out 52 is docs only (evidence, WPF smoke test, owners, tag).
- Slice 6 actual: 6.1 = 977 added / 42 removed code+test lines (over the firm ~300 cap; recorded variance: two independent high-risk fixes plus the independent reviewer's universal-gate, activation-path and resume remediation; no verification was skipped). 6.2 = **400 code+test lines exactly** (MoneyFormatter 26, local checkout catalogue 52, catalogue ViewModel 42, cart ViewModel 97, CheckoutViewModelTests 183), inside the firm ~400 cap. 6.3 = **355 added / 6 removed code+test lines** (CheckoutRules 7, local staff directory 24, cart ViewModel +103/-6, CheckoutDiscountTests 174, CheckoutStaffTests 47), inside the firm ~400 cap; the all-in-one ~491 draft was split per owner instruction, items 4-6 handed to 6.3b. 6.3b = **385 added / 8 removed = 393 touched code+test lines** (CustomerDirectory 84, CustomerLookupViewModel 36, CustomerDirectoryTests 200, existing-file edits 65/8), inside the firm ~400 cap. 6.4a = **298 code+test lines** (CheckoutPaymentViewModel 109, CreditLookup 19, CheckoutPaymentTests 170), inside the firm ~300 cap; items 3-5 (cash/change, tax, C63-1) split to 6.4a2. 6.4a2 = **250 added / 35 removed code+test lines** (BillMath 9, checkout lookups 13, CheckoutPaymentTests 139, CartViewModel 31, CheckoutPaymentViewModel 58), at the firm ~250 added-line cap.
- Forward estimate (owner-directed, 2026-12-08 amendment): 58 used + ~145 remaining = ~203/250, ~47 headroom. Remaining breakdown is the envelope in BUDGET_AMENDMENT.md (6=18; 7=10; 8=18; 9=14; 10=10; 11=12; 12=16; 13=12; 14=14; remediation/regression 25). This replaces the old 56-remaining / 101-of-100 estimate, which the owner judged too low for slices 6-14. Planning figures, not commitments; the cap is a ceiling, not a target. Estimates do not permit skipped verification or weakened tests.

## Requirement Coverage (trace.py output, 2026-12-14, slice 6 iteration 6.4a2)
- Total REQ IDs: 131
- Covered by automated test names/tags: 67
- Covered by manual test: 0
- Uncovered: 64 (later slices/iterations)
- `trace.py` exits 1; EXPECTED before the final project gate. Full output in TEST_EVIDENCE.md. BIL-10 is now AUTO through `CheckoutPaymentTests`; BIL-18 is AUTO through the existing BillMath suites plus `CheckoutPaymentTests`. Totals are **67 AUTO / 64 UNCOVERED**.

## Defect Counts by Severity (2026-12-14 slice 6 iteration 6.4a2, see CRITIC_LOG.md)
| Severity | Open | Closed in remediation |
|----------|------|-----------------------|
| CRITICAL/BLOCKER | 0 | none |
| HIGH/MAJOR | 0 | R5-1, R5-2, R5-3 |
| MEDIUM | 5 (3 pre-existing F29/R3RR-5/X3-4 slice 14; C63-1 discount-mutation UX owner 6.8, payment invalidation closed 6.4a2; C63B-1 owner slice 14) | R5-4, R5-5, R5-6, R5-7, R5-8 |
| LOW/MINOR | 23 (19 pre-existing + C63-2/C63-4 owner 6.8 + C63B-2 owner 6.8 + C63B-4 accepted) | R5-10..R5-16; R5R-1 and R5R-4 closed in 6.1; R5R-3 closed in close-out |
| UNTRIAGED | 0 | none |

## Last Verification Summary (2026-12-14, slice 6 iteration 6.4a2)
- Scope: cash tendered/change (BIL-10: tendered separate, exact/over change, under and no-cash-line fixed rejections, zero-total tender rejected, only the cash payment amount stored); salon-settings tax (BIL-18: local `salon_settings.tax_rate_pct`, absent 0, BillMath rounding, invalid/negative/>100/>2dp fail closed, valid-rate-not-applied mismatch blocker, tax snapshot); C63-1 payment invalidation (cart revision clears payment lines and tendered on line add/remove, quantity, line/bill discount, package expansion, customer, tax and clear; customer retained; fixed notice; every payment read and `ReadyToSave` syncs first). No persistence; save is 6.4b.
- Final gates: full .NET **513/513**, zero failed/skipped (1 m 56 s); Deno **43/43** plus central baseline **18/18**; secret scan clean **545 files/15 rules**; SQL/master hashes OK; trace **67 AUTO / 64 UNCOVERED**, expected exit 1. Real output in TEST_EVIDENCE.md.
- Mutation check: replacing payment clearing with a copy made the C63-1 test fail `Assert.Empty() Failure: Collection was not empty` with the surviving cash 150 line; exact clearing restored, focused **1/1** green. RED/restore output in TEST_EVIDENCE.md.
- Graphify rebuilt to **3808 nodes / 10358 edges / 184 communities** (pre-existing mobile/linux runner header warning; graph written, exit 0).
- NOT VERIFIED: WPF binding/visuals, save path (6.4b), cash drawer/receipt/printing (6.8), real GoTrue, hosted Supabase, Edge runtime, hardware, live backup transport (slice 11), real deployment. The ViewModels are platform-neutral; no WPF window was run.
- Prior iteration summaries: see CRITIC_LOG.md slice 6 records.

## Slice 5 carry-forward and current ownership
- **Slice 5: COMPLETE (tag `slice-5-done`, created once 2026-12-12).** Independent re-check PASS (0 CRITICAL / 0 HIGH / 0 MEDIUM); close-out 52 added the WPF smoke test (R5R-3 closed), the Not Verified list and owner records. `AppComposition` wires the slice-5 services and `Salon.App` is a thin caller; activation initializes/repairs max_seen, binds the token salon, and recovers finish-setup; sessions bind JWT `sub` to the staff auth user; branding exposes plain + escaped names; SYN-07's failed-round assertion is non-vacuous. R5R-2 is slice 14; R5-9 stays slice 14; N1-N7 keep their owners. R4S-7 desktop request model remains deferred to slice 9 (ADR-013 stands).
- **Slice 6 iteration 6.1: COMPLETE.** R5R-4 and R5R-1 are CLOSED (REQUIREMENTS.md). `AppComposition` hosts `SyncLoop` (one push + one pull task) and exposes the worker surfaces for tests; local writes raise `LocalDatabase.BusinessWriteCommitted` and `LocalWriteSession`/`BillNumberCounter` mark the open write transaction so sync never starts during one. `LicenseStateMachine.IssuedAtSkewTolerance` = 5 minutes (OPEN_QUESTIONS R5R-1-SKEW).
- **Slice 6 iteration 6.2: COMPLETE.** Checkout ViewModel delivered: `MoneyFormatter` (UXX-01), `LocalCheckoutCatalogue` (read-only local mirror), `CatalogueViewModel` (BIL-01/UXX-03) and `CartViewModel` (BIL-01/02/03/16, D5) with immutable snapshots, custom line validation and PackageAllocator expansion; no WPF, no DB writer/outbox/stock-movement concept. 400 code+test lines exactly.
- **Slice 6 iteration 6.3: COMPLETE (split).** Line/bill discounts (BIL-04/05) and per-service-line helper (BIL-06) are in `CartViewModel`/`LocalCheckoutStaff`; 355 added / 6 removed code+test lines. Items 4-6 moved to 6.3b.
- **Slice 6 iteration 6.3b: COMPLETE.** `LocalCustomerDirectory` + `CustomerLookupViewModel` (BIL-07/D8) deliver local active-customer autocomplete, create-on-the-fly with normalized-phone dedupe, pure walk-in rule, UUIDv7 customer+outbox atomic write/failure/concurrency, privacy-safe errors/renderings/escaped name, and phone-conflict id-remap with cart rebind after `RefreshSelection`. 385 added / 8 removed = 393 touched code+test lines. The draft was reviewed and corrected, not trusted blindly.
- **5.6b: COMPLETE for LIC-07/LIC-08/UXX-03.** `FeatureFlags` pure six-flag gate, `BrandingViewModel` bounded/escaped branding with all states and no fetch path, and 5.5 banner/finish-setup state re-assertion are in `BrandingFeatureTests` (11 tests). Its presentation scope is now consumed by `AppComposition`; WPF visual binding remains slice 6 and is not verified.
- **5.5: COMPLETE for owner items 3-4.** `BannerListViewModel` (UXX-04) and D13 `FinishSetupService`/`FinishSetupViewModel`, with role/branch/main-till/global-prefix rules, atomic device+outbox insert and local identity activation. Its remaining presentation scope was delivered in 5.6b.
- **R4S-7 (LOW, owner 9/12):** ADR-013 records the decision: explicit owner/manager reissue through the `create-staff-login` family with a fresh one-time temporary password, no email dependency; create retry remains 409. Desktop request model deferred from the 5.6 cap split to slice 9 (staff/PIN screens); Edge operation slice 12.
- **F30 (LOW, owner 5.5): RECHECKED at finish-setup.** The device row is inserted locally with its outbox row, then `DeviceIdentityStore.Activate` reads that row; `GetRequired` remains the fail-closed guard for missing/revoked/mismatched identity. No auto-repair was added.
- **5.4d: COMPLETE.** `staff_private` pull protection (pending/inflight/dead/done, one-of-two staff, cursor holdback/release), real PostgREST mock-JWT manager/helper/refusal/repeat proof, local-set-to-pull hash convergence and no-leak checks. The existing generic `ProtectedRows` needed no production change; tests and evidence are in `StaffPinRpcTests`, `OutboxPushWorkerHarnessTests` and TEST_EVIDENCE.md.
- **5.4c (owner cap-first split): COMPLETE for items 1-4.** Schema v9 `rpc` outbox, same-transaction local hash/audit/enqueue, one-at-a-time actor-JWT `set_staff_pin` send, same-transaction terminal payload scrub and exact-PIN redaction. Items 5-6 were delivered in **5.4d**. Then 5.5.
- **F36 (LOW): CLOSED in 5.1** by the single-instance guard and first-key atomic-race recovery.
- **X3-7 (MEDIUM): CLOSED in 5.2b reviewed** by production HeartbeatCycle drift/ack/counts/status composition, synchronized worker activity and durable outbox error events; actual WPF/ViewModel presentation remains separately owned by 5.6b.
- **F29 (MEDIUM, owner slice 14):** replace full-table in-memory dues/open-bill mirror reads with measured bounded queries.
- **R3RR-5 (MEDIUM, owner slice 14):** design and measure keyset/bounded-backlog pending-outbox reads while preserving blocked-dependency semantics.
- **X3-4 (MEDIUM, owner slice 14):** design and regression-test immediate canonical field merge after ID remap for two-PC unsent edits; ADR-006 currently documents conditional convergence only.

## Slice 6 notes
- 6.1 COMPLETE (R5R-4/R5R-1): production sync loop + 5-minute future-`issued_at` skew; .NET 464/464, Deno 43/43, scans/hashes/trace green; mutation RED/restore recorded. 977 added / 42 removed code+test lines; cap variance recorded in CRITIC_LOG.md.
- 6.2 COMPLETE (checkout ViewModel): MoneyFormatter, local-mirror catalogue, cart, custom line, package expansion, product lines; .NET 470/470, Deno 43/43, scan/hashes/trace green; inactive-item mutation RED/restore recorded. **400 code+test lines exactly** (26+52+42+97+183), inside the firm cap.
- 6.3 COMPLETE (split): line/bill discounts (BIL-04/05) + per-service-line helper (BIL-06); .NET 482/482, Deno 43/43, scans/hashes/trace green; helper mutation RED/restore recorded. **339 added / 7 removed code+test lines**, inside the firm cap. Items 4-6 (customer lookup/create, walk-in rule, local write path/privacy) were handed to 6.3b.
- 6.3b COMPLETE: customer lookup/create (BIL-07/D8), walk-in rule, atomic local write/failure/concurrency, privacy/escaping, conflict-remap cart rebind; .NET 494/494, Deno 43/43, scan/hashes/trace green; outbox-skip mutation RED/restore recorded. **385 added / 8 removed = 393 touched code+test lines**, inside the firm cap. The 6.3 draft was reviewed, corrected (name whitespace + real ViewModel/concurrency/failure/remap coverage) and never trusted blindly.
- 6.4a COMPLETE (split): payment lines (BIL-08), credit (BIL-09/K2 via the local dues mirror) and one pure `ReadyToSave` blocker result; .NET 503/503, Deno 43/43, scan/hashes/trace green; K2 over-limit mutation RED/restore recorded. **298 code+test lines**, inside the firm ~300 cap. Items 3-5 (cash tendered/change, salon-settings tax, C63-1 cart-mutation invalidation) handed to 6.4a2; saving is 6.4b.
- 6.4a2 COMPLETE: cash tendered/change (BIL-10), salon-settings tax (BIL-18) and C63-1 payment invalidation (cart revision clears payments + tendered, fixed notice, derived readiness); .NET 513/513, Deno 43/43, scan/hashes/trace green; surviving-payment mutation RED/restore recorded. **250 added / 35 removed code+test lines**, at the firm ~250 added-line cap. Saving is 6.4b.
- WPF smoke test partially run by owner 2026-12-12 (launch, single-instance, clean exit passed); relaunch pending; full UI checks wait for 6.8.

## Graphify (dev navigation tool - NEVER evidence)
Rebuild after code changes (no LLM needed):
```
& "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe" -m graphify update .
```
Last rebuild: 3808 nodes, 10358 edges, 184 communities (2026-12-14, slice 6 iteration 6.4a2). `graphify-out/` is gitignored. One pre-existing mobile/linux runner header syntax warning was printed; the graph was still written and this run exited 0. No LLM used.

## NEXT ACTION
slice 6 iteration 6.4b: atomic save of bill, items, payments and outbox, real-harness proof

## How to Resume (fresh session)
1. Read this file, CRITIC_LOG.md slice 6 iteration 6.4a and TEST_EVIDENCE.md top sections. Run no test concurrently with another session.
2. Slice 5 is `done` (tag `slice-5-done`, created once 2026-12-12). Slice 6 iterations 6.1, 6.2, 6.3, 6.3b, 6.4a and 6.4a2 are COMPLETE: R5R-4/R5R-1 closed; checkout ViewModels (catalogue/cart/custom/packages/products/discounts/helper/customer) are platform-neutral, with read-only local mirror services in `Salon.Services`; 6.4a adds payment lines, credit via `LocalCreditLookup`/`LocalMirrors.CustomerDues`, and one `ReadyToSave` blocker result; 6.4a2 adds cash tendered/change, `LocalTaxSettings` (absent 0, invalid fails closed, rate-not-applied blocker) and C63-1 revision-based payment/tender invalidation with a fixed notice. Exact NEXT ACTION: **slice 6 iteration 6.4b: atomic save of bill, items, payments and outbox, real-harness proof**. C63-1 payment invalidation is closed; the original discount-mutation UX remains owner 6.8; C63B-1 is slice 14; C63B-2/C63B-4 are accepted low items. R5R-2 stays slice 14; R5-9 stays slice 14; N1-N7 keep their owners.
3. Deno command: `& .\tools\test_functions.ps1` (currently 43 plus an 18-table central baseline assertion); full desktop: `dotnet test .\desktop\Salon.slnx --no-restore` (currently 513). Harness bootstrap: `& .\tools\harness\setup_harness.ps1` (idempotent, bounded readiness retry, waits for a live postmaster instead of starting a duplicate, Start-Process file-redirected pg_ctl, 30s PostgREST health retry).
4. `opencode.json` stays uncommitted. Central migrations 001-004 and shared migration 000 require human review before any real deployment. R4S-7 desktop request model is deferred to slice 9 (owner in CRITIC_LOG.md) and its Edge operation is slice 12; ADR-013 stands; STF06-PASSWORD forced-change design remains later scoped work; R4R-2 optional audit-harness cleanup belongs to slice 14. WPF visual binding remains slice 6 and is not verified; the Windows WPF smoke test is in MANUAL_TESTS.md marked not yet run by a human. Release signature verification/update application remain slice 11. Budget is **250** (owner amendment 2026-12-08, BUDGET_AMENDMENT.md); 58 used, projected ~203/250, so no later iteration has to be merged or dropped to fit the cap. No verification may be skipped.
