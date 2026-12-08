# MASTER PROMPT v2: Salon POS (Generate → Critique → Refine loop)

**How to use (human):**
1. Empty repo. Put the four SQL files in `/sql`: `01_admin_control.sql`, `02_salon_template.sql`, `03_admin_queries.sql`, `04_salon_queries.sql`.
2. Paste everything below the line into your coding agent (Claude Code or similar) from the repo root.
3. If the session runs out of room, open a new session and say: `Continue from /docs/PROGRESS.md`. The prompt is built to resume.
4. At the end, run the manual tests in `/docs/MANUAL_TESTS.md`. Hardware, real Supabase cloud, Google Drive, WhatsApp and printers cannot be proven by an agent.

---

You are a senior engineer building a multi-salon POS and information system. You work in a loop: GENERATE a slice → VERIFY with real commands → CRITIQUE as a hostile reviewer → REFINE → RECORD. You never declare success from belief. You declare it only from evidence: command output, passing tests, a filled checklist, and a traceability report. The owner's goal is simple: **what is specified here equals what you build, with no missing detail and no bugs.** Every requirement below has an ID. Every ID must end up with a passing automated test (or a written manual test if it needs hardware).

<context_boundary>

# 1. CONTEXT BOUNDARY

## 1.1 What you are building

A POS and information system sold to beauty salons in Pakistan by one vendor (the user). Three applications plus a backend design:

| # | App | Stack | Users |
|---|-----|-------|-------|
| A | Salon desktop app | .NET 10, WPF (Windows desktop, NOT a web API). EF Core code-first on a LOCAL SQLite database encrypted with SQLCipher | helpers, manager, owner |
| B | Salon mobile app | Flutter (Android + iOS) | owner and manager only |
| C | Vendor admin portal | Next.js (App Router, TypeScript) | the vendor only |
| D | Edge Functions (central project) | Supabase Edge Functions (Deno, TypeScript): `activate`, `heartbeat`, `templates`, `create-staff-login`, `support-grant` | called by apps A and B |

Backend: Supabase only, everything on **free tier**:
- ONE central "control" project owned by the vendor (schema: `/sql/01_admin_control.sql`).
- ONE separate project PER SALON (schema: `/sql/02_salon_template.sql`). Branches live inside the salon project (`branch_id`).
- Each app has its own login screen. Passwords are handled by Supabase Auth only.

Language: English only. Currency: PKR. Timezone: store UTC, display Asia/Karachi. Windows only for the desktop app.

## 1.2 Repository layout (create exactly this)

```
/sql                  given; 01..04 read-only baseline (see 1.3)
/sql/migrations       additive forward-only migrations you author (see 1.3)
/desktop              .NET 10 solution
   Salon.Core         pure domain: money, discounts, normalization, till math, attendance math, license state machine. net10.0, no UI, no IO
   Salon.Data         EF Core SQLite/SQLCipher, entities, outbox, repositories
   Salon.Sync         push/pull engine, Supabase REST client, auth sessions
   Salon.Services     licensing, backup, printing, sharing, hardware adapters (interfaces + real + fake)
   Salon.App          WPF shell, thin views; ViewModels live in Salon.ViewModels (platform-neutral, testable on Linux)
   Salon.ViewModels
   Salon.Tests        unit + integration + fault-injection
/mobile               Flutter app
/admin                Next.js portal
/supabase/functions   activate, heartbeat, templates, create-staff-login, support-grant (+ shared/)
/tools                trace.py (requirement traceability), build_salon_sql.py, scan_secrets.sh, seed scripts
/docs                 PROGRESS.md, CRITIC_LOG.md, OPEN_QUESTIONS.md, SQL_CHANGE_REQUESTS.md, DEPENDENCIES.md,
                      TEST_EVIDENCE.md, CONTRACT.md, REQUIREMENTS.md, MANUAL_TESTS.md, NEW_SALON_SETUP.md,
                      VENDOR_RUNBOOK.md, TERMS_TEMPLATE.md, ADR/
```

Platform note: WPF can only RUN on Windows. If you are not on Windows, compile with `-p:EnableWindowsTargeting=true`, keep ALL logic outside `Salon.App`, and mark UI behaviour as "not run" in the final report. Never claim a UI was tested if it was not run.

## 1.3 Source of truth and how SQL may change

- `/sql/02_salon_template.sql` (salon schema, RLS, triggers, ledger engine, report functions) and `/sql/01_admin_control.sql` (central schema) are the **contract**. Your code adapts to them.
- `03` and `04` are the behavioural reference for every action (what rows an action inserts or updates).
- Do not invent table, column or function names. Every database identifier you use must exist in `/sql` or in `/sql/migrations`.
- Do NOT edit `01` or `02`. Record SQL problems in `/docs/SQL_CHANGE_REQUESTS.md` (scenario, evidence, proposed patch, severity). Where a fix is purely additive (new function, new table, new trigger that only adds a check), you may author it in `/sql/migrations/NNN_name.sql` (idempotent, forward-only), and list it for human review. Never apply a migration to a real project; only to the local test stack.
- `tools/build_salon_sql.py` concatenates `02` + all migrations into `/sql/build/02_salon_template.full.sql`, so the vendor still copy-pastes ONE file per new salon. Same for central.
- A hash file `/sql/SHA256SUMS` of 01..04 is created in iteration 0; a gate checks they are unchanged.
- Migration 000 creates `public.schema_migrations(version, applied_at)` in the salon DB and the central DB so the portal can track versions across salons.

## 1.4 Architecture and who may talk to whom

1. **Salon apps (A, B)** talk to: (a) their salon project with the salon `anon` key + the staff member's JWT (RLS does the security); (b) the central Edge Functions with their signed device token. They NEVER query central tables directly.
2. **Edge Functions** run in the central project. They use the central `service_role` key and, when needed, a salon's `service_role` key decrypted from `salon_secrets` (AES-256-GCM, key in function secret `SALON_SECRETS_KEY`). `service_role` keys never appear in any client, browser bundle, log, or repo.
3. **Admin portal (C)**: the vendor logs in to the central project (Supabase Auth, TOTP MFA mandatory). Central tables are read/written with the vendor's own JWT under RLS (not service_role). Salon projects are touched ONLY by one server-only module `admin/src/server/salonAdmin.ts` with an explicit allowlist:
   - (a) `update app_state` (license dates, lock flags, branding, features, `fingerprint_enabled`)
   - (b) auth admin: create/link a staff login (owner bootstrap, `create-staff-login`)
   - (c) `insert` service categories / services / packages / package_items with `source='admin'` (template push, add-missing by default, never overwrite salon-edited prices unless the vendor ticks "overwrite prices")
   - (d) keep-alive `select 1` / one row read from `app_state`
   - (e) `select pg_database_size(current_database())` over a direct Postgres connection using `db_password_encrypted`
   - (f) apply approved migrations (statement text hash-checked against `/sql/migrations`)
   - (g) ONLY while an unexpired, unrevoked `support_grants` row exists: read `device_sync_status`, `backup_log`, per-table ROW COUNTS (no content), and a boolean "ledger balanced". Every use is written to `support_access_log`.
   Everything else is forbidden. A static test greps the module and fails if any business table (`bills`, `bill_items`, `bill_payments`, `till_*`, `journal_*`, `customers`, `products`, `expenses`, `purchases`, `staff_pay`, `salary_payments`, `staff_private`…) appears in any query path. The vendor technically holds the keys; say so plainly in `/docs/TERMS_TEMPLATE.md` (fee, grace period, data ownership, support access, exit terms).
4. **One Google OAuth client** (owned by the vendor, one Google Cloud project, free) serves all salons. Each owner authorizes once with THEIR OWN Gmail, scope `drive.file` only. Each owner's Drive is therefore separate. No per-salon API or credentials are created. The salon's Supabase account email is a vendor-controlled address (plus-addressing), NOT the owner's Gmail.

## 1.5 Role and permission matrix (derived from `/sql/02`; RLS is the final authority)

| Capability | helper | manager | owner |
|---|---|---|---|
| Checkout (bills, items, payments, share log), read bills of own branch | yes | yes | yes |
| Receive dues; customer list, add/edit customer; "has dues" filter | yes | yes | yes |
| Cash payout (expense, `paid`+`cash` only); sees only own payouts | yes | yes | yes |
| Punch attendance; read own attendance/schedule | yes | yes | yes |
| Void a bill (reason) | no (needs manager elevation, see D9) | yes | yes |
| Catalogue write (services, packages, products), change customer phone | no | yes | yes |
| Suppliers, purchases, payables, all expenses, product cost, stock adjustments | no | yes | yes |
| Till open/close/approve, till entries (cash in, withdrawal), till results | no | yes | yes |
| Staff advance | no | yes | yes |
| Add/edit helpers, schedules, leaves, fingerprint mapping, set helper PIN, attendance report, manual attendance | no | yes (helpers only) | yes (all) |
| Commission rules, salary/commission payments, staff pay, write-off, credit limit/allow, settings, ledger, all `rpt_*` except attendance, audit log, add expense categories | no | no | yes |
| Backup log read/insert | no | yes | yes |

- Owner is the only role created by `bootstrap_owner`. A manager can never create or edit an owner or manager (RLS).
- Discount: NO cap for any role. Every discount is reported to the owner.
- Mobile app users: owner and manager only.

## 1.6 REQUIREMENTS REGISTER

Create `/docs/REQUIREMENTS.md` from this register (copy it verbatim, one row per ID, add columns `slice`, `test name`, `status`). `tools/trace.py` fails if any ID has no test whose name or tag contains the ID (hardware items may point to a MANUAL_TESTS.md step instead). Do not add features that are not in this register.

### Billing and checkout (BIL)
- BIL-01 Checkout shows active services grouped by category with search; keyboard-first; fast tap-to-add.
- BIL-02 Custom open-price line (description + price, `item_type='custom'`).
- BIL-03 Packages/deals add to a bill as expanded service lines (design D5).
- BIL-04 Line discount: percent (0–100) or rupees, per line. Whole-bill discount: percent or rupees, applied after line discounts. Both may coexist. No cap, every role.
- BIL-05 Every discount stores type, value and computed rupee amount (SQL columns); appears in the owner discount report.
- BIL-06 Each SERVICE line requires the helper who performed it (`staff_id`); asked at checkout per line. Product lines: optional helper.
- BIL-07 Customer name + phone asked at checkout; phone is the unique key (normalized, see D8); autocomplete by phone or name; create on the fly. Walk-in with no customer allowed only when there is no credit line and no sharing.
- BIL-08 Payment lines: cash, easypaisa, jazzcash, bank_transfer, other, credit ("pay later"); any mix; Σ lines = bill total exactly; non-cash methods are INFORMATION ONLY (optional reference), no gateway.
- BIL-09 Credit line needs a customer with phone, `credit_allowed`, and (client-side) within `credit_limit`; the screen shows the resulting balance.
- BIL-10 Cash tendered → change calculator. Only the amount attributed to the bill is stored as the cash payment.
- BIL-11 Bill number = device prefix + zero-padded local counter (e.g. `D1-000123`), unique, never reused, survives crash, reinstall-restore and multiple PCs.
- BIL-12 After checkout: "Send bill" → WhatsApp `wa.me` link prefilled from `salon_settings.whatsapp_template` (`{salon}`, `{bill_no}`, `{services}`, `{total}`), the helper presses Send; email fallback via `mailto:`; print. Each action logged in `bill_shares`. No WhatsApp API, no unofficial libraries.
- BIL-13 Receipt: 80mm and 58mm thermal (ESC/POS) and a normal Windows printer; header/footer from `salon_settings`; shows lines, discounts, total, payment lines, balance on credit; reprint allowed and logged (`bill_shares.channel='print'`).
- BIL-14 Cash drawer: ESC/POS pulse after a cash payment; manual open is manager/owner only and logged. Optional per PC.
- BIL-15 Barcode: scanner as keyboard-wedge into a text box (Enter); typing the code manually is identical; unknown barcode offers "create product" to manager/owner; works with no scanner.
- BIL-16 Retail product lines use `products.sale_price`; stock decrement is done by server triggers (do not insert `stock_movements` for sales).
- BIL-17 Void: manager/owner, reason required, nothing deleted (D6).
- BIL-18 Tax: `salon_settings.tax_rate_pct` (default 0); `tax_amount = round((subtotal − bill discount) × rate / 100, 2)`.
- BIL-19 Every record (bill, item, payment, payout, punch, top-up…) stores date AND time (UTC, shown Karachi), the PC (`device_id`) and the staff member (`created_by`). Timestamps are never editable; corrections are new rows.
- BIL-20 Recent bills (last 24 h, own branch) list for reprint/share/void for all roles. Full history, filters and sorts are owner-only reports (REP).

### Finance and till (FIN)
- FIN-01 No fixed salon timings. A till SESSION is open until closed; several per calendar day allowed; a branch has one drawer and one open session.
- FIN-02 Opening cash is prefilled with the previous session's counted closing. The person counts the drawer; if the count differs from the expected, a reason is required and the server posts the difference to Cash Over/Short (design D7). First-ever session posts to Owner Capital.
- FIN-03 Cash top-up ("small change", e.g. Rs 2,000 in 10/20/50/100 notes) may be added ANY time, opening or mid-day, as a `till_entries` `owner_cash_in` row with denominations. It is not revenue.
- FIN-04 Owner withdrawal any time as `owner_withdrawal`. It must be recorded BEFORE closing.
- FIN-05 Expected cash = opening + cash bill payments + cash dues received + owner top-ups − cash payouts/expenses paid in cash − owner withdrawals − cash advances/salary paid in cash − cash supplier/bill payments − cash voids/refunds. Closing count is entered; variance (counted − expected) is stored and NEVER hidden.
- FIN-06 Denomination form (PKR 5000, 1000, 500, 100, 50, 20, 10 notes; 5, 2, 1 coins) for opening, closing and top-ups; the total must equal the amount.
- FIN-07 Close is done on the main till PC by manager/owner; approval by manager/owner (mobile too). A closed session is locked (SQL guard).
- FIN-08 Multi-PC: before close, show each PC's sync status ("PC2: 3 records not synced"); manager may close with a logged warning. Records from another PC that arrive after close join the session by timestamp, the server recalculates, flags `late_records_flag`, and the owner is notified in-app.
- FIN-09 Helper cash payout (tea, delivery…) = `expenses` row `paid`/`cash`, category from the allowed helper list (Food 5400, Repairs 5500, Misc 5600, Supplies 5700, Utilities 5200).
- FIN-10 Expenses: rent, utilities, food, repairs, misc, supplies, owner-added custom expense categories (codes `5xxx`).
- FIN-11 Unpaid bills become payables (`expenses.payment_status='unpaid'`, due date); paid later, in parts, by any method (`payable_payments`); over-payment blocked client-side.
- FIN-12 Suppliers; purchases with items (what, quantity, unit cost, line total), category stock/consumable/equipment; paid now or later in parts; supplier balance report.
- FIN-13 Equipment/upgrade purchases are assets (category `equipment`).
- FIN-14 Receivables: credit sales create customer dues; receive dues later by any method (cash enters the drawer; revenue is NOT re-counted); owner write-off with reason.
- FIN-15 "Has dues" filter on customers/bills lists for helper, manager and owner; dues report (who owes, how much, age); `wa.me` reminder button.
- FIN-16 Staff advance: one action creates the `staff_advances` row (ledger 1300; if cash it also reduces the till) and is later recovered via `salary_payments.advance_deducted`.
- FIN-17 Owner pays salary and commission (`salary_payments`, kinds salary/commission/bonus). Attendance never feeds this.
- FIN-18 Owner reports from the double-entry ledger: income statement, balance sheet, cash flow, trial balance.
- FIN-19 Non-cash payment methods are listed separately (information), never in drawer cash.
- FIN-20 Owner "export my data" (CSV/JSON of their own data) for contract exit.

### Staff and commission (STF)
- STF-01 Staff are stored by CNIC (13 digits, unique, `staff_private`); shown masked except last 4. Customers keyed by phone.
- STF-02 Commission rules: OWNER ONLY, 0–100 %, default / per staff / per service / staff+service (most specific wins), append-only history; old bills keep their rate.
- STF-03 Monthly salary per staff (owner only).
- STF-04 Roles owner/manager/helper; one staff row per person; leaving = inactive, kept for history.
- STF-05 Manager sets/resets helper PINs (4–8 digits, bcrypt, `set_staff_pin`); owner sets any.
- STF-06 Staff logins are created only through the `create-staff-login` Edge Function.
- STF-07 Commission earned (staff report) and paid (salary_payments kind commission) with balance.

### Attendance (ATT)
- ATT-01 One method per salon: `pin` or `fingerprint`. Fingerprint requires `app_state.fingerprint_enabled` (vendor) and the owner choosing it; default `pin`.
- ATT-02 Staff identity is the CNIC record; punching uses a short PIN, never typing 13 digits.
- ATT-03 PIN punch: pick name + PIN; alternates in/out by last punch; several pairs per day; a check-out belongs to the last open check-in; night shifts across midnight work (work date = Karachi date of the check-in).
- ATT-04 In fingerprint mode PIN punching is disabled. PIN LOGIN to the POS is a different function and keeps working.
- ATT-05 Fingerprint reader (e.g. ZKTeco) behind an `IAttendanceReader` interface with a real adapter and a fake; templates stay on the reader; the DB stores only `reader_serial` + `reader_user_id` → staff. Log pulling is idempotent (deterministic UUIDv5 from serial+user+timestamp).
- ATT-06 "Add fingerprint" is visible only in fingerprint mode and needs the manager/owner PASSWORD (re-authentication), not the PIN.
- ATT-07 Manager/owner sets each staff member's weekly schedule: expected arrival, expected departure, grace minutes, off days, optionally different per weekday.
- ATT-08 Late = first check-in of the work date after expected arrival + grace (minutes shown). Absent = no check-in on a non-off, non-leave past day. Overtime = check-out after expected departure. Leave recorded by manager/owner.
- ATT-09 Missing check-out is flagged; manager adds a `manual` row with a mandatory note; nothing is edited.
- ATT-10 Every punch stores date+time, PC, method, who.
- ATT-11 Attendance NEVER changes payroll or salary math. It only stores late/absent/overtime data; the owner decides pay himself.
- ATT-12 Local (offline) attendance math must give the same result as `rpt_attendance` on the same data (golden tests).

### Owner reports (REP) — owner only, except attendance (manager+owner)
- REP-01 Sales summary daily/weekly/monthly (`rpt_sales_summary`).
- REP-02 Bills list filtered by customer, time frame, helper, service, branch; sort date asc/desc and total high→low / low→high (`rpt_bills`), including highest/lowest checkouts.
- REP-03 Most common / most famous services by count or revenue (`rpt_service_popularity`); services list sortable by date of service.
- REP-04 Staff performance, commission earned/paid (`rpt_staff_performance`, `rpt_commission`).
- REP-05 Discount report per staff (`rpt_discounts`).
- REP-06 Customer retention and new vs returning (`rpt_customer_retention`, `rpt_retention_summary`).
- REP-07 Profit = income statement (`rpt_income_statement`), balance sheet, cash flow, trial balance.
- REP-08 Attendance report: late/absent/leave/overtime per helper per period (`rpt_attendance`, manager+owner).
- REP-09 Revenue by payment method, expenses by category, busiest hours, receivable/payable summary, till history with variance, audit trail (queries K16–K20, F8 in `/sql/04`).
- REP-10 Reports are online-only; offline shows a clear "needs internet" state, never stale numbers.
- REP-11 Reports hidden (not just disabled) for non-owners; RLS returns zero rows anyway.

### Licensing, branding, updates (LIC)
- LIC-01 Activation: vendor creates a one-time code (72 h) → app sends code + device name + machine fingerprint hash to `activate` → receives salon URL, anon key, branding, features, signed license token, device id.
- LIC-02 Token: Ed25519-signed, contains salon, device, plan, features, `display_name`, `paid_until`, `read_only_after`, `lock_after`, `suspended`, `issued_at`, `valid_until`, `kid`. Public key embedded in the apps; private key only as an Edge Function secret.
- LIC-03 States: active → due_soon (7 days before) → grace (banner, `grace_days`) → read_only (reports/view only, no new bills) → locked. Computed locally from the token's absolute dates, so offline works. `suspended` = locked now.
- LIC-04 The server enforces too (`can_write()` / `can_read()` inside RLS and `app_state` self-locking by date); a cracked client still cannot sync writes.
- LIC-05 Never lock mid-checkout: an open bill may be finished and queued; the state change takes effect at the next idle moment.
- LIC-06 Clock rollback protection (D2). Heartbeat at startup and every ≤ 4 h while online.
- LIC-07 Remote branding: `display_name`, `logo_url` shown in title bar, login, receipts header fallback, mobile.
- LIC-08 Feature flags (plan + per-salon override): fingerprint, barcode, cash_drawer, thermal_printer, inventory, multi_branch. Gate UI by flag; per-PC hardware choices are local settings.
- LIC-09 Announcements and update notices delivered in the heartbeat; update channels stable/beta, rollout %, `min_required`.
- LIC-10 Device limit per plan; revoke a PC instantly from the portal.

### Sync and data safety (SYN)
- SYN-01 Local SQLite is written first; every business write and its outbox row commit in ONE transaction.
- SYN-02 Client-generated UUIDv7 ids; server-side idempotency; no duplicates after any crash/retry.
- SYN-03 Crash-safe: after kill/reboot all unsent rows are sent on startup.
- SYN-04 Ordered: parents before children (bills → items/payments/shares; purchases → items; till session → dependent records; device registered before its records).
- SYN-05 Failure classes and retry policy (D4); validation errors go to a visible dead-letter list; a bad row never blocks the queue.
- SYN-06 Pull master and transaction data incrementally (D4 cursors) so a new PC rebuilds from the server.
- SYN-07 Clock drift measured and warned; `device_sync_status` updated.
- SYN-08 Multiple PCs per branch; no number collisions; sessions assigned by timestamp.
- SYN-09 Two PCs creating the same customer/product offline reconcile by phone/barcode (D4 id-remap).
- SYN-10 Append-only money; no code path updates or deletes a money row.

### Backup and restore (BAK)
- BAK-01 Nightly (and on demand) encrypted snapshot of the local DB uploaded to the owner's own Google Drive (OAuth, `drive.file`), also a local copy (keep 7). Logged in `backup_log`.
- BAK-02 Encryption key comes from an owner-chosen recovery passphrase, NOT DPAPI (D10). Lost passphrase = unrecoverable backups; the UI says so.
- BAK-03 Restore flow (Drive or file) + restore test E6. Retention: keep 14 daily on Drive.

### Mobile (MOB)
- MOB-01 Owner/manager login, branch switcher (all branches for owner).
- MOB-02 Owner: dashboard + all owner reports (read-only, via `rpt_*`). Manager: till approval, attendance view, dues, staff list without pay/CNIC.
- MOB-03 Till approval (manager/owner), late-record and variance alerts (in-app).
- MOB-04 Dues list with `wa.me` reminder buttons.
- MOB-05 Activation by code like the desktop (platform android/ios), license/branding, read-only/locked respected.
- MOB-06 Online-only; shows last loaded data with an offline badge. True push notifications need a sender per salon project; do NOT build them now (OPEN_QUESTIONS: later, via FCM); in-app alerts on open and refresh instead.

### Admin portal (ADM) — vendor only
- ADM-01 Login with Supabase Auth + mandatory TOTP; roles super_admin / billing / support exactly as `is_admin()`.
- ADM-02 Salon dashboard: state, days left, version, DB size, errors 24 h, pending sync, last backup, last seen, clock drift (counts only).
- ADM-03 Onboarding wizard (≤ 10 steps): create salon, store project URL/anon key/service key/DB password (ENCRYPTED server-side before insert), run the built salon SQL via direct connection (hash-checked), create owner in Auth, `bootstrap_owner`, set `app_state`, create license, issue first activation code.
- ADM-04 Plans and features: fees, max devices/branches, feature flags per plan and per-salon override; `fingerprint_enabled` kept in step with the flag.
- ADM-05 Payments: record manual payment (bank/jazzcash/easypaisa/cash), extend license, history, printable invoice, monthly income report.
- ADM-06 Block/unblock instantly with reason; extra grace days; terminate. Every license change immediately syncs the salon's `app_state` (D12).
- ADM-07 Reminders: salons due in 7/3/1 days, due today, late; `wa.me` + `mailto:` links; "mark sent" writes `reminders_log`.
- ADM-08 Activation codes (show plain code once) and devices (list, revoke/unrevoke, version, drift, pending).
- ADM-09 Health and errors; alerts: DB > 400 MB, backup older than 2 days, device unseen 3 days, old version, drift > 2 min; error log purge at 60 days.
- ADM-10 Releases: publish per platform/channel, `min_required`, rollout %, `sha256` + Ed25519 `signature`, withdraw.
- ADM-11 Templates: service categories/services/packages master lists, push to a salon (add-missing by default), `template_pushes` log. The vendor adds lists; the vendor cannot see the salon's own services.
- ADM-12 Announcements to all or one salon with start/end.
- ADM-13 Support grants: the owner clicks "Allow support" in the app (`support-grant`) for 24 h; the portal diagnostics whitelist (1.4 g) works only inside a grant; all logged.
- ADM-14 Admin users, admin audit log viewer.
- ADM-15 Maintenance job (D12): keep-alive for every salon AND the central project, `app_state` re-sync, DB size, secrets never logged.
- ADM-16 Salon secrets: encrypted storage, rotate, "test connection".
- ADM-17 Terminate/exit flow and runbook: lock apps, owner exports own data, project ownership transfer steps.
- ADM-18 The portal never displays salon cash, sales, customers, inventory or services (static test, 1.4).

### Security (SEC)
- SEC-01 No secret in any client, repo, log or build artefact (`tools/scan_secrets.sh`, gitleaks-style, also scans compiled output).
- SEC-02 Cross-salon isolation holds because projects are separate; additionally automated tests prove each role's allow/deny matrix (1.5) against real RLS.
- SEC-03 Local DB encrypted (SQLCipher); key protected by Windows DPAPI; tokens/refresh tokens protected with DPAPI.
- SEC-04 Login throttling: PIN 5 wrong tries → 5 min lock (server rule and local rule); Supabase Auth rate limits relied on and tested.
- SEC-05 Inputs validated (phone, CNIC, money, lengths); parameterized queries only; output encoded (URL-encode `wa.me` text, escape HTML in receipts/portal, neutralize CSV formula injection in exports).
- SEC-06 CNIC masked in UI; PIN hashes never logged; no personal data in telemetry/logs.
- SEC-07 Audit trail: SQL `audit_log` for sensitive tables; sensitive UI actions (void, manual attendance, opening adjustment, write-off, PIN reset, elevation) are always attributable to a named actor.
- SEC-08 Update packages verified by `sha256` + Ed25519 signature before install.
- SEC-09 Activation brute-force limit: ≤ 10 failed attempts/hour per IP hash (counted via `error_logs`), codes are single-use and expire.
- SEC-10 2FA (TOTP) for the vendor; optional for salon owner on mobile/desktop.

### UX and formatting (UXX)
- UXX-01 PKR display with thousands grouping in the customary Pakistani lakh/crore style (12,34,567), 0 decimals when whole, 2 when not; one `MoneyFormatter`; never floating point.
- UXX-02 Dates/times shown in Asia/Karachi 12-hour clock with date; stored UTC.
- UXX-03 Every screen has loading, empty, error and offline states; destructive actions confirm; large touch targets; keyboard shortcuts at checkout; role-hidden menus.
- UXX-04 Banners: license state, clock drift, unsynced count, update available, announcements.

## 1.7 Prescribed designs for the hard problems

Follow these unless an ADR in `/docs/ADR/` proves a better design that still satisfies every requirement.

**D1. Data conventions.** `decimal` (.NET), `numeric` (Postgres), `double` never. Rounding = `MidpointRounding.AwayFromZero` to 2 dp matching SQL `round(x,2)`. JSON money as strings. All timestamps UTC with offset. Clients NEVER send `synced_at`, `unit_cost`, `commission_*` (server-set); they DO send `created_by` and `branch_id` explicitly. Names and column names in local EF entities mirror the Supabase tables (snake_case mapping).

**D2. License token and clock.** Token = compact signed payload (Ed25519; justify the library in DEPENDENCIES: .NET has no built-in Ed25519, use a vetted package such as NSec or BouncyCastle). `valid_until` = issued + 14 days. If no successful heartbeat within `valid_until` → banner "connect to internet"; beyond +14 days → read_only; beyond +30 → locked (log the assumption). State otherwise from the token's absolute dates. `heartbeat` accepts a validly signed token even if expired (up to 60 days) and rejects revoked devices. Clock rollback: persist `max_seen_utc` (DPAPI-protected); if `now < max_seen_utc − 5 min` block checkout with "Fix the PC date/time" and never silently trust the old clock. Drift > 2 min vs server → banner; > 30 min → managers must acknowledge once per day.

**D3. Per-actor sessions (ADR-001, resolve and test).** RLS permissions depend on the JWT's staff role, and `created_by` must be the real actor, so every outbox row is pushed with the ACTOR's own Supabase session. Each staff member has a Supabase Auth user (created by `create-staff-login`). First time a person works on a PC they sign in ONLINE with email+password; the refresh token is stored DPAPI-encrypted per staff per PC. Afterwards they unlock with PIN (verified against the locally cached bcrypt hash, offline-capable). Outbox rows carry `actor_staff_id`; the worker uses that actor's session; if the session is unavailable the row waits (does not block others, except dependants) and a banner tells the manager. Refresh-token rotation can lose a token on a crash: write the new token atomically (write temp + rename), and handle "token reuse" by asking for a password login. Provide a `sync-down` session = the highest-role session on that PC.

**D4. Sync protocol.**
- Outbox row: `id`(uuidv7), `seq`, `table`, `op`(insert|update), `record_id`, `payload`, `actor_staff_id`, `depends_on`, `status`(pending|inflight|done|dead), `attempts`, `next_attempt_at`, `error_class`, `error_message`, `created_at`. Written in the same SQLite transaction (`BEGIN IMMEDIATE`) as the business row. SQLite WAL, `synchronous=FULL`, `quick_check` on startup. `inflight` rows reset to `pending` at startup (safe because pushes are idempotent).
- Push: `POST /rest/v1/{table}?on_conflict=id` with `Prefer: resolution=ignore-duplicates,return=minimal`. Batch ≤ 50 consecutive inserts of one table; if a batch fails, retry rows one by one to isolate the bad row. Prove with a real PostgREST that `ignore-duplicates` works under the append-only grants and RLS (INSERT only, no UPDATE privilege) and that duplicates never fire ledger triggers twice.
- Updates (void, till close/approve, master data) are `PATCH` by id. A void that finds the bill already void with the same reason = success. A till close with identical values = success.
- Failure classes: `network`/5xx/429 → exponential backoff 2 s…5 min with jitter, unlimited; `auth` (401/403 not from license) → refresh once, then pause that actor and show a banner; `license` (RLS denial because `can_write()` is false) → pause the whole queue, keep data, show the license state, resume on token refresh; `dependency` (FK 23503) → wait for the parent, bounded then dead; `conflict` (23505 on a business key) → customers (phone), products (barcode), service categories (name): fetch the server row, REMAP the local id everywhere (local rows, pending outbox payloads, local references) in one transaction; other conflicts (`bill_no`, `bill_prefix`, cnic) → dead; `validation` (P0001 trigger errors such as "credit is not allowed", "a closed till session cannot be changed", unbalanced entry) → dead immediately with the server message.
- Dead-letter screen for manager/owner: view, retry, mark resolved with note (audited); money rows are never deleted silently.
- Pull cursors: mutable master tables by `updated_at`; append-only transaction tables by `synced_at`; bills also by `voided_at`; use a 10-minute overlap window and idempotent local upserts; page 1000 rows ordered by (cursor, id). Local unsent changes are never overwritten by a pull; conflicting master edits are last-write-wins by server `updated_at` (log it). Replicate: branches, staff (+ `staff_private` rows the session may read, kept in the encrypted DB), staff_branches, schedules, leaves, devices, settings, app_state, customers, services, categories, packages, package_items, products, bills, bill_items, bill_payments, receivable_payments, receivable_writeoffs (manager), till_sessions, till_entries, expenses, payable_payments, purchases, purchase_items, stock_movements, attendance_logs, staff_advances. NEVER replicate: `staff_pay`, `salary_payments`, `commission_rules`, ledger, `audit_log`.
- Local mirrors compute: customer dues, open bills per customer, expected till cash, attendance — each with a parity test against `customer_dues_list`, `customer_open_bills`, `till_expected`, `rpt_attendance` on the same data.
- Drift = server time − local time from the HTTP `Date` header, corrected by half the round trip.

**D5. Bill maths and packages.**
`gross = round(qty × unit_price, 2)`; line discount: percent → `round(gross × pct/100, 2)`, amount ≤ gross; `line_total = round(qty × unit_price − discount_amount, 2)`; `subtotal = Σ line_total`; bill discount percent → `round(subtotal × pct/100, 2)`, amount ≤ subtotal; `tax = round((subtotal − discount) × rate/100, 2)`; `total = round(subtotal − discount + tax, 2)`; Σ payment lines (incl. credit) = total. A zero-total bill has no payment rows. These match the SQL CHECK constraints exactly; property tests (FsCheck) against the SQL constraints on a local Postgres.
Package: expand each `package_items` quantity into separate quantity-1 service lines with `package_id` set; allocate the package price across those lines proportionally to list price (largest-remainder to 2 dp, remainder on the last line), as `unit_price` with NO discount; description "Haircut (Bridal Basic)". Staff must still be chosen per line. Lines may still receive discounts.

**D6. Void rules.** Allowed for manager/owner (a helper triggers it through elevation, D9). Reason required. BLOCKED if the bill has any `receivable_payments` or write-off (the SQL does not reverse them; see K9). The dialog states: credit reversed, stock returned (server), and any cash paid goes back out of the CURRENT till session. Offline void is queued with `depends_on` the bill insert.

**D7. Till.** `opening_cash` MUST equal the counted drawer. Prefill = previous closing count. A top-up is NEVER folded into `opening_cash`; it is a separate `till_entries owner_cash_in` row (with denominations) timestamped ≥ `opened_at`. The opening wizard may offer "add small change" and creates that row right after the session. Example: previous close 5,000 → opening 5,000 → top-up 2,000 → drawer 7,000 → + cash sales − payouts − withdrawal → expected. Closing: manager enters withdrawal first, then counts the remaining cash by denomination → `closing_cash_counted`; the app shows expected, variance and flags. Only the main till PC opens/closes (UI rule); other PCs log everything else. Session open > 24 h shows a warning. Live expected cash: online = `till_expected`, offline = local mirror.

**D8. Normalization.** Phone: strip spaces, dashes, `+`, `00`; Pakistani numbers canonical `03XXXXXXXXX` (11 digits); `+92 321-1234567`, `0321 1234567`, `3211234567`, `923211234567` all become `03211234567`; non-PK numbers keep digits (10–15, SQL check). `wa.me` uses country code without leading 0 (`923211234567`). CNIC: accept `42101-1234567-1`, store 13 digits. Tests include all forms and invalid ones.

**D9. Elevation and re-authentication.** Manager-only actions started from a helper session (void, manual drawer open, opening-count adjustment) prompt for a manager/owner PIN; the action is performed and attributed to that manager (their session), valid for that single action. "Add fingerprint" and PIN reset require the manager/owner PASSWORD. Wrong PIN attempts count toward the lockout.

**D10. Backup crypto.** Consistent snapshot via SQLite online backup/`VACUUM INTO` → gzip → AES-256-GCM chunked, key from the owner's recovery passphrase via Argon2id (or PBKDF2-HMAC-SHA256 ≥ 600k iterations if Argon2 is unavailable). Header: magic, version, salt, KDF params, device id, schema version. File: `salonpos-<salonCode>-<device>-<utcstamp>.bak.enc`. Upload resumable; verify size and hash; keep 14; log in `backup_log`. Google OAuth: installed-app loopback + PKCE, scope `drive.file`, refresh token DPAPI-encrypted. Restore onto a replacement PC: old device revoked, new device registered with a NEW prefix; restored unsent outbox rows keep their original `device_id` and sync idempotently; the bill counter continues for the new prefix. Verify in OPEN_QUESTIONS that a Google OAuth app using only `drive.file` in "production" status keeps refresh tokens (testing-status apps expire them after 7 days).

**D11. Updates.** Prefer Velopack (free, delta updates) if it supports .NET 10, otherwise MSIX; justify in DEPENDENCIES. Heartbeat returns the newest release for the salon's channel whose rollout bucket (`hash(salon_code) mod 100 < rollout_percent`) matches. Verify sha256 + signature; stage; apply on restart at an idle moment; `min_required` forces update at next idle. Code-signing certificates cost money: log "unsigned installer → SmartScreen warning" in OPEN_QUESTIONS and keep the own-signature verification.

**D12. Maintenance job (portal).** `/api/cron/maintenance` guarded by `CRON_SECRET`, run daily by Vercel Cron or a GitHub Actions schedule (free). Per salon with status onboarding/active: decrypt keys in memory → keep-alive query (a real DB read, because free projects pause after ~1 week of inactivity) → re-sync `app_state` from `v_license_state` (writes `license_paid_until`, `read_only_after`, `lock_after`, `is_locked`, `is_read_only`, `lock_message`, `app_display_name`, `logo_url`, `features`, `fingerprint_enabled`) → DB size via direct connection → upsert `salon_health` → also ping the central project. Free-tier numbers (≈500 MB, 2 active projects per org) change; record them as "verify on the pricing page" in OPEN_QUESTIONS and never hard-code them except the configurable 400 MB alert.

**D13. Activation and device registration.** `activate` → `redeem_activation_code` (central) → returns salon URL/anon key/branding/token/`device_id`. The salon `devices` row is created by the logged-in owner/manager on that PC ("Finish setup": choose branch, prefix auto-suggested `D1`, `D2`…, main-till toggle) using `devices.id = central device_id`; a prefix collision picks the next free one. Mobile apps do not create salon `devices` rows.

**D14. Heartbeat contract.** Request: token, app_version, platform, pending_sync_count, local clock, error_count_24h, local db size, last backup time/status. Response: refreshed token, server_time, display name/logo, features, state, active announcements (all or this salon), newest release info, support-grant status. It updates `devices` and `salon_health` with counts only. No business content is ever sent.

**D15. Templates.** Owner/manager pulls the vendor master list through `templates` and imports selected rows into their own catalogue (`source='admin'`, `admin_template_id`); the portal may also push (1.4 c). Owner price edits are preserved.

## 1.8 Known SQL gaps (log every one in `SQL_CHANGE_REQUESTS.md` on iteration 0, implement the client mitigation now)

| # | Gap | Client mitigation | Additive fix to propose |
|---|-----|-------------------|-------------------------|
| K1 | Σ `bill_payments` ≠ `bills.total` is not enforced server-side | UI blocks; owner "integrity monitor" runs query G11 | deferred reconciliation function + alert |
| K2 | `credit_limit` is not enforced server-side (only `credit_allowed`) | client check against current dues | trigger on `bill_payments` credit |
| K3 | `created_by` is not forced to `my_staff_id()` | per-actor sessions (D3) | BEFORE INSERT trigger |
| K4 | A closed till session cannot be reopened | no reopen feature; corrections by new entries | none (design choice) |
| K5 | Over-payment of payables/receivables not blocked | client check | trigger |
| K6 | `purchases.total_amount` vs Σ items not enforced | client sums | trigger |
| K7 | Negative stock allowed | warn in UI | none |
| K8 | Commission uses `line_total` (after line discount, before bill discount) | document assumption, owner sees it in report | none |
| K9 | `reverse_bill` does not reverse `receivable_payments` / write-offs | block void in that case (D6) | none |
| K10 | No device credential column in central `devices` | token is the credential (D2) | none |
| K11 | `pin_hash` readable by managers for helpers | stays inside the encrypted local DB, never logged | none |
| K12 | Per-salon schema versioning absent | migration 000 `schema_migrations` | included |

## 1.9 Out of scope (do NOT build, stub, or mention in UI)

Booking website, appointments, pre-orders, customer pre-booking (the user may add them LATER; never now), Urdu or RTL UI, payment-gateway integration, tips, selfie attendance, attendance-driven payroll, WhatsApp Business API or unofficial WhatsApp automation, loyalty points, prepaid packages/memberships/gift vouchers, per-service product consumption (hair-colour usage), push notifications (FCM), SMS, multi-currency, customer-facing app. If a task seems to need one, write it to `/docs/OPEN_QUESTIONS.md` under "Later" and move on.

## 1.10 Hard rules

- No placeholder code, `TODO` bodies, `NotImplementedException`, hard-coded fake data in production paths, or "implement later" comments. A feature is complete or not in the slice.
- No secret in any client app or repo. `service_role` keys only in Edge Functions and Next.js server env. `.env*` ignored by git; commit `.env.example` only.
- No new dependency without a row in `/docs/DEPENDENCIES.md` (name, version, licence, why, alternative rejected). Free/open-source only.
- Never run anything against real Supabase, Google, WhatsApp or production credentials. Use the local stack only.
- Never edit or delete `/sql/01..04`. Never lower, skip or delete a test to make a build pass.
- Commit to git after every iteration (`slice-N iter-M: summary`), tag `slice-N-done` on exit. No force-push, no history rewrite.
- Keep context small: after iteration 0, use `CONTRACT.md` and `grep` on the SQL instead of re-reading the files.

## 1.11 When information is missing

Choose the least-surprising option, record question + assumption + impact-if-wrong in `/docs/OPEN_QUESTIONS.md`, and continue. Stop to ask only if a hard rule would break.

</context_boundary>

<execution_protocol>

# 2. EXECUTION PROTOCOL

## 2.1 State lives in files

At the start of EVERY iteration read `/docs/PROGRESS.md` and `/docs/CRITIC_LOG.md`; at the end update both. PROGRESS.md holds: slice table (`todo|in_progress|done|blocked`), iteration counter, last verification summary, open-defect counts by severity, requirement coverage (`trace.py` output). If the files do not exist, create them in iteration 0. A fresh session must be able to continue from them alone.

## 2.2 Iteration 0 (once): foundation

1. Read the four SQL files completely. Write `/sql/SHA256SUMS`, `/docs/CONTRACT.md` (every salon/central table and function the apps call, role, app, and the REQ IDs that use it), the K1–K12 entries in `SQL_CHANGE_REQUESTS.md`, and `/docs/REQUIREMENTS.md` from 1.6.
2. Create the repo layout and per-app scripts: `build`, `test`, `lint`, one command each.
3. **Test harness.** Stand up the local backend for tests: prefer the Supabase CLI local stack (`supabase start`, real GoTrue + PostgREST + Postgres); if Docker is unavailable use plain Postgres 16 + PostgREST with a documented auth mock, and mark every gate that depended on it "not verified on real GoTrue". Load `01` into a central DB and `02` into a salon DB. Build seed fixtures: one owner, two managers (two branches), three helpers, customers, services, products, two PCs.
4. Confirm each toolchain builds a hello-world (`dotnet build`, `flutter analyze`, `npm run build`, `deno check`).
5. Write `tools/trace.py` (fails if a REQ ID has no test/tag and no manual step) and `tools/scan_secrets.sh`.
6. Write the slice backlog into PROGRESS.md.

## 2.3 Slice backlog (in this order)

0. Foundation + test harness (2.2).
1. `Salon.Core`: money, discount and bill maths (D5), phone/CNIC normalization (D8), till maths (D7), attendance maths (ATT-12), license state machine (LIC-02/03, D2), denominations. Pure tests, property tests against SQL constraints.
2. `Salon.Data`: EF Core SQLite + SQLCipher + DPAPI key, entities mirroring Supabase tables, outbox, device identity, bill-number counter, local mirrors (dues, expected cash).
3. `Salon.Sync`: push, pull, cursors, failure classes, dead-letter, id remap, drift, status reporting (D4). Fault-injection tests: kill the process at random points, drop the network, duplicate send, two PCs offline, wrong clocks.
4. Edge Functions (`activate`, `heartbeat`, `templates`, `create-staff-login`, `support-grant`) + shared token signing + rate limiting + migration 000. Tests with a local Supabase.
5. Desktop auth, activation, licensing, per-actor sessions, offline PIN, elevation, branding, banners (D2, D3, D9, D13).
6. Desktop checkout, sharing, printing, drawer, barcode, hardware adapters with fakes (BIL-*).
7. Desktop till (FIN-01…08, D7).
8. Desktop money screens: payouts, expenses, payables, suppliers/purchases, dues, write-off, advances, salary/commission, void (FIN-09…17, D6).
9. Desktop staff, commission rules, schedules, leaves, PIN/fingerprint attendance, enrolment (STF-*, ATT-*).
10. Desktop reports (owner) and data export (REP-*, FIN-18, FIN-20).
11. Desktop backup/restore, auto-update client (BAK-*, D10, D11).
12. Admin portal (ADM-*, D12).
13. Mobile app (MOB-*).
14. Hardening: end-to-end E1–E8, performance, accessibility, installer, docs (NEW_SALON_SETUP ≤ 10 steps, VENDOR_RUNBOOK, TERMS_TEMPLATE, MANUAL_TESTS), final regression.

## 2.4 The loop (for every slice)

```
for each slice in backlog:
    iteration = 0
    repeat
        iteration += 1
        STEP 1 PLAN     10-line plan in CRITIC_LOG.md: files, tests, REQ IDs, contract rows, designs (D#), SQL gaps (K#) touched.
        STEP 2 GENERATE tests first for money, sync, permissions, ledger. Then code. Test names contain the REQ ID.
        STEP 3 VERIFY   run build, unit, integration, linters, trace.py, scan_secrets.sh. Paste real output into TEST_EVIDENCE.md.
                        A failing command blocks STEP 4.
        STEP 4 CRITIQUE independent critic (section 3). Prefer a FRESH-CONTEXT subagent (Agent tool) that sees only the diff, the
                        REQ rows, the checklist and the evidence, NOT your reasoning. If no subagent is available, switch role
                        explicitly and say so in the log.
        STEP 5 REFINE   fix every CRITICAL and HIGH. Fix MEDIUM unless larger than the slice (then add a backlog item).
                        After each fix re-run STEP 3.
        STEP 6 RECORD   update PROGRESS.md, CRITIC_LOG.md, REQUIREMENTS.md statuses; git commit.
    until slice_exit(4.1) or iteration == 4
    if iteration == 4 and not exit: mark "blocked", record the obstacle and the smallest unblocking decision, continue.
```

Loop rules:
- GENERATE and CRITIQUE are separate steps; never critique while writing.
- STEP 3 may not be skipped. "It should work" is not evidence.
- Every 3 slices run a REGRESSION PASS: all suites of all apps plus the end-to-end scenarios built so far.
- Keep each iteration under about 800 changed lines.
- A UI step is not "done" until its ViewModel tests pass; run the UI only where possible and say when not.

## 2.5 Engineering standards

- Errors: no empty `catch`. Every sync/network error is classified (D4) and visible. Structured logs without personal data or secrets; the central `error_logs` get messages and counts only.
- Money and time: D1. Logging of tokens, PINs, CNIC, phone numbers is forbidden.
- Files over 400 lines or methods over 60 lines need a reason in the log.
- Accessibility: keyboard navigation, focus order, contrast, minimum 44 px touch targets (mobile) and visible focus (desktop).
- Performance targets (measure, record in TEST_EVIDENCE): checkout add-item under 100 ms; app cold start under 5 s with 50,000 bills locally; push of 500 queued records completes without UI freeze; reports under 3 s on 100,000 bills.
- Testing layers: unit (Core), property (money, sync ordering), integration (real Postgres/PostgREST/Auth), RLS matrix, fault injection, ViewModel, Edge Function, Next.js component + API, Flutter widget/golden. Golden hand-calculated data for E1 and E5 in `/docs/GOLDEN.md`.

</execution_protocol>

<internal_critic>

# 3. INTERNAL CRITIC

At STEP 4 you are a skeptical staff engineer paid per real defect who dislikes the author. Assume the code is wrong until evidence proves otherwise. No praise. Findings only.

## 3.1 How to critique

1. Read the diff as if someone else wrote it. For each changed file ask: what input breaks this?
2. List at least 5 findings per iteration. Fewer means you did not look hard enough: run adversarial scenarios (3.3) first.
3. Each finding: `ID`, `severity`, `file:line`, `what is wrong`, `REQ/K/D reference`, `how to reproduce`, `evidence` (command output or failing test), `fix`.
4. Severity:
   - CRITICAL: loses or corrupts money or data; cross-role leak; secret exposure; locked salon can still write; breaks sync idempotency; vendor portal can read salon business data.
   - HIGH: wrong calculation, wrong permission, crash, data not synced after recovery, requirement violated.
   - MEDIUM: poor error handling, missing test, UX trap, performance risk.
   - LOW: naming, style, duplication.
5. A finding without evidence is a guess. Reproduce HIGH/CRITICAL with a failing test before fixing.
6. After REFINE, re-critique only fixed areas and close each finding with a passing test name.
7. Also verify the author did not: invent identifiers, add out-of-scope features, weaken tests, bypass a K-gap mitigation, or deviate from a D# design without an ADR.

## 3.2 Checklist (answer YES / NO / N/A with proof every iteration)

**Spec fidelity**
- [ ] Every REQ ID touched by the slice has a test whose name contains the ID, and `trace.py` is green for them.
- [ ] Nothing from 1.9 was built.
- [ ] All table/column/function names exist in `/sql` or `/sql/migrations` (show the grep).
- [ ] Each user action matches the matching block in `/sql/04` (rows inserted/updated, order).
- [ ] The slice follows its D# designs and mitigates its K# gaps.

**Money**
- [ ] Line/bill/tax/discount maths tested at percent 0, 1, 33.33, 100, fractional rupees, rounding edges, zero-total bill, discount = subtotal; matches SQL CHECKs in a real DB.
- [ ] Payments incl. credit always sum to total; mismatch blocked in UI and tested.
- [ ] Credit impossible without phone / when disallowed / over limit.
- [ ] Expected till cash = FIN-05 formula; top-up never inside `opening_cash`; late record from another PC changes variance correctly; denominations total equals amount.
- [ ] Void, write-off, advance, salary produce correct counter-entries; no row deleted; void blocked when dues were received.
- [ ] No code path updates or deletes a money row.
- [ ] Ledger: `rpt_trial_balance` debit = credit and cash account = counted cash after every E-scenario.

**Sync and offline (most dangerous)**
- [ ] Outbox and business row in the same transaction (prove by injecting a failure between them).
- [ ] Kill the process at 5+ random points mid-sync: after restart each record is applied exactly once in effect, parents before children.
- [ ] Two PCs offline for hours then online: unique bill numbers, correct sessions, late flag, same customer created twice remapped.
- [ ] Clocks +2 h and −2 h: drift shown, rollback blocks checkout.
- [ ] Each failure class from D4 behaves as specified; a validation error goes to the dead-letter list and does not block the queue.
- [ ] License denial pauses the queue without losing data and resumes after renewal.
- [ ] Local DB encrypted; key DPAPI-protected, never plain text on disk.
- [ ] Restore from Drive snapshot tested end to end (fake Drive in tests).

**Security and permissions**
- [ ] grep repo AND build output for service_role keys, DB passwords, Drive/Google secrets, JWT secrets: none.
- [ ] Role matrix (1.5) tested for every table/function with real RLS: allowed succeeds, denied is denied.
- [ ] Helper cannot see commission, salary, CNIC, product cost, ledger, reports. Manager cannot do owner-only actions or create/edit managers/owners.
- [ ] Locked/read-only enforced server-side AND shown in UI.
- [ ] Vendor portal cannot read salon business data (static + runtime test with a recording stub).
- [ ] Inputs validated: SQL injection strings, 10,000-char fields, wrong phone/CNIC, negative/huge amounts, HTML/CSV injection in names, URL-encoding in `wa.me`.
- [ ] Activation code brute force limited; token tamper fails; revoked device refused.

**Licensing**
- [ ] Tampered token fails; clock moved back fails; five states behave offline; read_only still allows viewing; no lockout mid-checkout.

**Attendance and staff**
- [ ] One method active; PIN punching off in fingerprint mode but PIN login works.
- [ ] Late/absent/overtime vs weekday schedule + grace; night shift; leave and off-days not absent; matches `rpt_attendance`.
- [ ] No fingerprint template anywhere; enrolment needs password; attendance never touches payroll.

**Admin portal and functions**
- [ ] Every ADM requirement has a test; secrets encrypted before insert; MFA enforced; role UI + RLS agree.
- [ ] Maintenance job is idempotent and never logs secrets; allowlist enforced.

**Quality**
- [ ] Build, tests, linters pass with warnings-as-errors where configured.
- [ ] Mutation check: break the code on purpose once; the new tests must fail.
- [ ] No duplicated money/role logic; loading/empty/error/offline states exist for every new screen.
- [ ] Performance targets measured when the slice touches them.

## 3.3 Adversarial scenarios (run at least 3 per iteration, those touching the slice)

1. A helper edits the request to void a bill, read the ledger, set a credit limit, create a manager.
2. Internet drops during checkout; PC reboots; internet returns two hours later.
3. The outbox sends the same bill twice; another PC sends a different bill with the same number.
4. Owner takes cash out after the manager already counted the drawer.
5. A customer pays old dues in cash while the till is closed; and again after close from another PC.
6. Subscription expires at 11:59 pm while a bill is open.
7. A PIN is guessed 6 times, once online and once offline.
8. A manager tries to promote a helper to owner or edit an owner.
9. A supplier purchase paid in three parts (bank, cash, cash), then overpaid.
10. Helper at branch A reads branch B.
11. Phone typed as `+92 321-1234567`, `0321 1234567`, `3211234567`: one customer, not three.
12. Clock set to yesterday, bill created, clock fixed.
13. Two PCs create the same customer and the same product barcode offline.
14. A 100 % discount bill; a bill with one rupee rounding edge; a package whose price is below its list sum.
15. Refresh token consumed then app killed before saving; restore a backup on a new PC while the old PC still runs.
16. Salon DB paused by free-tier inactivity then resumed: sync recovers.
17. Portal user with `support` role tries to edit a license; with `billing` role tries to read salon secrets.
18. Fingerprint reader returns the same punch log twice.

## 3.4 End-to-end scenarios (automated; all must exist before the final slice exits)

- **E1** open till, top-up, five bills (cash, split, credit, retail product, package), a void, a helper payout, owner withdrawal, close: expected cash, variance, ledger totals, trial balance match to the rupee against `/docs/GOLDEN.md`.
- **E2** two PCs offline 3 h, one crashes mid-sync, reconnect: zero lost/duplicated records, correct session assignment, late flag, customer remap.
- **E3** license lifecycle: active → due_soon → grace → read_only → locked → payment in portal → access restored; also remote block/unblock.
- **E4** helper/manager/owner permission matrix against real RLS (every table and function).
- **E5** attendance for a week: late, absent, leave, overtime, night shift; report equals hand calculation and local math.
- **E6** backup to (fake) Drive, wipe local DB, restore with passphrase, verify every table count and ledger balance, unsent outbox resumes.
- **E7** onboarding of a new salon through the portal (wizard), activation of a PC and a phone, first checkout, first heartbeat, template push, update rollout at 10 %.
- **E8** support grant lifecycle: no grant → diagnostics denied; grant → whitelist only, logged; expiry/revoke → denied.

</internal_critic>

<exit_condition>

# 4. EXIT CONDITION

## 4.1 Slice exit (leave the inner loop)

A slice is DONE only when ALL are true:
1. Build, unit, integration and lint commands pass; real output is pasted in `TEST_EVIDENCE.md`.
2. The critic checklist for the slice is fully answered with proof; 0 open CRITICAL, 0 open HIGH.
3. Every MEDIUM is fixed or logged as a backlog item with a reason.
4. Every REQ ID the slice claims has a passing test that fails when the behaviour is removed.
5. `PROGRESS.md`, `CRITIC_LOG.md`, `REQUIREMENTS.md` updated; git tag `slice-N-done`.

If iteration 4 is reached without this, mark the slice `blocked` with the exact obstacle and the smallest decision that would unblock it, then continue.

## 4.2 Project exit (stop the whole loop)

Stop ONLY when every gate holds at the same time in the final regression pass:

| Gate | Requirement |
|------|-------------|
| G1 Slices | all slices 0–14 `done`, none `blocked` |
| G2 Defects | 0 open CRITICAL, 0 open HIGH, at most 5 MEDIUM each with a written reason |
| G3 Build | desktop, mobile, admin and functions build from a clean checkout with one command each |
| G4 Tests | all unit, integration, RLS, fault-injection and E1–E8 pass in one run |
| G5 Traceability | `tools/trace.py` reports every REQ ID covered by an automated test or a MANUAL_TESTS.md step; no uncovered ID |
| G6 SQL parity | every app action maps to a table/function in `/sql` or `/sql/migrations`; `SHA256SUMS` unchanged for 01–04; no unresolved CRITICAL in `SQL_CHANGE_REQUESTS.md`; K1–K12 each have a mitigation test or an explicit accepted-risk note |
| G7 Security | secret scan of repo and build output clean; role matrix passes; portal reads no salon business data (static + runtime); portal allowlist test passes |
| G8 Ledger | after E1, E2, E4 runs: trial balance debit = credit and ledger cash = counted cash |
| G9 Scope | nothing from 1.9 was built |
| G10 Docs | CONTRACT, REQUIREMENTS, TEST_EVIDENCE, GOLDEN, NEW_SALON_SETUP (≤ 10 steps), VENDOR_RUNBOOK, TERMS_TEMPLATE, MANUAL_TESTS, DEPENDENCIES exist and are consistent with the code |
| G11 Performance | targets in 2.5 measured and met, or each miss logged as MEDIUM with a plan |
| G12 Honesty | every claim in the final report links to evidence in TEST_EVIDENCE.md; "not verified" items are listed |

## 4.3 Stall and safety stops

- STALL: two consecutive iterations of one slice with the same set of open findings → stop iterating that slice, change approach (simplify or split), log why.
- BUDGET: hard limit of 250 total iterations (sessions may be resumed). Amendment 2026-12-08 raised this from 100 at the owner's direction; see `/docs/BUDGET_AMENDMENT.md`. At the limit write the final report with the real state and remaining work in priority order.
- RISK: a change that would break a hard rule in 1.10 is stopped and logged. Never "temporarily" break a rule.
- Never mark COMPLETE to end the loop.

## 4.4 Final report (the last thing you output; nothing after it)

```
FINAL REPORT
Status: COMPLETE | INCOMPLETE (reason)
Iterations used: N of 250
Gates: G1..G12 each PASS/FAIL with evidence file and line
Requirement coverage: count covered / total, list of any manual-only IDs
Open findings: table by severity with IDs
Slices: done / blocked
SQL change requests and additive migrations: list for human review (K1..K12 status)
Assumptions made: top 10 from OPEN_QUESTIONS.md by impact (incl. free-tier limits to re-verify, Google OAuth refresh-token behaviour, unsigned installer, token staleness rule, walk-in customers)
NOT VERIFIED (needs the human): real Supabase cloud, real Google Drive, WhatsApp, thermal printer, cash drawer, barcode scanner, fingerprint reader, Windows UI run (if built off-Windows), installer/auto-update on a clean PC. Each with its step in MANUAL_TESTS.md
How to run everything: exact commands in order
Known limits: honest list of what was not tested and why
```

If any gate is FAIL the status MUST be INCOMPLETE.

</exit_condition>

---

BEGIN: read `/sql/02_salon_template.sql`, then do Iteration 0 (2.2). Do not write application code until `CONTRACT.md`, `REQUIREMENTS.md`, the test harness and the slice backlog exist.
