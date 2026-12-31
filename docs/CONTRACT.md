# CONTRACT.md
# Every salon/central table and function the apps call, role, app, REQ IDs

## Central Project (01_admin_control.sql)

### Tables
| Table | Purpose | RLS Policy | Apps | REQ IDs |
|-------|---------|------------|------|---------|
| admin_users | Portal admin accounts | super_admin write; all read | C | ADM-01 |
| plans | Subscription plans | super_admin/billing write; all read | C | ADM-04, LIC-08 |
| salons | Salon registry | super_admin write; all read | C, D (activate) | ADM-02,03, LIC-01 |
| salon_secrets | Encrypted service_role_key, db_password | super_admin only | C, D (Edge Functions) | ADM-03,16 |
| licenses | License state per salon | super_admin/billing write; all read | C, D (heartbeat) | ADM-02,06, LIC-01-10 |
| license_payments | Payment history | super_admin/billing write; all read | C | ADM-05 |
| devices | Central device registry | super_admin write; all read | C, D (activate, heartbeat) | ADM-08, LIC-01,10 |
| activation_codes | One-time activation codes | super_admin create; service_role redeem | C, D (activate) | LIC-01, ADM-08 |
| salon_health | Health snapshots (counts only) | super_admin write; all read | C, D (heartbeat) | ADM-02,09 |
| error_logs | Error logging | service_role write; super_admin read | C, D (all apps) | ADM-09 |
| reminders_log | Payment reminder log | super_admin/billing manage; all insert | C | ADM-07 |
| app_releases | App versions, rollout, signatures | super_admin write; all read | C, A, B (heartbeat) | ADM-10, LIC-09 |
| service_templates | Master service list | super_admin write; all read | C, D (templates) | ADM-11 |
| package_templates | Master package list | super_admin write; all read | C, D (templates) | ADM-11 |
| template_pushes | Push log | super_admin write; all read | C | ADM-11 |
| announcements | Global/salon announcements | super_admin write; all read | C, D (heartbeat) | ADM-12 |
| support_grants | Owner-granted support access | super_admin write; all read | C, B (support-grant) | ADM-13 |
| support_access_log | Support access audit | super_admin read; admin insert own | C | ADM-13 |
| admin_audit_log | Admin action audit | super_admin read; trigger write | C | ADM-14 |

### Functions
| Function | Purpose | Caller | REQ IDs |
|----------|---------|--------|---------|
| is_admin(allowed[]) | Check admin role | All policies | ADM-01 |
| create_activation_code(salon, hours) | Generate code | C (super_admin) | LIC-01, ADM-08 |
| prepare_activation_code(code, fingerprint) | Validate activation and return recovery device without mutation (migrations 002/004, central only; case-insensitive fingerprint match) | D (activate EF) | LIC-01, LIC-10 |
| redeem_activation_code_v2(code, device_id, name, fingerprint, platform) | Advisory-locked atomic redeem/register with 15-minute same-fingerprint recovery (migrations 002/004, central only; case-insensitive fingerprint match) | D (activate EF) | LIC-01, LIC-10 |
| reserve_activation_failure(message, since, limit) | Atomic hourly activation-failure count+insert under per-IP lock (migration 003, central only) | D (activate EF) | SEC-09 |
| license_payment_extends() | Trigger: extend paid_until | Auto | ADM-05 |
| v_license_state | License state machine view | C, D (heartbeat) | LIC-03, ADM-02 |
| has_support_grant(salon) | Check active grant | C, D (support-grant) | ADM-13 |
| create_support_grant_singleton(salon,granted_at,expires_at) | Advisory-locked exact-24h singleton grant insert (migration 001, central only) | D (support-grant) | ADM-13 |
| purge_old_error_logs(days) | Cleanup | Cron (service_role) | ADM-09 |
| audit_admin() | Trigger: admin audit log | Auto | ADM-14 |

---

## Salon Project (02_salon_template.sql)

### Tables
| Table | Purpose | RLS Policy | Apps | REQ IDs |
|-------|---------|------------|------|---------|
| branches | Salon branches | owner all; manager/helper assigned | A, B | FIN-01, BIL-07 |
| staff | Staff directory | owner all; manager helpers; helper self | A, B | STF-01,04 |
| staff_private | CNIC, PIN hash | owner/manager (helpers); owner self | A | STF-01,05, ATT-02 |
| staff_pay | Monthly salary | owner only | A | STF-03, FIN-17 |
| staff_branches | Branch assignments | owner all; manager helpers | A | STF-04 |
| staff_schedule | Weekly schedule | owner/manager write; all read | A | ATT-07,08 |
| staff_leaves | Leave records | owner/manager write; staff read own | A | ATT-08 |
| staff_fingerprint_enrolments | Reader mapping | owner/manager write; all read | A | ATT-05,06 |
| devices | PC/phone registry | owner/manager write; all read | A, B | SYN-08, BIL-11 |
| device_sync_status | Sync health | app writes; owner/manager read | A, B | SYN-07, FIN-08 |
| app_state | License, branding, features | service_role write; all read | A, B, C | LIC-03,07,08 |
| salon_settings | Owner settings | owner write; all read | A, B | BIL-12,13, UXX-01 |
| customers | Customer directory | owner/manager write; helper read | A, B | BIL-07, FIN-14,15 |
| service_categories | Service categories | owner/manager write; all read | A, B | BIL-01 |
| services | Services menu | owner/manager write; all read | A, B | BIL-01,03, STF-02 |
| packages | Packages/deals | owner/manager write; all read | A, B | BIL-03 |
| package_items | Package composition | owner/manager write | A | BIL-03 |
| suppliers | Suppliers | owner/manager read and write (02:2067-71). supplier_directory returns supplier contact details and active status for the restricted local directory. | A | FIN-12 |
| products | Retail products | owner/manager write; helper read | A, B | BIL-15,16 |
| product_costs | Cost prices | owner only. 010 records the latest linked stock unit cost on insert, ordered by created_at and id. | A | FIN-12 |
| commission_rules | Commission rates | owner only | A | STF-02,07, REP-04 |
| ledger_accounts | Chart of accounts | Manager/owner read. Owner inserts non-system 5xxx expense categories. Desktop pushes only category inserts, no ledger pull. expense_directory returns only id, code, name and active flag for custom expense choices. | A | FIN-10,18 |
| till_sessions | Till sessions | manager/owner write; all read | A, B | FIN-01,02,07,08 |
| till_session_results | Computed results | system (trigger) | A, B | FIN-05,07,08 |
| journal_entries | Double-entry journal | system (trigger) | A | FIN-18 |
| journal_lines | Journal lines | system (trigger) | A | FIN-18 |
| bills | Sales bills | all write own branch; owner all read | A, B | BIL-01..20 |
| bill_items | Bill line items | all write own branch; owner all read | A, B | BIL-01..06,16 |
| bill_payments | Bill payments | all write own branch; owner all read | A, B | BIL-08..10, FIN-14 |
| receivable_payments | Dues payments | all staff read/insert in accessible branches | A, B | FIN-14,15 |
| receivable_writeoffs | Bad debt write-off | owner insert, manager/owner branch read | A | FIN-14 |
| bill_shares | Share log (WhatsApp/email/print) | all write own branch | A, B | BIL-12,13 |
| till_entries | Owner cash in/withdrawal | manager/owner write | A | FIN-03,04 |
| expenses | Expenses/payouts | Helper reads own, inserts paid cash. Migration 006 restricts helper to own staff ID and five FIN-09 codes. Manager/owner all within branch access. | A, B | FIN-09,10,11 |
| purchases | Supplier purchases | manager/owner write | A | FIN-12 |
| purchase_items | Purchase items | manager/owner write | A | FIN-12 |
| payable_payments | Payable payments | manager/owner write | A | FIN-11,12 |
| stock_movements | Stock changes | system (trigger) + owner manual | A | FIN-12, BIL-16 |
| staff_advances | Staff advances | manager/owner write | A | FIN-16 |
| salary_payments | Salary/commission paid | owner only | A | FIN-17, STF-07 |
| attendance_logs | Attendance punches | all write; manager/owner read all | A, B | ATT-01..12 |
| audit_log | Sensitive action audit | system (trigger) | A | SEC-07 |
| backup_log | Backup history | all write; owner/manager read | A | BAK-01 |

### Functions
| Function | Purpose | Caller | REQ IDs |
|----------|---------|--------|---------|
| my_staff_id() | Current staff UUID | RLS, triggers | All |
| app_role() | Current role | RLS | All |
| is_staff() | Is logged in staff | RLS | All |
| is_mgr() | Is owner/manager | RLS | STF, FIN, REP |
| is_owner() | Is owner | RLS | Owner-only |
| can_access_branch(b) | Branch access check | RLS | All |
| can_read() | License read check | RLS | All |
| can_write() | License write check | RLS | All |
| guard_attendance_mode() | Trigger: fingerprint_enabled | Auto | ATT-01 |
| guard_staff() | Trigger: auth_user_id protection | Auto | STF-06 |
| guard_customers() | Trigger: credit rules owner-only | Auto | BIL-07, FIN-14 |
| commission_rate(staff, service, at) | Get commission rate | Trigger (bill_items) | STF-02 |
| method_account(method) | Map payment -> ledger | Trigger | FIN-18 |
| session_for(branch, at) | Find till session | Trigger | FIN-05,08 |
| post_entry(...) | Write journal entry | Trigger | FIN-18 |
| reconcile_till_session(session, late) | Recalc expected/variance | Trigger, manual | FIN-05,08 |
| bootstrap_owner(auth_uid, cnic, name, branch) | Initial setup | Manual (owner) | ADM-03 |
| set_staff_pin(cnic, pin) | Set helper PIN | Manager/Owner | STF-05 |
| rpt_sales_summary(...) | Sales report | Owner | REP-01 |
| rpt_bills(...) | Bills list | Owner | REP-02 |
| rpt_service_popularity(...) | Service popularity | Owner | REP-03 |
| rpt_staff_performance(...) | Staff performance | Owner | REP-04 |
| rpt_commission(...) | Commission report | Owner | REP-04 |
| rpt_discounts(...) | Discount report | Owner | REP-05 |
| rpt_customer_retention() | Retention | Owner | REP-06 |
| rpt_retention_summary(...) | Retention summary | Owner | REP-06 |
| rpt_income_statement(...) | P&L | Owner | REP-07 |
| rpt_balance_sheet() | Balance sheet | Owner | REP-07 |
| rpt_cash_flow(...) | Cash flow | Owner | REP-07 |
| rpt_trial_balance() | Trial balance | Owner | REP-07 |
| rpt_attendance(...) | Attendance report | Owner/Manager | REP-08 |

---

## Edge Functions (Central)

| Function | Purpose | Auth | Caller | REQ IDs |
|----------|---------|------|--------|---------|
| activate | Redeem code, return salon config + token | service_role | A, B | LIC-01 |
| heartbeat | Refresh token, return state, releases, announcements | service_role | A, B | LIC-06,09 |
| templates | Return vendor master lists | service_role | A, B | ADM-11 |
| create-staff-login | Create Supabase Auth user for staff | service_role | A | STF-06 |
| support-grant | Create 24h support grant | service_role | A | ADM-13 |

---

## Admin Portal (Next.js Server Module: salonAdmin.ts)

### Allowlist (ONLY these operations)
| Operation | Tables | Condition | REQ IDs |
|-----------|--------|-----------|---------|
| Update app_state | app_state | License dates, lock flags, branding, features, fingerprint_enabled | ADM-02,03,06, LIC-07,08 |
| Create staff login | auth.users (via EF) | Owner bootstrap, create-staff-login | ADM-03, STF-06 |
| Insert template data | service_categories, services, packages, package_items | source=admin; add-missing default; overwrite prices opt-in | ADM-11 |
| Keep-alive / read app_state | app_state (select 1, one row) | Health check | ADM-15 |
| DB size | pg_database_size() | Direct PG connection | ADM-02,09,15 |
| Apply migrations | (exec SQL) | Hash-checked against /sql/migrations | ADM-15 |
| Support diagnostics | device_sync_status, backup_log, row counts, ledger balanced | ONLY within active support_grant | ADM-13 |

### Forbidden
- Any business table: bills, bill_items, bill_payments, till_*, journal_*, customers, products, expenses, purchases, staff_pay, salary_payments, staff_private, etc.
- Static test: grep portal code for forbidden tables -> fail

---

## Cross-Reference: REQ ID -> SQL Elements

| REQ ID | Tables | Functions | Edge Functions | Portal |
|--------|--------|-----------|----------------|--------|
| BIL-01 | services, service_categories | - | - | - |
| BIL-02 | bills, bill_items (custom) | - | - | - |
| BIL-03 | packages, package_items, bills, bill_items | - | - | - |
| BIL-04 | bills, bill_items (discount_*) | - | - | - |
| BIL-05 | bills, bill_items (discount_*) | - | - | REP-05 |
| BIL-06 | bill_items (staff_id) | - | - | - |
| BIL-07 | customers, bills | guard_customers() | - | - |
| BIL-08 | bill_payments | - | - | - |
| BIL-09 | customers, bills, bill_payments | - | - | - |
| BIL-10 | bills, bill_payments | - | - | - |
| BIL-11 | bills, devices | - | - | - |
| BIL-12 | bill_shares, salon_settings | - | - | - |
| BIL-13 | bill_shares, salon_settings | - | - | - |
| BIL-14 | bill_payments, audit_log | - | - | - |
| BIL-15 | products, bill_items | - | - | - |
| BIL-16 | products, bill_items, stock_movements | trigger | - | - |
| BIL-17 | bills, receivable_payments, receivable_writeoffs, audit_log, bill_void_audit (local only) | check_bill_void (trigger only, salon migration 005) | - | - |
| BIL-18 | salon_settings, bills | - | - | - |
| BIL-19 | all (created_at, device_id, created_by) | - | - | - |
| BIL-20 | bills, bill_shares | - | - | - |
| FIN-01 | till_sessions | session_for() | - | - |
| FIN-02 | till_sessions, journal_entries | reconcile_till_session() | - | - |
| FIN-03 | till_entries | - | - | - |
| FIN-04 | till_entries | - | - | - |
| FIN-05 | till_sessions, till_session_results | reconcile_till_session() | - | - |
| FIN-06 | till_sessions, till_entries (denominations) | - | - | - |
| FIN-07 | till_sessions | - | - | - |
| FIN-08 | device_sync_status, till_sessions | reconcile_till_session(late=true) | - | - |
| FIN-09 | expenses | - | - | - |
| FIN-10 | expenses, ledger_accounts | - | - | - |
| FIN-11 | expenses, payable_payments | - | - | - |
| FIN-12 | suppliers, purchases, purchase_items, payable_payments | - | - | - |
| FIN-13 | purchase_items (category=equipment) | - | - | - |
| FIN-14 | customers, bills, bill_payments, receivable_payments, receivable_writeoffs | - | - | - |
| FIN-15 | customers, bills, journal_entries (1100) | - | - | - |
| FIN-16 | staff_advances, journal_entries (1300), salary_payments | - | - | - |
| FIN-17 | salary_payments | - | - | - |
| FIN-18 | journal_entries, journal_lines, ledger_accounts | rpt_* | - | - |
| FIN-19 | bill_payments | - | - | - |
| FIN-20 | (export) | - | - | - |
| STF-01 | staff, staff_private, customers | - | - | - |
| STF-02 | commission_rules | commission_rate() | - | - |
| STF-03 | staff_pay | - | - | - |
| STF-04 | staff | - | - | - |
| STF-05 | staff_private | set_staff_pin() | - | - |
| STF-06 | auth.users | create-staff-login EF | - | - |
| STF-07 | salary_payments, commission_rules | - | - | - |
| ATT-01 | salon_settings, app_state | guard_attendance_mode() | - | - |
| ATT-02 | staff_private, attendance_logs | - | - | - |
| ATT-03 | attendance_logs | - | - | - |
| ATT-04 | salon_settings, attendance_logs | - | - | - |
| ATT-05 | staff_fingerprint_enrolments, attendance_logs | - | - | - |
| ATT-06 | staff_fingerprint_enrolments, staff_private | - | - | - |
| ATT-07 | staff_schedule | - | - | - |
| ATT-08 | staff_schedule, staff_leaves, attendance_logs | - | - | - |
| ATT-09 | attendance_logs | - | - | - |
| ATT-10 | attendance_logs | - | - | - |
| ATT-11 | attendance_logs, salary_payments | - | - | - |
| ATT-12 | attendance_logs | rpt_attendance() | - | - |
| REP-01 | journal_entries, journal_lines | rpt_sales_summary() | - | - |
| REP-02 | bills, bill_items | rpt_bills() | - | - |
| REP-03 | bills, bill_items, services | rpt_service_popularity() | - | - |
| REP-04 | salary_payments, commission_rules, bill_items | rpt_staff_performance(), rpt_commission() | - | - |
| REP-05 | bills, bill_items | rpt_discounts() | - | - |
| REP-06 | bills, customers | rpt_customer_retention() | - | - |
| REP-07 | journal_entries, journal_lines, ledger_accounts | rpt_income_statement(), rpt_balance_sheet(), rpt_cash_flow(), rpt_trial_balance() | - | - |
| REP-08 | attendance_logs, staff_schedule, staff_leaves | rpt_attendance() | - | - |
| REP-09 | journal_entries, journal_lines, bill_payments, expenses | - | - | - |
| REP-10 | (all reports) | - | - | - |
| REP-11 | (RLS) | - | - | - |
| LIC-01 | activation_codes, devices, licenses, salons | redeem_activation_code() | activate EF | - |
| LIC-02 | licenses, devices | - | activate, heartbeat EF | - |
| LIC-03 | licenses, app_state | v_license_state | heartbeat EF | - |
| LIC-04 | licenses, app_state | can_read(), can_write() | heartbeat EF | ADM-06 |
| LIC-05 | (client logic) | - | - | - |
| LIC-06 | devices, app_state | - | heartbeat EF | - |
| LIC-07 | salons, app_state | - | heartbeat EF | - |
| LIC-08 | plans, licenses, app_state | - | heartbeat EF | - |
| LIC-09 | app_releases, announcements | - | heartbeat EF | - |
| LIC-10 | licenses, devices | - | activate EF | - |
| SYN-01 | (outbox in local SQLite) | - | - | - |
| SYN-02 | (UUIDv7 client-gen) | - | - | - |
| SYN-03 | (outbox retry) | - | - | - |
| SYN-04 | (push ordering) | - | - | - |
| SYN-05 | (failure classes) | - | - | - |
| SYN-06 | (pull cursors) | - | - | - |
| SYN-07 | device_sync_status | - | heartbeat EF | - |
| SYN-08 | devices, bills, till_sessions | - | - | - |
| SYN-09 | customers, products | - | - | - |
| SYN-10 | (append-only) | - | - | - |
| BAK-01 | backup_log, (local SQLite) | - | - | - |
| BAK-02 | (encryption) | - | - | - |
| BAK-03 | (restore) | - | - | - |
| MOB-01 | app_state, devices | - | activate EF | - |
| MOB-02 | (reports via rpt_*) | - | - | - |
| MOB-03 | till_sessions, device_sync_status | - | heartbeat EF | - |
| MOB-04 | receivable_payments | - | - | - |
| MOB-05 | app_state, devices | - | activate EF | - |
| MOB-06 | (online-only) | - | heartbeat EF | - |
| ADM-01 | admin_users | is_admin() | - | - |
| ADM-02 | salons, licenses, salon_health, devices | v_license_state | - | - |
| ADM-03 | salons, salon_secrets, licenses, app_state, staff | bootstrap_owner() | create-staff-login EF | - |
| ADM-04 | plans, licenses | - | - | - |
| ADM-05 | license_payments | license_payment_extends() | - | - |
| ADM-06 | licenses, app_state | - | - | - |
| ADM-07 | reminders_log, salons | - | - | - |
| ADM-08 | activation_codes, devices | create_activation_code() | - | - |
| ADM-09 | salon_health, error_logs | purge_old_error_logs() | - | - |
| ADM-10 | app_releases | - | - | - |
| ADM-11 | service_templates, package_templates, services, packages | - | templates EF | - |
| ADM-12 | announcements | - | heartbeat EF | - |
| ADM-13 | support_grants, support_access_log | has_support_grant() | support-grant EF | - |
| ADM-14 | admin_users, admin_audit_log | audit_admin() | - | - |
| ADM-15 | salon_health, app_state, salon_secrets | - | - | - |
| ADM-16 | salon_secrets | - | - | - |
| ADM-17 | (export, terminate) | - | - | - |
| ADM-18 | (static test) | - | - | - |
| SEC-01 | (scan) | - | - | - |
| SEC-02 | (RLS tests) | - | - | - |
| SEC-03 | (SQLCipher, DPAPI) | - | - | - |
| SEC-04 | staff_private, auth | - | - | - |
| SEC-05 | (validation) | - | - | - |
| SEC-06 | staff_private, audit_log | - | - | - |
| SEC-07 | audit_log | - | - | - |
| SEC-08 | app_releases | - | - | - |
| SEC-09 | activation_codes, error_logs | - | - | - |
| SEC-10 | auth.users (TOTP) | - | - | - |
| UXX-01 | (MoneyFormatter) | - | - | - |
| UXX-02 | (TimeZone) | - | - | - |
| UXX-03 | (UI states) | - | - | - |
| UXX-04 | app_state, devices, announcements | - | heartbeat EF | - |

### Slice 8 local review, 007–009

Migration 007 restricts payroll expense inserts and checks branch advance recovery. Migration 008 checks both payable parent types. Migration 009 guards linked settlement customer, branch and remaining amount. All are additive and pending human review.

The salon_dues projection exposes customer_id and dues from customer_dues_list(false, null). The branch-scoped dues_adjustments projection exposes id, customer_id, branch_id, bill_id, amount and synced_at. Neither includes write-off reasons or staff IDs. Local schema 15 caches both in dues_snapshot outside the outbox. A full write-off supersedes its matching adjustment by ID. The manager-only write-off pull and salary exclusion remain unchanged.
