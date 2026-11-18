# VENDOR_RUNBOOK.md
# Vendor operations runbook

## Daily Operations

### Morning Checks
- [ ] Admin portal dashboard: all salons green (active, DB < 400MB, backup < 2 days, devices seen < 3 days)
- [ ] Check reminders: send payment due notifications (7/3/1 days)
- [ ] Review error logs: any fatal errors in last 24h

### Weekly
- [ ] Run maintenance job manually if GitHub Actions failed
- [ ] Review license payments: record any bank transfers
- [ ] Check template pushes: any vendor updates to propagate?
- [ ] Review support grants: any expired/revoked?

### Monthly
- [ ] Run license payment collection (C1-C4 in 03_admin_queries.sql)
- [ ] Generate monthly income report (C8)
- [ ] Review salon health trends (DB growth, error rates)
- [ ] Plan releases: publish new versions, set rollout %

## Incident Response

### Salon Locked (Payment Failed)
1. Portal shows salon in `locked` state
2. Contact owner via WhatsApp/email (use reminder links)
3. Record payment when received (C1)
4. License auto-extends via trigger
5. Verify salon `app_state` synced (D12 maintenance job)

### Salon Database Full
1. Alert: DB > 400 MB
2. Check biggest tables (L3 in 04_salon_queries.sql)
3. Advise owner: archive old data, or upgrade plan
4. If critical: run VACUUM, check for stuck transactions

### Device Compromised/Stolen
1. Owner reports lost PC
2. Portal: Devices → Revoke (D4)
3. Device `is_revoked = true`, `revoked_at = now()`
4. Next heartbeat: device rejected, data stops syncing
5. Owner activates replacement PC (new activation code)

### Support Request
1. Owner clicks "Allow Support" in app (24h grant)
2. Portal: Support Grants → verify active
3. Diagnostics: read device_sync_status, backup_log, row counts, ledger balanced
4. All actions logged in support_access_log
5. Grant expires/revoked → access removed

### Template Push Request
1. Owner requests new service/package
2. Vendor adds to master list (H1-H3 in 03_admin_queries.sql)
3. Push to salon (H4-H5) → add-missing by default
4. Owner prices preserved (source=local not overwritten)

## Release Management

### Publishing New Version
1. Build installer (Velopack), sign (or note unsigned)
2. Compute sha256, Ed25519 signature
3. Portal: Releases → New → platform, version, channel, notes, URL, sha256, signature, rollout%
4. Start at 10% rollout, monitor errors (E4 in 03_admin_queries.sql)
5. Increase to 100% after 48h clean
6. Set `min_required=true` for critical fixes

### Rollback Bad Release
1. Portal: Releases → set `is_active=false`
2. Devices on bad version: next heartbeat gets previous version
3. Hotfix: publish new version with `min_required=true`

## Termination / Exit

### Salon Termination
1. Portal: Salons → Terminate (K1 in 03_admin_queries.sql)
2. Apps lock immediately (is_locked=true)
3. Owner can still export data (FIN-20)
4. After 30 days: vendor may delete Supabase project

### Owner Data Export
1. Owner: Settings → Export My Data
2. Generates CSV/JSON of all their data
3. Vendor cannot access this data (RLS)

## Security

### Secret Rotation
- `SALON_SECRETS_KEY` (Edge Functions): rotate annually
- `ED25519_PRIVATE_KEY` (licensing): rotate annually, update `kid`
- `ADMIN_JWT_SECRET`: rotate quarterly
- `CRON_SECRET`: rotate quarterly
- Google OAuth: rotate client secret annually

### Audit
- Admin audit log: review monthly (J3 in 03_admin_queries.sql)
- Support access log: review after each grant
- Error logs: purge at 60 days (E7)

## Contacts
- Vendor super_admin: [name, phone, email]
- Billing contact: [name, phone, email]
- Support contact: [name, phone, email]
- Emergency: [phone]
