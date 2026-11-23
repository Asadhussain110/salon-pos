# REQUIREMENTS.md
# Verbatim copy of register from 1.6 + columns: slice, test name, status

| ID | Description | Slice | Test Name | Status |
|----|-------------|-------|-----------|--------|
| BIL-01 | Checkout shows active services grouped by category with search; keyboard-first; fast tap-to-add. |  |  | pending |
| BIL-02 | Custom open-price line (description + price, `item_type='custom'`). |  |  | pending |
| BIL-03 | Packages/deals add to a bill as expanded service lines (design D5). | 1 | PackageAllocationTests | Core maths complete; bill/UI in slice 6 |
| BIL-04 | Line discount: percent (0–100) or rupees, per line. Whole-bill discount: percent or rupees, applied after line discounts. Both may coexist. No cap, every role. | 1 | BillMathTests, BillMathPropertyTests | Core maths complete; checkout/UI in slice 6 |
| BIL-05 | Every discount stores type, value and computed rupee amount (SQL columns); appears in the owner discount report. | 1 | BillMathTests | Core DTO/math complete; persistence/report later |
| BIL-06 | Each SERVICE line requires the helper who performed it (`staff_id`); asked at checkout per line. Product lines: optional helper. |  |  | pending |
| BIL-07 | Customer name + phone asked at checkout; phone is the unique key (normalized, see D8); autocomplete by phone or name; create on the fly. Walk-in with no customer allowed only when there is no credit line and no sharing. | 1 | NormalizationTests | D8 phone + SQL identity complete; checkout/autocomplete UI slice 6 |
| BIL-08 | Payment lines: cash, easypaisa, jazzcash, bank_transfer, other, credit ("pay later"); any mix; Σ lines = bill total exactly; non-cash methods are INFORMATION ONLY (optional reference), no gateway. | 1 | BillMathTests, BillMathPropertyTests | Sum-validation complete; checkout UI slice 6 |
| BIL-09 | Credit line needs a customer with phone, `credit_allowed`, and (client-side) within `credit_limit`; the screen shows the resulting balance. |  |  | pending |
| BIL-10 | Cash tendered → change calculator. Only the amount attributed to the bill is stored as the cash payment. |  |  | pending |
| BIL-11 | Bill number = device prefix + zero-padded local counter (e.g. `D1-000123`), unique, never reused, survives crash, reinstall-restore and multiple PCs. | 1 | DeviceAndBillNumberTests | Local counter format/reopen/concurrency/per-prefix + abandoned-checkout burn/no-reuse (ADR-003); reinstall-restore + real multi-PC sync later |
| BIL-12 | After checkout: "Send bill" → WhatsApp `wa.me` link prefilled from `salon_settings.whatsapp_template` (`{salon}`, `{bill_no}`, `{services}`, `{total}`), the helper presses Send; email fallback via `mailto:`; print. Each action logged in `bill_shares`. No WhatsApp API, no unofficial libraries. | 1 | NormalizationTests (wa.me URL only) | URL builder complete; template/share/print action slice 6 |
| BIL-13 | Receipt: 80mm and 58mm thermal (ESC/POS) and a normal Windows printer; header/footer from `salon_settings`; shows lines, discounts, total, payment lines, balance on credit; reprint allowed and logged (`bill_shares.channel='print'`). |  |  | pending |
| BIL-14 | Cash drawer: ESC/POS pulse after a cash payment; manual open is manager/owner only and logged. Optional per PC. |  |  | pending |
| BIL-15 | Barcode: scanner as keyboard-wedge into a text box (Enter); typing the code manually is identical; unknown barcode offers "create product" to manager/owner; works with no scanner. |  |  | pending |
| BIL-16 | Retail product lines use `products.sale_price`; stock decrement is done by server triggers (do not insert `stock_movements` for sales). |  |  | pending |
| BIL-17 | Void: manager/owner, reason required, nothing deleted (D6). |  |  | pending |
| BIL-18 | Tax: `salon_settings.tax_rate_pct` (default 0); `tax_amount = round((subtotal − bill discount) × rate / 100, 2)`. | 1 | BillMathTests, BillMathPropertyTests | Core maths complete |
| BIL-19 | Every record (bill, item, payment, payout, punch, top-up…) stores date AND time (UTC, shown Karachi), the PC (`device_id`) and the staff member (`created_by`). Timestamps are never editable; corrections are new rows. |  |  | pending |
| BIL-20 | Recent bills (last 24 h, own branch) list for reprint/share/void for all roles. Full history, filters and sorts are owner-only reports (REP). |  |  | pending |
| FIN-01 | No fixed salon timings. A till SESSION is open until closed; several per calendar day allowed; a branch has one drawer and one open session. |  |  | pending |
| FIN-02 | Opening cash is prefilled with the previous session's counted closing. The person counts the drawer; if the count differs from the expected, a reason is required and the server posts the difference to Cash Over/Short (design D7). First-ever session posts to Owner Capital. |  |  | pending |
| FIN-03 | Cash top-up ("small change", e.g. Rs 2,000 in 10/20/50/100 notes) may be added ANY time, opening or mid-day, as a `till_entries` `owner_cash_in` row with denominations. It is not revenue. |  |  | pending |
| FIN-04 | Owner withdrawal any time as `owner_withdrawal`. It must be recorded BEFORE closing. |  |  | pending |
| FIN-05 | Expected cash = opening + cash bill payments + cash dues received + owner top-ups − cash payouts/expenses paid in cash − owner withdrawals − cash advances/salary paid in cash − cash supplier/bill payments − cash voids/refunds. Closing count is entered; variance (counted − expected) is stored and NEVER hidden. | 1 | TillMathTests, LocalMirrorParityTests | Core formula + live `till_expected` parity incl. same-PC cash salary; offline result is explicitly ESTIMATE with pinned other-PC divergence; server value required at close (ADR-002); close UI later |
| FIN-06 | Denomination form (PKR 5000, 1000, 500, 100, 50, 20, 10 notes; 5, 2, 1 coins) for opening, closing and top-ups; the total must equal the amount. | 1 | DenominationTests | Complete set/matching math; UI later |
| FIN-07 | Close is done on the main till PC by manager/owner; approval by manager/owner (mobile too). A closed session is locked (SQL guard). |  |  | pending |
| FIN-08 | Multi-PC: before close, show each PC's sync status ("PC2: 3 records not synced"); manager may close with a logged warning. Records from another PC that arrive after close join the session by timestamp, the server recalculates, flags `late_records_flag`, and the owner is notified in-app. |  |  | pending |
| FIN-09 | Helper cash payout (tea, delivery…) = `expenses` row `paid`/`cash`, category from the allowed helper list (Food 5400, Repairs 5500, Misc 5600, Supplies 5700, Utilities 5200). |  |  | pending |
| FIN-10 | Expenses: rent, utilities, food, repairs, misc, supplies, owner-added custom expense categories (codes `5xxx`). |  |  | pending |
| FIN-11 | Unpaid bills become payables (`expenses.payment_status='unpaid'`, due date); paid later, in parts, by any method (`payable_payments`); over-payment blocked client-side. |  |  | pending |
| FIN-12 | Suppliers; purchases with items (what, quantity, unit cost, line total), category stock/consumable/equipment; paid now or later in parts; supplier balance report. |  |  | pending |
| FIN-13 | Equipment/upgrade purchases are assets (category `equipment`). |  |  | pending |
| FIN-14 | Receivables: credit sales create customer dues; receive dues later by any method (cash enters the drawer; revenue is NOT re-counted); owner write-off with reason. | 1 | LocalMirrorParityTests | Dues mirror parity complete (vs `customer_dues_list`); screens later |
| FIN-15 | "Has dues" filter on customers/bills lists for helper, manager and owner; dues report (who owes, how much, age); `wa.me` reminder button. | 1 | LocalMirrorParityTests | Local filter/search/open-bills mirror parity complete (vs `customer_dues_list`/`customer_open_bills`); lists UI + `wa.me` later |
| FIN-16 | Staff advance: one action creates the `staff_advances` row (ledger 1300; if cash it also reduces the till) and is later recovered via `salary_payments.advance_deducted`. |  |  | pending |
| FIN-17 | Owner pays salary and commission (`salary_payments`, kinds salary/commission/bonus). Attendance never feeds this. |  |  | pending |
| FIN-18 | Owner reports from the double-entry ledger: income statement, balance sheet, cash flow, trial balance. |  |  | pending |
| FIN-19 | Non-cash payment methods are listed separately (information), never in drawer cash. |  |  | pending |
| FIN-20 | Owner "export my data" (CSV/JSON of their own data) for contract exit. |  |  | pending |
| STF-01 | Staff are stored by CNIC (13 digits, unique, `staff_private`); shown masked except last 4. Customers keyed by phone. | 1 | NormalizationTests | CNIC normalization/mask complete; CRUD/UI later |
| STF-02 | Commission rules: OWNER ONLY, 0–100 %, default / per staff / per service / staff+service (most specific wins), append-only history; old bills keep their rate. |  |  | pending |
| STF-03 | Monthly salary per staff (owner only). |  |  | pending |
| STF-04 | Roles owner/manager/helper; one staff row per person; leaving = inactive, kept for history. |  |  | pending |
| STF-05 | Manager sets/resets helper PINs (4–8 digits, bcrypt, `set_staff_pin`); owner sets any. |  |  | pending |
| STF-06 | Staff logins are created only through the `create-staff-login` Edge Function. |  |  | pending |
| STF-07 | Commission earned (staff report) and paid (salary_payments kind commission) with balance. |  |  | pending |
| ATT-01 | One method per salon: `pin` or `fingerprint`. Fingerprint requires `app_state.fingerprint_enabled` (vendor) and the owner choosing it; default `pin`. |  |  | pending |
| ATT-02 | Staff identity is the CNIC record; punching uses a short PIN, never typing 13 digits. |  |  | pending |
| ATT-03 | PIN punch: pick name + PIN; alternates in/out by last punch; several pairs per day; a check-out belongs to the last open check-in; night shifts across midnight work (work date = Karachi date of the check-in). | 1 | AttendanceMathTests, AttendanceSqlParityTests | Local report pairing complete incl. SQL check-out semantics; punch UI slice 9 |
| ATT-04 | In fingerprint mode PIN punching is disabled. PIN LOGIN to the POS is a different function and keeps working. |  |  | pending |
| ATT-05 | Fingerprint reader (e.g. ZKTeco) behind an `IAttendanceReader` interface with a real adapter and a fake; templates stay on the reader; the DB stores only `reader_serial` + `reader_user_id` → staff. Log pulling is idempotent (deterministic UUIDv5 from serial+user+timestamp). |  |  | pending |
| ATT-06 | "Add fingerprint" is visible only in fingerprint mode and needs the manager/owner PASSWORD (re-authentication), not the PIN. |  |  | pending |
| ATT-07 | Manager/owner sets each staff member's weekly schedule: expected arrival, expected departure, grace minutes, off days, optionally different per weekday. |  |  | pending |
| ATT-08 | Late = first check-in of the work date after expected arrival + grace (minutes shown). Absent = no check-in on a non-off, non-leave past day. Overtime = check-out after expected departure. Leave recorded by manager/owner. | 1 | AttendanceMathTests, AttendanceSqlParityTests | Report mirror complete incl. sparse schedules |
| ATT-09 | Missing check-out is flagged; manager adds a `manual` row with a mandatory note; nothing is edited. | 1 | AttendanceMathTests, AttendanceSqlParityTests | Pure flag/note + SQL pairing complete; manual UI slice 9 |
| ATT-10 | Every punch stores date+time, PC, method, who. |  |  | pending |
| ATT-11 | Attendance NEVER changes payroll or salary math. It only stores late/absent/overtime data; the owner decides pay himself. | 1 | AttendanceMathTests (no payroll fields) | No attendance-pay coupling built |
| ATT-12 | Local (offline) attendance math must give the same result as `rpt_attendance` on the same data (golden tests). | 1 | AttendanceMathTests, AttendanceSqlParityTests | Golden + live SQL parity complete |
| REP-01 | Sales summary daily/weekly/monthly (`rpt_sales_summary`). |  |  | pending |
| REP-02 | Bills list filtered by customer, time frame, helper, service, branch; sort date asc/desc and total high→low / low→high (`rpt_bills`), including highest/lowest checkouts. |  |  | pending |
| REP-03 | Most common / most famous services by count or revenue (`rpt_service_popularity`); services list sortable by date of service. |  |  | pending |
| REP-04 | Staff performance, commission earned/paid (`rpt_staff_performance`, `rpt_commission`). |  |  | pending |
| REP-05 | Discount report per staff (`rpt_discounts`). |  |  | pending |
| REP-06 | Customer retention and new vs returning (`rpt_customer_retention`, `rpt_retention_summary`). |  |  | pending |
| REP-07 | Profit = income statement (`rpt_income_statement`), balance sheet, cash flow, trial balance. |  |  | pending |
| REP-08 | Attendance report: late/absent/leave/overtime per helper per period (`rpt_attendance`, manager+owner). | 1 | AttendanceSqlParityTests | SQL/local arithmetic complete; screens/permissions matrix later |
| REP-09 | Revenue by payment method, expenses by category, busiest hours, receivable/payable summary, till history with variance, audit trail (queries K16–K20, F8 in `/sql/04`). |  |  | pending |
| REP-10 | Reports are online-only; offline shows a clear "needs internet" state, never stale numbers. |  |  | pending |
| REP-11 | Reports hidden (not just disabled) for non-owners; RLS returns zero rows anyway. |  |  | pending |
| LIC-01 | Activation: vendor creates a one-time code (72 h) → app sends code + device name + machine fingerprint hash to `activate` → receives salon URL, anon key, branding, features, signed license token, device id. |  |  | pending |
| LIC-02 | Token: Ed25519-signed, contains salon, device, plan, features, `display_name`, `paid_until`, `read_only_after`, `lock_after`, `suspended`, `issued_at`, `valid_until`, `kid`. Public key embedded in the apps; private key only as an Edge Function secret. | 1 | LicenseStateMachineTests (NSec) | Cryptographic verification + field validation complete; issuer EF slice 4 |
| LIC-03 | States: active → due_soon (7 days before) → grace (banner, `grace_days`) → read_only (reports/view only, no new bills) → locked. Computed locally from the token's absolute dates, so offline works. `suspended` = locked now. | 1 | LicenseStateMachineTests | Pure state machine complete; UI/banners slice 5 |
| LIC-04 | The server enforces too (`can_write()` / `can_read()` inside RLS and `app_state` self-locking by date); a cracked client still cannot sync writes. |  |  | pending |
| LIC-05 | Never lock mid-checkout: an open bill may be finished and queued; the state change takes effect at the next idle moment. | 1 | LicenseStateMachineTests | Checkout-only deferral + new-write lock complete; idle orchestration slice 5 |
| LIC-06 | Clock rollback protection (D2). Heartbeat at startup and every ≤ 4 h while online. | 1 | LicenseStateMachineTests, SyncFaultInjectionTests | Clock/drift policy complete; 3.6b adds real Date-header ±2 h drift, rollback checkout blocking and sync recovery; DPAPI/heartbeat invocation slice 5 |
| LIC-07 | Remote branding: `display_name`, `logo_url` shown in title bar, login, receipts header fallback, mobile. |  |  | pending |
| LIC-08 | Feature flags (plan + per-salon override): fingerprint, barcode, cash_drawer, thermal_printer, inventory, multi_branch. Gate UI by flag; per-PC hardware choices are local settings. |  |  | pending |
| LIC-09 | Announcements and update notices delivered in the heartbeat; update channels stable/beta, rollout %, `min_required`. |  |  | pending |
| LIC-10 | Device limit per plan; revoke a PC instantly from the portal. |  |  | pending |
| SYN-01 | Local SQLite is written first; every business write and its outbox row commit in ONE transaction. | 2, 3 | OutboxTests, OutboxPushWorkerTests, SyncFaultInjectionTests | BEGIN IMMEDIATE commit/rollback + actor-session push payload scope and safe rendering verified; 3.6a/b prove rollback and same-file restart after injected failure and a REAL external kill between business staging and outbox staging; retry/pull/UI scoped separately |
| SYN-02 | Client-generated UUIDv7 ids; server-side idempotency; no duplicates after any crash/retry. | 2, 3 | EntityRoundTripTests, OutboxTests, OutboxPushWorkerHarnessTests, IdRemapTests, PatchUpdateHarnessTests, SyncUpdateTests, SyncFaultInjectionTests | UUIDv7 + real PostgREST ignore-duplicates + after-send restart/repush + business-key remap idempotence verified; 3.5 adds idempotent PATCH updates; 3.6a/b add duplicate sends, real external-kill/network/two-PC drains and one-effect ledger/FK/mirror invariants |
| SYN-03 | Crash-safe: after kill/reboot all unsent rows are sent on startup. | 2, 3 | OutboxTests, OutboxPushWorkerTests, OutboxPushWorkerHarnessTests, SyncFaultInjectionTests | inflight→pending preserves attempts/backoff; 3.6a simulates eight boundaries and 3.6b kills a real external worker before/mid/after send, mid-pull and mid-local-write, then reopens the same SQLCipher file and drains exactly once |
| SYN-04 | Ordered: parents before children (bills → items/payments/shares; purchases → items; till session → dependent records; device registered before its records). | 3 | OutboxPushWorkerTests, OutboxPushWorkerHarnessTests, PullWorkerTests, IdRemapTests, SyncUpdateTests, PatchUpdateHarnessTests, SyncFaultInjectionTests | Generic depends_on + real bills→items/payments order and 50-row same-actor batches verified; explicit 29-table model-FK parent-first pull order; remapped dependants resume; updates PATCH after dependencies; 3.6b both-order two-PC drains plus reversed-order/removed-guard mutation failed 22/23 before exact restore |
| SYN-05 | Failure classes and retry policy (D4); validation errors go to a visible dead-letter list; a bad row never blocks the queue. | 3 | OutboxFailureTests, OutboxPushWorkerHarnessTests, DeadLetterTests, SyncFaultInjectionTests | 3.3r/3.5 classes and PATCH policy green; 3.6b adds seeded before/after-send network loss + two-hour restart/reconnect, real app_state license pause/resume mid-queue, and a real refused-endpoint salon outage/recovery, all with retained data and shared final invariants. Bounded-backlog residual owner slice 14; visible UI later |
| SYN-06 | Pull master and transaction data incrementally (D4 cursors) so a new PC rebuilds from the server. | 1,2,3 | EntityRoundTripTests, LocalDataSchemaTests, PullWorkerTests, PullWorkerHarnessTests, SyncFaultInjectionTests | Explicit acyclic parent-first order and real empty-PC rebuild verified; 3.6a/b add simulated and REAL external mid-page kills with same-file restart, cursor/page atomicity and shared invariants. RC-2 cursor re-fetch cost remains LOW/backlog slice 14 |
| SYN-07 | Clock drift measured and warned; `device_sync_status` updated. | 1, 3 | LicenseStateMachineTests, SyncUpdateTests, PatchUpdateHarnessTests, SyncFaultInjectionTests | Drift = server Date − local with half-RTT correction, counts-only status upsert proven; 3.6b measures the real HTTP Date with local clocks ±2 h, feeds D2 warning/ack and rollback checkout rules, and drains sync. Banner/ack UI and heartbeat scheduling remain slice 5 |
| SYN-08 | Multiple PCs per branch; no number collisions; sessions assigned by timestamp. | 1,3 | DeviceAndBillNumberTests, LocalMirrorParityTests, PullWorkerTests, PullWorkerHarnessTests, SyncFaultInjectionTests | Per-prefix counters + `[opened_at, closed_at)` parity + real empty-PC rebuild proven; 3.6b syncs two offline DBs in BOTH orders with P1/P2 bill numbers, one canonical customer, journal till-session assignment and correct credit dues |
| SYN-09 | Two PCs creating the same customer/product offline reconcile by phone/barcode (D4 id-remap). | 3 | IdRemapTests, OutboxPushWorkerHarnessTests, SyncFaultInjectionTests | Customer-phone/product-barcode/category-name lookup + atomic FK/outbox remap; 3.6a kills between remap steps; 3.6b proves the same phone converges to one customer in BOTH two-PC push orders with canonical local/server references and balanced dues/ledger |
| SYN-10 | Append-only money; no code path updates or deletes a money row. | 3 | OutboxPushWorkerTests, SyncUpdateTests | Exact /sql/02 replicated revoked-UPDATE set guarded at outbox creation and before worker HTTP; update/delete rejected for insert-only money rows; 3.5 restricts the only money updates to the server-allowed shapes (bills void-with-reason, till close/approve/note) and strips every other key before any PATCH |
| BAK-01 | Nightly (and on demand) encrypted snapshot of the local DB uploaded to the owner's own Google Drive (OAuth, `drive.file`), also a local copy (keep 7). Logged in `backup_log`. |  |  | pending |
| BAK-02 | Encryption key comes from an owner-chosen recovery passphrase, NOT DPAPI (D10). Lost passphrase = unrecoverable backups; the UI says so. |  |  | pending |
| BAK-03 | Restore flow (Drive or file) + restore test E6. Retention: keep 14 daily on Drive. |  |  | pending |
| MOB-01 | Owner/manager login, branch switcher (all branches for owner). |  |  | pending |
| MOB-02 | Owner: dashboard + all owner reports (read-only, via `rpt_*`). Manager: till approval, attendance view, dues, staff list without pay/CNIC. |  |  | pending |
| MOB-03 | Till approval (manager/owner), late-record and variance alerts (in-app). |  |  | pending |
| MOB-04 | Dues list with `wa.me` reminder buttons. |  |  | pending |
| MOB-05 | Activation by code like the desktop (platform android/ios), license/branding, read-only/locked respected. |  |  | pending |
| MOB-06 | Online-only; shows last loaded data with an offline badge. True push notifications need a sender per salon project; do NOT build them now (OPEN_QUESTIONS: later, via FCM); in-app alerts on open and refresh instead. |  |  | pending |
| ADM-01 | Login with Supabase Auth + mandatory TOTP; roles super_admin / billing / support exactly as `is_admin()`. |  |  | pending |
| ADM-02 | Salon dashboard: state, days left, version, DB size, errors 24 h, pending sync, last backup, last seen, clock drift (counts only). |  |  | pending |
| ADM-03 | Onboarding wizard (≤ 10 steps): create salon, store project URL/anon key/service key/DB password (ENCRYPTED server-side before insert), run the built salon SQL via direct connection (hash-checked), create owner in Auth, `bootstrap_owner`, set `app_state`, create license, issue first activation code. |  |  | pending |
| ADM-04 | Plans and features: fees, max devices/branches, feature flags per plan and per-salon override; `fingerprint_enabled` kept in step with the flag. |  |  | pending |
| ADM-05 | Payments: record manual payment (bank/jazzcash/easypaisa/cash), extend license, history, printable invoice, monthly income report. |  |  | pending |
| ADM-06 | Block/unblock instantly with reason; extra grace days; terminate. Every license change immediately syncs the salon's `app_state` (D12). |  |  | pending |
| ADM-07 | Reminders: salons due in 7/3/1 days, due today, late; `wa.me` + `mailto:` links; "mark sent" writes `reminders_log`. |  |  | pending |
| ADM-08 | Activation codes (show plain code once) and devices (list, revoke/unrevoke, version, drift, pending). |  |  | pending |
| ADM-09 | Health and errors; alerts: DB > 400 MB, backup older than 2 days, device unseen 3 days, old version, drift > 2 min; error log purge at 60 days. |  |  | pending |
| ADM-10 | Releases: publish per platform/channel, `min_required`, rollout %, `sha256` + Ed25519 `signature`, withdraw. |  |  | pending |
| ADM-11 | Templates: service categories/services/packages master lists, push to a salon (add-missing by default), `template_pushes` log. The vendor adds lists; the vendor cannot see the salon's own services. |  |  | pending |
| ADM-12 | Announcements to all or one salon with start/end. |  |  | pending |
| ADM-13 | Support grants: the owner clicks "Allow support" in the app (`support-grant`) for 24 h; the portal diagnostics whitelist (1.4 g) works only inside a grant; all logged. |  |  | pending |
| ADM-14 | Admin users, admin audit log viewer. |  |  | pending |
| ADM-15 | Maintenance job (D12): keep-alive for every salon AND the central project, `app_state` re-sync, DB size, secrets never logged. |  |  | pending |
| ADM-16 | Salon secrets: encrypted storage, rotate, "test connection". |  |  | pending |
| ADM-17 | Terminate/exit flow and runbook: lock apps, owner exports own data, project ownership transfer steps. |  |  | pending |
| ADM-18 | The portal never displays salon cash, sales, customers, inventory or services (static test, 1.4). |  |  | pending |
| SEC-01 | No secret in any client, repo, log or build artefact (`tools/scan_secrets.sh`, gitleaks-style, also scans compiled output). |  |  | pending |
| SEC-02 | Cross-salon isolation holds because projects are separate; additionally automated tests prove each role's allow/deny matrix (1.5) against real RLS. |  |  | pending |
| SEC-03 | Local DB encrypted (SQLCipher); key protected by Windows DPAPI; tokens/refresh tokens protected with DPAPI. | 2 | LocalDatabaseTests, EntityRoundTripTests, RemainingEntityTests | SQLCipher + DPAPI key + all 29 entity round-trips + missing-key restore/first-run generation rules (F40); token storage later |
| SEC-04 | Login throttling: PIN 5 wrong tries → 5 min lock (server rule and local rule); Supabase Auth rate limits relied on and tested. |  |  | pending |
| SEC-05 | Inputs validated (phone, CNIC, money, lengths); parameterized queries only; output encoded (URL-encode `wa.me` text, escape HTML in receipts/portal, neutralize CSV formula injection in exports). | 1 | NormalizationTests (D8/URL only) | Phone/CNIC/wa.me complete; remaining checks screens/export slices |
| SEC-06 | CNIC masked in UI; PIN hashes never logged; no personal data in telemetry/logs. | 2 | NormalizationTests, RemainingEntityTests | Core masking + exact staff_private queue payload + safe ToString/log interpolation verified (F44); UI/telemetry consumers later |
| SEC-07 | Audit trail: SQL `audit_log` for sensitive tables; sensitive UI actions (void, manual attendance, opening adjustment, write-off, PIN reset, elevation) are always attributable to a named actor. |  |  | pending |
| SEC-08 | Update packages verified by `sha256` + Ed25519 signature before install. |  |  | pending |
| SEC-09 | Activation brute-force limit: ≤ 10 failed attempts/hour per IP hash (counted via `error_logs`), codes are single-use and expire. |  |  | pending |
| SEC-10 | 2FA (TOTP) for the vendor; optional for salon owner on mobile/desktop. |  |  | pending |
| UXX-01 | PKR display with thousands grouping in the customary Pakistani lakh/crore style (12,34,567), 0 decimals when whole, 2 when not; one `MoneyFormatter`; never floating point. |  |  | pending |
| UXX-02 | Dates/times shown in Asia/Karachi 12-hour clock with date; stored UTC. |  |  | pending |
| UXX-03 | Every screen has loading, empty, error and offline states; destructive actions confirm; large touch targets; keyboard shortcuts at checkout; role-hidden menus. |  |  | pending |
| UXX-04 | Banners: license state, clock drift, unsynced count, update available, announcements. |  |  | pending |
