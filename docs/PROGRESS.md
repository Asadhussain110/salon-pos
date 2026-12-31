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
| 6 | Desktop checkout, sharing, printing, drawer, barcode, hardware adapters | done (tag slice-6-done) | 19 (through close-out 71) | 2026-12-17 |
| 7 | Desktop till (open/close/approve, top-up, withdrawal, multi-PC late records) | done (tag slice-7-done) | 7 (through close-out 78) | 2026-12-28 |
| 8 | Desktop money screens | done (tag slice-8-done at 5c5ea39e21d061b3bd836121be87ec35c441ee1c) | 7 (through close-out 85) | 2026-12-31 |
| 9 | Desktop staff, commission rules, schedules, leaves, PIN/fingerprint attendance, enrolment | todo | 0 | - |
| 10 | Desktop owner reports + data export | todo | 0 | - |
| 11 | Desktop backup/restore, auto-update client | todo | 0 | - |
| 12 | Admin portal | todo | 0 | - |
| 13 | Mobile app | todo | 0 | - |
| 14 | Hardening (E1-E8, perf, a11y, installer, docs) | todo | 0 | - |

## Iteration Counter
- Total iterations used: 85 of 250 (165 remaining).
- Slice 8 remediation B from 6cc29d2. Checkpoints 46bd031 and f16d8bb. Implementation, tests, migration and harness +414/-86 = 500 touched in 29 files. Merged review logs are historical inputs. All 28 merged rows have local dispositions.
- Slice 8 remediation A follows the three review-only log commits through 2e9fa49. Count follows the last recorded NEXT ACTION. 25 implementation, test, migration and harness files +641/-50 = 691 touched. Pair checkpoints 6cb3ca8, 8234d01, 483b481, a032040, 33f9ed1, f1c1200 and e7d3c16. Refinements e3436f5 and 084f1bc. No push or tag.
- Slice 8.4 from 5acc00a, desktop +748/-12 including tests and XAML. Five screen and integration commits. No push or tag.
- Slice 8.3 from 4af98e3, checkpoint 7159c96. Desktop +462/-24 including tests and fixtures, 486 touched. No push or tag.
- Slice 8.2 from 6ba6ccf, checkpoint eee9b9b. Desktop +361/-11 with fixtures and tests, 372 touched.
- Slice 8.1 from 94bf1c6, checkpoint d25c5a1. Desktop, migration and harness +427/-9 including tests, 436 touched. No tag or push.
- Slice 7 review 5a99763 is iteration 76 and remediation 7.5 is 77. Desktop from 5a99763 is +555/-48 across 15 files, 603 touched. Excluding only the 10-line external crash fixture in Salon.SyncFaultWorker leaves 593. Checkpoints 5bb2015 (RED), 7cd9d64 (branch cash and competing opens) and f6105c2 (remaining RED).
- Slice 7.4 from 86db85e: desktop +723/-6, 729 touched code/test lines including fixtures and XAML (ViewModel/navigation and tests +534/-6 at 8b80faa, views +189/-0 at a2b097a). Within the approximate 700-line scope.
- Slice 7.3 from e1a2e04, desktop +548/-43 across 17 files. 591 touched including fixtures. Checkpoints 1bb7938 and aca820b. The final record includes access rechecks and schema 12 regression assertions.
- Slice 7.2 desktop +438/-9, 447 touched including fixtures. TillCloseTests +185, TillClose +141, TillPatch +60, SalonRestClient +36/-2, TillViewModel +16/-7. Items 9..11 handed off at the requested split.
- Slice 7.1 desktop +378/-0 including fixtures. TillViewModel 159, SalonRestClient 9, TillTests 210.
- Budget: 250 (hard cap; raised from 100 by owner amendment 2026-12-08 - see BUDGET_AMENDMENT.md)
- Slice 4 actual: 14 (4.1, 4.2, 4.3, 4.4, 4.4b, 4.5, 4.6, 4.7 harness hardening, stabilisation 2, independent review, remediation 4.8a/b/c, close-out).
- Slice 5 actual: 16 (5.1, 5.2, 5.2b, 5.2c, 5.3, 5.4, 5.4b, 5.4c, 5.4d, 5.5, 5.6, 5.6b, 5.7a, 5.7c, 5.7b, close-out 52). Line counts: 5.7a = 316 code+test (172 probe + 144); 5.7c = 413 plus a 63-line harness follow-up; 5.7b = 411 total (AppComposition 168, App shell 70, tests 162 including fixtures). 5.7a is inside ~350; the 5.7c/5.7b cap variances are recorded in CRITIC_LOG.md rather than hidden. Close-out 52 is docs only (evidence, WPF smoke test, owners, tag).
- Slice 6 actual: 6.1 = 977 added / 42 removed code+test lines (over the firm ~300 cap; recorded variance: two independent high-risk fixes plus the independent reviewer's universal-gate, activation-path and resume remediation; no verification was skipped). 6.2 = **400 code+test lines exactly** (MoneyFormatter 26, local checkout catalogue 52, catalogue ViewModel 42, cart ViewModel 97, CheckoutViewModelTests 183), inside the firm ~400 cap. 6.3 = **355 added / 6 removed code+test lines** (CheckoutRules 7, local staff directory 24, cart ViewModel +103/-6, CheckoutDiscountTests 174, CheckoutStaffTests 47), inside the firm ~400 cap; the all-in-one ~491 draft was split per owner instruction, items 4-6 handed to 6.3b. 6.3b = **385 added / 8 removed = 393 touched code+test lines** (CustomerDirectory 84, CustomerLookupViewModel 36, CustomerDirectoryTests 200, existing-file edits 65/8), inside the firm ~400 cap. 6.4a = **298 code+test lines** (CheckoutPaymentViewModel 109, CreditLookup 19, CheckoutPaymentTests 170), inside the firm ~300 cap; items 3-5 (cash/change, tax, C63-1) split to 6.4a2. 6.4a2 = **250 added / 35 removed code+test lines** (BillMath 9, checkout lookups 13, CheckoutPaymentTests 139, CartViewModel 31, CheckoutPaymentViewModel 58), at the firm ~250 added-line cap. 6.4b = 420 added / 17 removed including 36 fixture lines (384 non-fixture additions). 6.4c = 310 added / 0 removed including 83 fixture lines (227 additions excluding lines 227â€“309). Combined 611 non-fixture additions, 17 deletions. 6.4r = +326/-19, 345 touched including fixtures (production +67/-18, tests +259/-1) by git diff --numstat b421a48..3406de1 -- desktop. Within ~450.
- 6.5 desktop diff: +491/-42. 6.6 desktop diff: +348/-6. Combined: +838/-47, including 44 lines of golden data, fakes and test setup. 794 added lines excluding those fixtures.
- 6.7 from ee5ba5b (including fixtures) = desktop +402/-12, harness +3, migration +33. Total +438/-12, 450 touched. Checkpoint f47c092 covered items 1 and 2.
- 6.8 from c02565a = desktop +850/-51, 901 touched including XAML and tests. The checkout fallback is 50 additions over the approximate 800-line target. Setup and recent-bill WPF views moved to 6.8b.
- 6.8b from 08537f1 = desktop +618/-32, 650 touched including XAML and tests.
- Independent end-of-slice review 4e5b8a6 counts as iteration 68 (docs only), consistent with the 6.4 review. Iteration 6.9 is 69. From 4e5b8a6, desktop production +148/-77 and tests +364/-8 total +512/-85 across 32 files, 597 touched including fixtures.
- 6.10 from cb8751b: desktop +333/-70, 403 touched including XAML and tests. Checkpoints 12d56e0 (local write and remap) and 752f601 (Windows dialog and delayed sync regression).
- Forward estimate recorded at 6.9 (owner-directed, 2026-12-08 amendment): 69 used + ~138 remaining = ~207/250, ~43 headroom. Remaining breakdown is the envelope in BUDGET_AMENDMENT.md (6=18; 7=10; 8=18; 9=14; 10=10; 11=12; 12=16; 13=12; 14=14; remediation/regression 25). This replaces the old 56-remaining / 101-of-100 estimate, which the owner judged too low for slices 6-14. Planning figures, not commitments; the cap is a ceiling, not a target. Estimates do not permit skipped verification or weakened tests.

## Requirement Coverage (trace.py, 2026-12-31, iteration 84)
131 requirements, 88 AUTO, 0 manual, 43 uncovered. Exit 1. All FIN-09 through FIN-17 and UXX-01 through UXX-03 have AUTO matches. Project gaps unchanged.

## Defect Counts by Severity (2026-12-31, iteration 84, see merged ledger in CRITIC_LOG.md)
| Severity | Open | Closed in remediation |
|----------|------|-----------------------|
| CRITICAL/BLOCKER | 0 | C73-3 |
| HIGH/MAJOR | 0 | A01, A03, A05, A07–A14 closed on local harness and desktop scope. |
| MEDIUM | 5 | B01–B11 closed locally. R8-14 duplicate reads fixed. F29 including C83-6, R3RR-5, X3-4, C63B-1 and C61-3 retain slice 14 owners and reasons below. |
| LOW/MINOR | 27 | 28 at slice 7 minus R7-16 absorbed by B06. B12 closed in A. B13 and B14 closed in B. Earlier owner assignments in CRITIC_LOG.md. |
| UNTRIAGED | 0 | none |

## Last verification summary (2026-12-31, iteration 84)

Serial STEP 0 passed 43 functions and 729 desktop. Final 735 desktop, 43 functions, 18/18 central fixtures unchanged and 14 RLS checks. Migration 010 applied repeatedly. SDK 10 WPF build clean and isolated activation control visible. Mutant batches 9 and 3 failures, restored suite 735/735. Hashes 5/5. Filtered scan 398 files and 15 rules. Trace 88/131 AUTO, 0 manual and 43 uncovered, exit 1. See TEST_EVIDENCE.md:17950. Human owner session, offline physical PCs, release output scan and hosted parity pending.

## Earlier checks (2026-12-28, 8.4)

Restored menu after manager salary mutation. 16 focused, 703/703 desktop and 43/43 local functions, 18/18 fixture tables unchanged. Salon.App 0 warnings and errors. Five hashes and filtered secret scan clean. Windows WPF fixture loaded 10 owner, 7 manager and 2 helper pages and saved one reviewed expense after cancellation. Owner checklist not yet run. Review permission refresh and uncertain pay before close-out. See TEST_EVIDENCE.md iteration 82.

## Earlier checks (2026-12-28, 8.3)

Baseline 43 functions and 687 desktop. Final build clean, 14 focused, 695/695 desktop, 43/43 functions, 18/18 central tables unchanged. Four mutations caught and restored. Five hashes and filtered source scan passed. See TEST_EVIDENCE.md iteration 81. Real local PostgREST and mock JWTs verified dues, till, ledger, permissions and replay. Payment retry after a lost response uses the same in-memory order. ADR-002 keeps owner pay online and the cash estimate local. For K5 and role visibility limits see OPEN_QUESTIONS. WPF pending.

## Prior verification (2026-12-28, 8.2)

Serial local mock JWT stack. Baseline 43 functions and 683 desktop. Final solution build clean, 687/687 desktop and 43/43 functions, 18/18 central tables unchanged. All three mutations caught. Filtered source scan clean and five hashes OK. Replay, ledger, stock, role denial and delayed product proofs in TEST_EVIDENCE.md iteration 80. WPF wiring in 8.4. Supplier directory local per D4, balance and K5 checks branch-local to this mirror.

## Prior verification (2026-12-26, 7.5)

Local mock-JWT stack only. Baseline 662 .NET and 43 Deno. Final .NET 676/676, Deno 43/43, central fixtures unchanged 18/18, restored Till|Denomination 65/65. Mutations 1, 2, 3 and 7 failed 2, 3, 1 and 1 tests. Original SYN-05 guard plus race cases 4/4 after refinement. Salon.App build with SDK 10.0.400 had zero warnings and errors. The filtered secret scan passed (375 files, 15 rules) and all five protected hashes matched. WPF smoke reached activation using temporary storage. Configured two-PC UI, keyboard, touch, focus and scaling still need the manual checklist. See TEST_EVIDENCE.md at iteration 77.

## Prior verification (2026-12-21, 7.4)

Local harness setup succeeded. Deno 43/43 with 18/18 central fixture tables unchanged and .NET 662/662. Focused till filter 8/8. Helper-menu and mismatched-denominations mutations failed five and one tests respectively, then restored by SHA-256. Salon.App .NET 10.0.400 build: 0 warnings, 0 errors. Secret scan clean, protected hashes verified; trace 81 AUTO and 50 outstanding. WPF mock-identity automation exercised the till and helper route. The rebuilt app also passed a fresh setup, relaunch and opening-status smoke test. The human checklist remains not yet run. See TEST_EVIDENCE.md from the iteration-75 section.

## Prior verification (2026-12-17, 7.3)

Serial baseline 641 .NET and 43 Deno. Windows solution built with no warnings or errors. Final .NET 654/654, Deno 43/43, central fixtures unchanged 18/18. All four mutations failed as intended and were restored by SHA-256. Secret scan clean and protected hashes intact. Evidence starts at TEST_EVIDENCE.md:13130.

Five-sale E1 matched every balance, including expected 14,300, counted 13,800, variance -500, dues 1,500, journal totals 32,900 and trial totals 19,300 per side. Two stores exercised both push orders and a restart. Seven offline failure points passed. Clock coverage assumes a measured offset. Cold starts without a sample remain uncertain. WPF till interaction, hosted identity, physical PCs and independent review remain unverified.

## Prior verification (7.2)

Windows solution built with 0 warnings and 0 errors. Till filter 22/22, full .NET 641/641 and Deno 43/43, 18/18 central fixture tables unchanged. Four mutations across 7.1 and 7.2 failed their target tests and were restored by hash. Secret scan clean, protected hashes intact. Earlier replay failure and final passes are in TEST_EVIDENCE.md. WPF till views, late-record integration, full five-sale E1 and independent review remain pending.

## Prior verification (7.1)

Gate 629 .NET and 43 Deno passed. Till filter 18 passed including replay. Two mutations detected and restored. No WPF run.

## Prior verification (6.10)

629/629 .NET and 43/43 Deno passed in sequence. Both barcode mutations failed their intended tests and the source was restored by SHA-256. Central fixtures unchanged 18/18. Windows build reported zero warnings and errors, and a fresh loopback profile reached activation and exited 0. Configured checkout and physical barcode hardware await owner verification. Secret scan and protected hashes passed. Trace reported 74 AUTO and 57 later-work gaps. See TEST_EVIDENCE.md.

## Prior verification (2026-12-17, 6.9)
617/617 .NET and 43/43 Deno passed serially. Central fixtures unchanged 18/18. Windows build had zero warnings and errors. Fresh loopback WPF showed activation and exited 0. No configured UI or physical peripheral verification this iteration. All seven temporary changes failed targeted tests and were restored by SHA-256. Secret scan clean and SQL/master hashes unchanged. Trace remains nonzero for 57 gaps. BIL-15 has a service test but no bound create-product action. See TEST_EVIDENCE.md and ADR-015.

## Prior verification (2026-12-16, 6.8b)
583/583 .NET and 43/43 Deno. The local central fixtures stayed unchanged (18/18). The selected-bill and wrong-subject mutations each failed and were restored. Windows built with zero warnings/errors. On a fresh profile with loopback mock services, WPF activated, signed in for setup, suggested D2, registered the device, opened staff sign-in and closed and relaunched with the device retained. The same smoke signed in online and loaded a seeded bill in Recent bills. The secret scan and protected hashes passed. See TEST_EVIDENCE.md for the verification boundary.

## Prior verification (6.8)
Baseline 562/562 .NET and 43/43 Deno. The shell/checkout run passed 581/581 .NET and 43/43 Deno. Central fixtures stayed unchanged (18/18). Windows built with zero warnings/errors, opened the fresh activation form and closed with exit code 0. Both route/permission mutations failed and were restored. The scan and protected hashes passed. Use TEST_EVIDENCE.md and the owner checklist for the WPF checks still pending.

## Prior verification (6.7)
Baseline 551/551 .NET and 43/43 Deno. Final 562/562 .NET, 43/43 Deno, 18/18 central tables unchanged and Windows build clean. Three mutations failed as intended and were restored. Secret scan and protected hashes passed. See TEST_EVIDENCE.md. No new open findings. Windows checkout interaction and hardware remain unverified.

## Prior verification (6.6)
Baseline 539/539 .NET and 43/43 Deno. Final 551/551 .NET, Windows build with zero warnings or errors, 43/43 Deno and 18/18 central fixture tables unchanged. The 58 mm width, manual helper drawer and missing WhatsApp encoding mutations each failed the intended test and were restored byte-for-byte. The mock-JWT harness replayed print and WhatsApp audit pushes twice with two server rows. Secret scan and SQL/master hashes passed. See TEST_EVIDENCE.md for command output. Hardware, shell launch and WPF checkout interaction are unverified.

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
- 6.10 closes REV6-6 with offline product creation, duplicate reuse, and barcode remapping through the Windows checkout flow. REV6-17 remains with slice 6 close-out.
- 6.9 resolves 15 of 17 independent review findings. No tag or exit claim. Grace and read-only now permit saved actions with local audit and paused sync. See ADR-015 for the policy and setup retry exception.
- 6.8b closes R68-4. A fresh activated PC uses the authenticated staff subject to load setup records and the global prefix snapshot, then binds and stores the actor session. The existing D13 service registers the selected branch and main-till setting. Recent bills binds selection to receipt and void actions, and D9 helper approval also covers manual drawer opening. Configured WPF shutdown now releases the dispatcher before waiting on background cleanup. Independent review at 4e5b8a6 reported 2 HIGH, 7 MEDIUM and 8 LOW. The 6.9 dispositions are in CRITIC_LOG.md.
- 6.8 checkpoint daec64d covers the platform-neutral shell route, checkout keyboard commands and direct-void role policy. Checkpoint a547a1f binds activation, login and checkout. The further licence refinement shares the shell route for the save gate and releases deferral after the final item is removed. Finish-setup bootstrap and the recent-bills and void WPF dialogs are 6.8b. Payment, sharing and peripheral interactions await owner verification on a configured PC.
- 6.7 COMPLETE at service level. ReceiptActions handles single-use manager PINs, local audit, K9, pending insert dependencies and the newest 100 own-branch bills over 24 hours. Local salon migration 005 adds the server check after 000. Human review is pending. The mock-JWT harness proved cash and credit reversals, offline reconnect, restored dues, balanced trial, duplicate handling and both K9 refusals.
- 6.5 and 6.6 COMPLETE at the service and adapter level. Receipt, print, drawer, share and barcode tests passed. Manual drawer audit stays in encrypted local storage. Windows checkout screen integration and physical verification remain in 6.8.
- 6.4r COMPLETE (iteration 62). R64-2 delayed customer and dead insert tested with PostgREST, balanced trial and exact cash. R64-1 rotates on staff edits, clears payments and rejects a changed retry note. R64-3 validates actor in preflight, counter and checkout transactions. R64-4 limits each gate wait to one second. M5 now fails, sync time comes from pull, and D1 variable scale is accepted. All isolated mutations restored by hash. Independent review runs later.
- 6.4 REVIEW (iteration 61, docs only). Independent money-path review of `05fd6bd..439ef89`: baseline reproduced (526/526 .NET, 43/43 + 18/18 Deno/central, 0 warnings), 13 temporary probes (2 against the real harness) and 7 mutations (6 red, M5 green = R64-5). Findings R64-1..R64-7: 1 HIGH, 3 MEDIUM, 3 LOW. **Slice 6 is not exit-ready**: no production fix, no tag, `opencode.json` untouched.
- 6.4c COMPLETE. Real worker, local PostgREST and mock JWT. Five sales, six items, five payments and unchanged ledger counts after literal replay. Both interrupted saves finished within two seconds.
- 6.4b COMPLETE. Checkout and queue commit together. Key rotation follows accepted cart mutations. See ADR-014.
- 6.1 COMPLETE (R5R-4/R5R-1): production sync loop + 5-minute future-`issued_at` skew; .NET 464/464, Deno 43/43, scans/hashes/trace green; mutation RED/restore recorded. 977 added / 42 removed code+test lines; cap variance recorded in CRITIC_LOG.md.
- 6.2 COMPLETE (checkout ViewModel): MoneyFormatter, local-mirror catalogue, cart, custom line, package expansion, product lines; .NET 470/470, Deno 43/43, scan/hashes/trace green; inactive-item mutation RED/restore recorded. **400 code+test lines exactly** (26+52+42+97+183), inside the firm cap.
- 6.3 COMPLETE (split): line/bill discounts (BIL-04/05) + per-service-line helper (BIL-06); .NET 482/482, Deno 43/43, scans/hashes/trace green; helper mutation RED/restore recorded. **339 added / 7 removed code+test lines**, inside the firm cap. Items 4-6 (customer lookup/create, walk-in rule, local write path/privacy) were handed to 6.3b.
- 6.3b COMPLETE: customer lookup/create (BIL-07/D8), walk-in rule, atomic local write/failure/concurrency, privacy/escaping, conflict-remap cart rebind; .NET 494/494, Deno 43/43, scan/hashes/trace green; outbox-skip mutation RED/restore recorded. **385 added / 8 removed = 393 touched code+test lines**, inside the firm cap. The 6.3 draft was reviewed, corrected (name whitespace + real ViewModel/concurrency/failure/remap coverage) and never trusted blindly.
- 6.4a COMPLETE (split): payment lines (BIL-08), credit (BIL-09/K2 via the local dues mirror) and one pure `ReadyToSave` blocker result; .NET 503/503, Deno 43/43, scan/hashes/trace green; K2 over-limit mutation RED/restore recorded. **298 code+test lines**, inside the firm ~300 cap. Items 3-5 (cash tendered/change, salon-settings tax, C63-1 cart-mutation invalidation) handed to 6.4a2; saving followed in 6.4b.
- 6.4a2 COMPLETE: cash tendered/change (BIL-10), salon-settings tax (BIL-18) and C63-1 payment invalidation (cart revision clears payments + tendered, fixed notice, derived readiness); .NET 513/513, Deno 43/43, scan/hashes/trace green; surviving-payment mutation RED/restore recorded. **250 added / 35 removed code+test lines**, at the firm ~250 added-line cap. Saving followed in 6.4b.
- WPF smoke test partially run by owner 2026-12-12 (launch, single-instance, clean exit passed); relaunch pending; full UI checks wait for 6.8.

## Graphify (dev navigation tool - NEVER evidence)
Query the existing graph before reading large files. Rebuild in a temporary source snapshot and publish only the generated graph reports. Filter environment names from the path list before inspecting metadata or copying sources. Skip reparse points.
```powershell
$repo = (Get-Location).Path
$py = "C:\Users\Asad\AppData\Local\Programs\Python\Python313\python.exe"
& $py -m graphify query "DeadLetters MoneyScreenViewModel PullWorker StaffPayments ExpenseViewModel" --budget 400
$snapshot = Join-Path $env:TEMP ('salon-graph-' + [guid]::NewGuid().ToString('N'))
$excluded = '(?i)(^|[\\/])(?:\.env[^\\/]*|env(?:\.[^\\/]*)?|[^\\/]+\.env(?:\.[^\\/]*)?)(?:[\\/]|$)'
foreach ($relative in (git -c core.quotepath=false ls-files --cached --others --exclude-standard)) {
    if ($relative -match $excluded) { continue }
    $entry = Get-Item -LiteralPath (Join-Path $repo $relative) -Force -ErrorAction SilentlyContinue
    if (!$entry -or $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
    $target = Join-Path $snapshot $relative
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
    Copy-Item -LiteralPath $entry.FullName -Destination $target
}
$out = Join-Path $snapshot 'graphify-out'
[void][IO.Directory]::CreateDirectory($out)
$reports = 'graph.json','graph.html','GRAPH_REPORT.md','.graphify_labels.json','.graphify_labels.json.sig','.graphify_root'
foreach ($name in $reports) {
    $source = Join-Path "$repo\graphify-out" $name
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $out }
}
Push-Location -LiteralPath $snapshot
try { & $py -m graphify update . } finally { Pop-Location }
if ($LASTEXITCODE -eq 0) {
    foreach ($name in $reports) {
        $source = Join-Path $out $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination "$repo\graphify-out" -Force }
    }
}
```
Iteration 84 rebuilt the filtered snapshot after the handoff edits. 5344 nodes, 14531 edges, 255 communities. Existing Linux mobile header warning. Dev navigation only.

## NEXT ACTION
Await owner approval for slice 9. Once approved, read the slice 9 staff requirements in MASTER_PROMPT.md section 1.6 and the relevant D/K rows before planning the first staff tests.

## How to Resume (fresh session)
Read AGENTS.md, PROGRESS.md, CRITIC_LOG.md and the relevant MASTER_PROMPT sections. Use Windows PowerShell 5.1 and SDK 10.0.400. The original temporary SDK is incomplete. This run built with the disposable copy under %TEMP%\salon83A-fc7d\sdk10 using the standard compiler server. Prefer a complete pinned SDK if the copy expires. From root run tools/harness/setup_harness.ps1 (through 010), then tools/test_functions.ps1 (43). From desktop run dotnet test Salon.slnx --no-restore (735). One suite at a time, local mock JWTs only. Use the filtered snapshot for scan, trace and graph. Keep environment files excluded. See OPEN_QUESTIONS.md for ADR-017 allocation and costs, ADR-002 retry lifetime, report scope and unresolved policy choices. Slice 8 closed at iteration 85. Await owner approval before starting slice 9.

## Slice 6 close-out — iteration 71

| MEDIUM | Owner | Reason |
|---|---|---|
| F29 | Slice 14 | Full-table dues/open-bill mirror reads need measured bounded queries. |
| R3RR-5 | Slice 14 | Bound pending-outbox reads with keyset pagination while preserving blocked dependencies. |
| X3-4 | Slice 14 | Measure and design immediate canonical field merging after ID remap for two-PC unsent edits. |
| C63B-1 | Slice 14 | Customer search materializes active customers before filtering; measure and bound for large salons. |
| C61-3 | Slice 14 | Push/pull serialization can delay pull behind a long push on the shared SQLite connection. Measure network wait and separate network I/O from local write gating where safe. |

REV6-17 closed after the independent re-check and close-out verification. See TEST_EVIDENCE.md and CRITIC_LOG.md. At slice 6 close-out there were 0 CRITICAL, 0 HIGH, 5 MEDIUM and 23 LOW. Hardware, configured WPF and hosted-service checks remain with the owner in MANUAL_TESTS.md.

## Slice 7 close-out - iteration 78

Complete at desktop/local-harness scope. Independent re-check passed with 0 CRITICAL, 0 HIGH, 5 MEDIUM and 28 LOW open. All five MEDIUM findings retain slice 14 ownership and reasons in CRITIC_LOG.md. Human WPF, two-PC and drawer checks remain unverified in MANUAL_TESTS.md.

Serial gates: 676/676 .NET, 43/43 Deno, 18/18 central fixture tables unchanged, filtered scan clean, five protected hashes OK. Trace: 131 IDs, 81 AUTO, 0 manual, 50 uncovered, exit 1. See TEST_EVIDENCE.md for output.

## Slice 8 close-out — iteration 85

Slice 8 is done. The independent re-check in CRITIC_LOG.md found 0 open CRITICAL, HIGH, MEDIUM and LOW in the slice ledger. Project-wide open counts remain 0 critical, 0 high, 5 medium and 27 low. The five medium owners and reasons are recorded in the earlier ledger. Local gates passed 43 functions, 735 desktop tests, the filtered secret scan and five protected hashes. Trace returned 88 AUTO of 131 and exit 1 for 43 other project gaps. See TEST_EVIDENCE.md for output. Human checks remain unrun in MANUAL_TESTS.md. No production service was verified.

Tag slice-8-done was created once at 5c5ea39e21d061b3bd836121be87ec35c441ee1c.
