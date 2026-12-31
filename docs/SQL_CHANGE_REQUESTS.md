# SQL_CHANGE_REQUESTS.md
# Known gaps in 01/02 SQL (K1-K12) - client mitigations + proposed additive fixes

## K1: Bill payments sum != bill total not enforced server-side
- **Scenario**: Client bug or malicious request could insert bill_payments that do not sum to bills.total
- **Evidence**: No CHECK constraint or trigger on bills/bill_payments enforcing Σ payments = total
- **Client mitigation**: UI blocks mismatch; owner "integrity monitor" runs query G11 (04_salon_queries.sql)
- **Proposed fix**: Add trigger on bill_payments AFTER INSERT/UPDATE/DELETE that verifies Σ amount = bills.total for completed bills; raise exception if mismatch
- **Severity**: HIGH

## K2: credit_limit not enforced server-side (only credit_allowed)
- **Scenario**: Customer with credit_limit=5000 could accumulate 10000 in dues via multiple credit sales
- **Evidence**: customers.credit_limit has CHECK (>=0) but no trigger enforcing it on bill_payments method=credit
- **Client mitigation**: Client checks current dues against credit_limit before allowing credit sale
- **Proposed fix**: Add trigger on bill_payments WHERE method=credit that sums customer dues (via journal_entries 1100) + new credit amount <= credit_limit
- **Severity**: HIGH

## K3: created_by not forced to my_staff_id()
- **Scenario**: Malicious client could set created_by to another staff ID
- **Evidence**: No BEFORE INSERT trigger setting created_by = my_staff_id()
- **Client mitigation**: Per-actor sessions (D3) - each outbox row pushed with actors own Supabase session; RLS ensures created_by matches auth user
- **Proposed fix**: Add BEFORE INSERT trigger on all business tables (bills, bill_items, bill_payments, expenses, etc.) setting NEW.created_by = public.my_staff_id()
- **Severity**: MEDIUM

## K4: Closed till session cannot be reopened
- **Scenario**: Manager realizes opening count was wrong after close
- **Evidence**: till_sessions EXCLUDE constraint prevents overlap; no reopen function
- **Client mitigation**: No reopen feature; corrections via new entries (top-up/withdrawal) in next session
- **Proposed fix**: None (design choice - append-only)
- **Severity**: LOW (accepted)

## K5: Over-payment of payables/receivables not blocked
- **Scenario**: payable_payments could exceed expense/purchase amount; receivable_payments could exceed dues
- **Evidence**: No trigger checking Σ payments <= original amount
- **Client mitigation**: Client blocks over-payment
- **Proposed fix**: Add triggers on payable_payments and receivable_payments verifying Σ <= source amount
- **Severity**: MEDIUM

## K6: purchases.total_amount vs Σ items not enforced
- **Scenario**: purchase_items sum could differ from purchases.total_amount
- **Evidence**: purchase_items has CHECK line_total = qty * unit_cost but no aggregate check
- **Client mitigation**: Client sums items before insert
- **Proposed fix**: Add trigger on purchase_items AFTER INSERT/UPDATE/DELETE updating purchases.total_amount = Σ line_total
- **Severity**: MEDIUM

## K7: Negative stock allowed
- **Scenario**: Sale of more items than in stock
- **Evidence**: stock_movements has no CHECK preventing negative running total
- **Client mitigation**: UI warns on low stock; no hard block
- **Proposed fix**: None (design choice - warn only)
- **Severity**: LOW (accepted)

## K8: Commission uses line_total (after line discount, before bill discount)
- **Scenario**: Commission rate applies to line_total which excludes bill-level discount
- **Evidence**: bill_items.commission_amount computed server-side from line_total; bill discount not factored
- **Client mitigation**: Document assumption; owner sees it in rpt_commission
- **Proposed fix**: None (documented behavior)
- **Severity**: LOW (accepted)

## K9: reverse_bill does not reverse receivable_payments/write-offs
- **Scenario**: Void bill that already has dues payments/write-offs
- **Evidence**: 04_salon_queries.sql G8 void only updates bills status; no reversal of receivable_payments
- **Client mitigation**: Block void if any receivable_payments or writeoffs exist (D6)
- **Server check for human review**. The local 6.7 test BIL17_FIN05_Harness observed a successful authenticated PATCH after a linked receipt on unmodified 02. Additive salon migration 005_bill_void_guard.sql follows 000 and checks both linked tables before void. Linked inserts lock the bill and refuse an already void bill. It adds no ledger calculations. Applied twice locally only. The original client guard remains necessary for offline use.
- **Severity**: LOW (accepted)

## K10: No device credential column in central devices
- **Scenario**: How does central verify device identity?
- **Evidence**: central.devices has no token/credential column
- **Client mitigation**: Token is the credential (D2); Edge Function validates token signature
- **Proposed fix**: None (design choice)
- **Severity**: LOW (accepted)

## K11: pin_hash readable by managers for helpers
- **Scenario**: Manager can read helper PIN hashes via staff_private
- **Evidence**: RLS allows manager to read staff_private for helpers
- **Client mitigation**: PIN hashes stay in encrypted local DB, never logged; only bcrypt hash stored
- **Proposed fix**: None (mitigated by encryption + no logging)
- **Severity**: LOW (accepted)

## K12: Per-salon schema versioning absent
- **Scenario**: Portal cannot track which migrations applied to which salon
- **Evidence**: No schema_migrations table in 02_salon_template.sql
- **Client mitigation**: Migration 000 (authored in slice 4.5) creates public.schema_migrations(version, applied_at) in both local harness DBs and the salon build
- **Proposed fix**: `/sql/migrations/000_schema_migrations.sql` — ADDITIVE, IDEMPOTENT, FORWARD-ONLY; **HUMAN REVIEW REQUIRED before any real project**. RLS enabled; anon/authenticated have no read/write; service role select/insert only; migration runner/table owner retains full control
- **Severity**: HIGH (blocking portal feature ADM-15); local mitigation tested, real deployment not applied

## ADM-13: Concurrent support-grant creation is not transactional
- **Scenario**: Two simultaneous owner requests can both observe no active grant before either PostgREST insert completes
- **Evidence**: `/sql/01_admin_control.sql` support_grants has no salon/active uniqueness constraint; support-grant uses a status check followed by a separate insert (ADR-009)
- **Client mitigation**: `support-grant` calls the additive central RPC `create_support_grant_singleton`; its per-salon advisory transaction lock closes the check/insert race while preserving the existing 409 response
- **Implemented for human review**: `/sql/migrations/001_support_grant_singleton_central.sql` — ADDITIVE, IDEMPOTENT, FORWARD-ONLY, CENTRAL-ONLY; **HUMAN REVIEW REQUIRED before any real project**. Applied twice only to the local central harness; service-role execute only; 10 parallel creates produce exactly one active row
- **Severity**: CLOSED locally in 4.6 (real concurrent test green); production deployment remains pending human SQL review

## LIC-01/LIC-10: Activation recovery, device-limit race, and revocation bypass
- **Scenario**: A post-redemption signing/config failure or lost 200 stranded a salon; concurrent codes could exceed `max_devices`; a fresh code cleared portal revocation (R4S-1/R4S-5/R4S-6).
- **Evidence**: Permanent reviewer probes failed before the fix: signing failure consumed the code, revoked fingerprint activated, and ten delayed parallel redemptions returned ten 200s on a one-device plan. RED output is in TEST_EVIDENCE.md.
- **Client mitigation**: ADR-010 validates configuration/signs before mutation, allows same-code/same-fingerprint recovery for 15 minutes, and preserves generic refusal for other fingerprints and revoked devices.
- **Implemented for human review**: `/sql/migrations/002_activation_recovery_central.sql` — ADDITIVE, IDEMPOTENT, FORWARD-ONLY, CENTRAL-ONLY; **HUMAN REVIEW REQUIRED before any real project**. Adds `prepare_activation_code` and `redeem_activation_code_v2`, service-role execute only; per-salon advisory transaction lock makes count+insert atomic. Applied twice only to the local central harness; excluded from salon builds.
- **Severity**: HIGH (R4S-1) closed locally with 36/36 Deno tests; MEDIUM R4S-5/R4S-6 closed locally with real revocation and ten-way concurrency probes. Production deployment remains pending human SQL review.

## SEC-09: Activation failure count/insert is not atomic
- **Scenario**: Twenty parallel failures could pass the separate count check and exceed ten hourly records; textual IP variants created separate buckets (R4S-3/R4S-4).
- **Evidence**: RED probes produced 13 HTTP 400s plus seven 429s in one 20-request burst, and the mapped-IPv6 request bypassed a full IPv4 bucket. Exact output is in TEST_EVIDENCE.md.
- **Client mitigation**: IPv4, IPv4-mapped IPv6 and equivalent IPv6 spellings are canonicalized before hashing; only the rightmost proxy-appended XFF entry is trusted (ADR-010). Count-store outages now return 500 rather than a false 429.
- **Implemented for human review**: `/sql/migrations/003_activation_rate_limit_central.sql` — ADDITIVE, IDEMPOTENT, FORWARD-ONLY, CENTRAL-ONLY; **HUMAN REVIEW REQUIRED before any real project**. `reserve_activation_failure` takes a per-message advisory transaction lock and performs hourly count+insert atomically, service-role execute only. Applied twice only to the local central harness; excluded from salon builds.
- **Severity**: MEDIUM; closed locally by 20-way real concurrency (ten 400/ten 429/ten rows), mapped-IP and equivalent-IPv6 tests. Production deployment and real ingress XFF behavior remain pending human review.

## LIC-10: Legacy stored fingerprint case can bypass revocation
- **Scenario**: A device row written before request normalization (or manually) can store uppercase hexadecimal; an exact lookup then misses the revoked row and activates a duplicate device (R4C-3).
- **Client mitigation**: The Edge handler continues to canonicalize request fingerprints to lowercase; the database lookup must also tolerate legacy stored case rather than trusting every writer.
- **Implemented for human review**: `/sql/migrations/004_activation_fingerprint_case_central.sql` — ADDITIVE, IDEMPOTENT, FORWARD-ONLY, CENTRAL-ONLY; **HUMAN REVIEW REQUIRED before any real project**. Replaces both activation RPCs with case-insensitive matching, refuses when any matching row is revoked, then deterministically selects active-only rows while preserving the advisory lock, generic refusal and service-role-only grants. Applied twice only to the local central harness; excluded from salon builds.
- **Severity**: LOW; closed locally by the real uppercase-stored revoked-fingerprint test (400, unchanged code/revocation, one device). Production deployment remains pending human review.

## Slice 6 human review — migration 005 (K9 void check)

Review additive salon migration `005_bill_void_guard.sql` before any hosted deployment. It checks linked receivable payments and write-offs before void and locks the bill on linked inserts. Local harness application passed; human SQL review remains pending. See K9 above.

## FIN-09 helper payouts — migration 006, human review pending

HIGH closed on local harness. The /02 expenses_insert policy accepts paid cash rent from a helper and does not bind created_by (K3). FIN09_ExpenseRls failed before the added check. The additive restrictive policy in 006_helper_payout_guard.sql limits authenticated helpers to the five FIN-09 codes and their own staff ID. Keep the existing branch, role, payment and licence checks. Review before any hosted use.

## Slice 8 A03 and A04, 007_payroll_guards.sql

HIGH manager payroll bypass (FIN-10/17), MEDIUM advance over-recovery (FIN-16/17). FIN10_A03_Payroll accepted both codes locally and remotely, and FIN17_A04_Recovery accepted a second deduction after full recovery. Add a restrictive expense insert policy and an after-insert check serialized by staff. Compare deductions and advances per staff and branch. Ignored UUID replays do not run the check. Local only, human review required before hosted use.

## Slice 8 A09, 008_payable_balance.sql

HIGH K5. FIN11_A09_ServerCap showed a second PC could push 60 after 60 against a 100 expense. On actual insert, lock the unpaid expense or purchase and recompute the total in the parent branch. Reject missing, paid or overdrawn parents, including multi-row overpayment. Local harness only. Human review required.

## Slice 8 A13, A14 and B03, 009_dues.sql

HIGH FIN-14/15. FIN14_A13_A14_Balances saw 700 for a helper after 100 was written off and the server accepted 601. Expose existing staff-authorized salon totals and branch-authorized adjustments without reasons, actors or ledger rows. Restrict linked settlements to the bill branch, customer and remaining balance under the parent lock from 005. Only the local harness was migrated, twice. Human review of projection grants and business rules required before deployment.

## Slice 8 B · 010_money_directories.sql and K5

010 adds supplier_directory and expense_directory under existing base RLS, an acquisition-order index and a stock purchase trigger on product_costs. Apply to the local salon after 009. Human review before deployment. See ADR-017.

K5 additive proposal for slice 14 hardening. 008 guards expenses and purchases, 005/009 protect linked receipts and write-offs. To cover an unlinked credit racing a payment on another bill, add an AFTER INSERT constraint trigger on both receivable tables. Lock the customer row then recompute completed credit less non-credit tenders and all settlements for that customer in the bill branch, using the recorded branch only for unlinked rows. Reject a negative balance with P0001. Keep the existing per-bill lock and ID replay rules. Recheck bill voids under the same lock order. Validate with two concurrent authenticated PCs, a duplicate UUID, a write-off and a simultaneous void. Until that test, unlinked imports can consume aggregate credit between syncs. The desktop creates linked receipts. Slice 14 owns this extension because the current SQL contract also allows historical unallocated balances and needs void and import compatibility tests.
