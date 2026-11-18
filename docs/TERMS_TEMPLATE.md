# TERMS_TEMPLATE.md
# Salon POS - Terms of Service Template

## 1. Parties
**Vendor**: [Your Company Name], [Address], [Contact Email]
**Salon Owner**: [Owner Name], [Salon Name], [Address], [Contact Email/Phone]

## 2. Service Description
Vendor provides a multi-salon Point of Sale and Information System ("System") comprising:
- Desktop application (Windows) for checkout, till management, staff, reporting
- Mobile application (Android/iOS) for owner/manager dashboard and approvals
- Vendor admin portal for license management, templates, support
- Backend infrastructure on Supabase (separate project per salon)

## 3. Fees & Payment
| Plan | Monthly Fee | Max Branches | Max Devices |
|------|-------------|--------------|-------------|
| Basic | PKR [X] | 1 | 2 |
| Standard | PKR [Y] | 2 | 4 |
| Pro | PKR [Z] | 5 | 10 |

- Fees payable monthly in advance
- Payment methods: Bank transfer, JazzCash, EasyPaisa, Cash
- 7-day grace period after due date (banner only)
- Additional 7 days read-only (reports only, no new bills)
- Then locked (no access until payment)

## 4. License
- License granted per salon, per plan, for the subscription period
- License token (Ed25519-signed) contains: salon, device, plan, features, paid_until, read_only_after, lock_after
- Token verified locally (offline-capable) and server-side (RLS)
- Device limit enforced; revocable instantly from portal
- Feature flags: fingerprint, barcode, cash_drawer, thermal_printer, inventory, multi_branch

## 5. Data Ownership
- **All salon business data belongs to the Salon Owner**
- Vendor holds encryption keys for backup (Owner chooses recovery passphrase)
- Vendor technically holds Supabase project credentials (service_role keys encrypted in central DB)
- Vendor CAN access salon data ONLY with explicit Owner consent (Support Grant, 24h, logged)
- Vendor CANNOT: view cash, sales, customers, inventory, services (enforced by portal allowlist + static test)
- On termination: Owner exports own data (CSV/JSON); Vendor deletes project after 30 days

## 6. Support Access
- Owner controls access via "Allow Support" button in app (24-hour grant)
- Vendor diagnostics limited to: sync status, backup log, row counts, ledger balance
- Every access logged in `support_access_log` with admin ID, action, detail
- No business content ever transmitted

## 7. Uptime & Maintenance
- Supabase free tier: ~99.9% uptime, ~500 MB DB, 2 active projects/org
- Nightly maintenance job: keep-alive, app_state sync, DB size check
- Free projects pause after ~1 week inactivity; maintenance job prevents this
- Vendor not liable for Supabase outages

## 8. Backups
- Nightly encrypted backup to Owner Google Drive (OAuth, drive.file scope)
- Local copy kept (7 days), Drive retention (14 days)
- Encryption key from Owner recovery passphrase (Argon2id)
- **Lost passphrase = unrecoverable backups** - Owner acknowledged
- Restore tested periodically (E6)

## 9. Updates
- Velopack delta updates, signed (sha256 + Ed25519)
- Channels: stable (default), beta (opt-in)
- Rollout: percentage-based, `min_required` for critical
- Unsigned installer may show SmartScreen warning

## 10. Termination
- Either party may terminate with 30 days notice
- Vendor may terminate immediately for non-payment (locked state)
- On termination:
  1. Apps locked
  2. Owner exports data (FIN-20)
  3. 30-day grace to retrieve data
  4. Vendor deletes Supabase project
- No refunds for partial months

## 11. Liability
- System provided "as is" for beauty salon operations in Pakistan
- Vendor not liable for: data loss from lost passphrase, hardware failure, Supabase outages, tax compliance
- Owner responsible for: tax compliance, labor laws, data privacy (PDPA Pakistan)

## 12. Governing Law
- Laws of Pakistan
- Disputes: [City] Courts

## 13. Acceptance
By using the System, Owner accepts these terms.

**Vendor Signature**: _______________ Date: _______________
**Owner Signature**: _______________ Date: _______________
