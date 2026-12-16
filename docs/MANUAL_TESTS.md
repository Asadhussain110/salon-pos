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

## Checkout hardware (BIL-13, BIL-14, BIL-15 and LIC-08)

**Not verified on hardware.** Use a Windows test PC with local test data and the checkout controls wired in 6.8. Launch the app again after changing hardware choices. The PC reads its choices from %LOCALAPPDATA%\SalonPOS\checkout-hardware.json. Set WindowsQueue to the normal Windows queue name, ThermalQueue to the raw ESC/POS queue name, ThermalWidth to 58 or 80, and DrawerQueue to the ESC/POS queue that drives the drawer. Leave each unused queue unset. Use the exact Windows queue names.

1. Turn on thermal_printer and select the 80 mm printer. Save a test bill with a long item description, a line discount, a bill discount, tax and split cash/credit payments. Print it. Check the settings header and footer, wrapping, the 12-hour Karachi date/time, PKR grouping and credit balance. Confirm characters outside printable ASCII become question marks and the printer cuts after the footer. Reprint the same bill and confirm two print rows for its ID in bill_shares.
2. Select the 58 mm queue and width, relaunch, and reprint that bill. Confirm the narrower wrapping and cut. Turn off thermal_printer and verify the thermal action is disabled. Print the same sale via WindowsQueue and verify a complete Windows document, including any accented customer name, and a new print row.
3. Connect the drawer to the raw printer configured in DrawerQueue. Turn on cash_drawer. Save a cash sale and confirm one pulse after commit. Retry the same save and then save a card-only sale and confirm neither opens the drawer. Turn the flag off, then repeat with DrawerQueue unset. Each case should leave the drawer closed.
4. With the drawer configured and enabled, try the manual action under a helper, a manager and an owner. The helper should be denied. Each manager or owner request adds one drawer_opens row on this PC with the actor, device and UTC time. The row records the request even if the physical device fails. After 6.7 adds elevation, verify a helper-initiated elevation attributes the action to the manager who approved it.
5. Configure a USB scanner as a keyboard wedge with Enter as its suffix. Turn on barcode, focus the barcode field, scan a known active-product barcode and check the item, price and leading zeroes. Type the same code and press Enter. Both entries should add the same product line. Under a helper, an unknown code only shows “Product not found.” Switch to a manager or owner and confirm it offers “Create product” with the trimmed code. Turn off barcode and confirm scanning and keyboard submission cannot add an item.

## Fingerprint Reader (ZKTeco or compatible)
- [ ] Enrolment: manager/owner password required, stores reader_serial + reader_user_id
- [ ] Punch in/out: fingerprint matches enrolled staff, logs attendance
- [ ] Duplicate log pull: idempotent (same UUIDv5 from serial+user+timestamp)
- [ ] PIN punch disabled in fingerprint mode (attendance only, not login)

## Bill sharing (BIL-12)

**Desktop launchers and external delivery are unverified.** Use a recording launcher and local mock-JWT test data. Save a bill with a customer, copy the generated WhatsApp URL from the test launcher and verify the Pakistani number is in 92 format and the decoded draft expands all four configured placeholders. The production launcher opens the draft for the helper to press Send. Test email with a local mail handler and a plus-address and verify subject and body encoding. Check exactly one bill_shares row per request, with the correct channel and no destination address. Switch to a walk-in sale and verify both share actions are refused. Print remains available for walk-ins.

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
