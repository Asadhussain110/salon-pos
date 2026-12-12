# MANUAL_TESTS.md
# Hardware-dependent tests that cannot be automated

## Windows WPF Smoke Test
**Partially run by the owner on 2026-12-12, Windows 11, via `dotnet run --project desktop\Salon.App`.** Automated composition/guard coverage exists; this manual procedure does not.
- [x] Fresh launch: opens a blank MainWindow shell, no crash. PASS.
- [x] Second launch while the first window is open: only one window appears (single-instance guard). PASS.
- [x] Clean shutdown: after closing the window, `tasklist | findstr /i Salon.App` shows no process. PASS.
- [ ] Relaunch after close: to be confirmed by the owner.
- [ ] Fresh install shows the activation state and does not crash (activation screens / fresh-install activation routing not covered; unrun until slice 6.8)
- [ ] Exactly one heartbeat starts after activation (heartbeat visibility not covered; unrun until slice 6.8)

## Thermal Printer (ESC/POS)
- [ ] 80mm printer: prints receipt with header, lines, discounts, totals, payment lines, footer
- [ ] 58mm printer: same content fits narrower paper
- [ ] Cash drawer pulse: opens after cash payment
- [ ] Manual drawer open: manager/owner only, logged in audit_log

## Cash Drawer
- [ ] ESC/POS pulse triggers drawer open
- [ ] Manual open button (manager/owner) logs in audit_log

## Barcode Scanner
- [ ] Keyboard-wedge scanner: scans barcode into text box, Enter submits
- [ ] Unknown barcode: offers "create product" to manager/owner
- [ ] Manual entry: typing barcode works identically

## Fingerprint Reader (ZKTeco or compatible)
- [ ] Enrolment: manager/owner password required, stores reader_serial + reader_user_id
- [ ] Punch in/out: fingerprint matches enrolled staff, logs attendance
- [ ] Duplicate log pull: idempotent (same UUIDv5 from serial+user+timestamp)
- [ ] PIN punch disabled in fingerprint mode (attendance only, not login)

## WhatsApp Sharing
- [ ] wa.me link format correct: https://wa.me/92XXXXXXXXXX?text=URL_ENCODED
- [ ] Helper presses Send, message delivered
- [ ] Bill_shares row logged with channel=whatsapp

## Google Drive Backup
- [ ] OAuth flow: owner authorizes with own Gmail, scope drive.file
- [ ] Upload: encrypted .bak.enc file appears in Drive
- [ ] Resumable upload: works on large files / flaky network
- [ ] Download + decrypt + restore: all tables match, ledger balances
- [ ] Retention: 14 daily backups kept

## Windows Installer / Auto-Update
- [ ] Velopack installer: installs to %LOCALAPPDATA%, creates shortcuts
- [ ] Delta update: downloads only changes, applies on restart
- [ ] Unsigned installer: SmartScreen warning appears (expected)
- [ ] min_required: forces update at next idle

## Real Supabase Cloud
**Not verified (all slice-4 Deno gates run on the documented auth shim + two local Postgres/PostgREST harnesses): real GoTrue not verified.**
- [ ] Central project: auth, database, Edge Functions, storage
- [ ] Salon project: separate project, RLS works, real GoTrue
- [ ] Edge Functions: activate, heartbeat, templates, create-staff-login, support-grant deployed
- [ ] Real-time: not used but available
- [ ] Free tier limits: 500 MB DB, 2 projects/org verified

## FCM Push Notifications (Later)
- [ ] Per-salon FCM sender configured
- [ ] Mobile app receives notification on background/foreground
- [ ] In-app alert on open/refresh (current implementation)

## Not Verified
No human or live-runtime evidence exists yet for:
- Real GoTrue
- Hosted Supabase
- Edge runtime
- Hardware (all hardware sections above) - not yet run by a human
