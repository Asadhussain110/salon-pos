# MANUAL_TESTS.md
# Hardware-dependent tests that cannot be automated

## Windows WPF Smoke Test
**Partially run by the owner on 2026-12-12, Windows 11, via `dotnet run --project desktop\Salon.App`.** Automated composition/guard coverage exists; this manual procedure does not.
- [x] Fresh launch: opens a blank MainWindow shell, no crash. PASS.
- [x] Second launch while the first window is open: only one window appears (single-instance guard). PASS.
- [x] Clean shutdown: after closing the window, `tasklist | findstr /i Salon.App` shows no process. PASS.
- [ ] Relaunch after close: to be confirmed by the owner.
- [ ] Fresh install shows the activation state and does not crash (6.8 Windows UI Automation observed the activation window on a fresh local data directory; owner rerun pending)
- [ ] Exactly one heartbeat starts after activation (heartbeat visibility not covered; unrun until slice 6.8)

## Checkout hardware (BIL-13, BIL-14, BIL-15 and LIC-08)

**Not verified on hardware.** Use a Windows test PC with local test data and the checkout controls wired in 6.8. Use the **Recent bills** tab and select the target bill before reprinting. Launch the app again after changing hardware choices. The PC reads its choices from %LOCALAPPDATA%\SalonPOS\checkout-hardware.json. Set WindowsQueue to the normal Windows queue name, ThermalQueue to the raw ESC/POS queue name, ThermalWidth to 58 or 80, and DrawerQueue to the ESC/POS queue that drives the drawer. Leave each unused queue unset. Use the exact Windows queue names.

1. Turn on thermal_printer and select the 80 mm printer. Save a test bill with a long item description, a line discount, a bill discount, tax and split cash/credit payments. Print it. Check the settings header and footer, wrapping, the 12-hour Karachi date/time, PKR grouping and credit balance. Confirm characters outside printable ASCII become question marks and the printer cuts after the footer. Reprint the same bill and confirm two print rows for its ID in bill_shares.
2. Select the 58 mm queue and width, relaunch, and reprint that bill. Confirm the narrower wrapping and cut. Turn off thermal_printer and verify the thermal action is disabled. Print the same sale via WindowsQueue and verify a complete Windows document, including any accented customer name, and a new print row.
3. Connect the drawer to the raw printer configured in DrawerQueue. Turn on cash_drawer. Save a cash sale and confirm one pulse after commit. Retry the same save and then save a card-only sale and confirm neither opens the drawer. Turn the flag off, then repeat with DrawerQueue unset. Each case should leave the drawer closed.
4. With the drawer configured and enabled, try the manual action under a helper, a manager and an owner. The helper should be denied. Each manager or owner request adds one drawer_opens row on this PC with the actor, device and UTC time. The row records the request even if the physical device fails. As a helper, open **Recent bills**, click **Request drawer opening**, choose the manager, enter their PIN and confirm. Verify one opening attributed to that manager. Repeat with the wrong PIN and confirm there is no opening.
5. Configure a USB scanner as a keyboard wedge with Enter as its suffix. Turn on barcode, focus the barcode field, scan a known active-product barcode and check the item, price and leading zeroes. Type the same code and press Enter. Both entries should add the same product line. For an unknown barcode, use the Barcode product creation checklist below. Turn off barcode and confirm scanning and keyboard submission cannot add an item.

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

## Slice 6 desktop checkout click-through (BIL-01, BIL-20, LIC-07, LIC-08, UXX-01, UXX-02, UXX-03, UXX-04)

**Not yet run by a human.** Use an isolated Windows test profile and the local fixture stack. Use a configured test PC for steps 3–12. Seed an active branch, owner, manager, two helpers with PINs, one service, one product with a leading-zero barcode, and a test customer with credit enabled. Keep hardware queues and outbound launchers local to the test PC.

1. **Fresh install and activation.** Start with an empty test data directory. Launch Salon POS. Confirm **Activate this PC** appears. Tab through **PC name**, **Activation code** and **Activate**, checking that each focus outline is visible. Submit an invalid code and confirm a safe error. Use a valid local test activation code. Confirm the title changes to the test salon display name and the shell shows that branch and till setup is required. Check that activation does not request the branded logo URL.
2. **Finish setup.** Enter the local owner email/password and click **Sign in for setup**. Choose an active test branch, verify its suggested bill prefix, enter a PC name, tick **Main till PC**, and click **Complete setup**. Confirm the staff login screen appears. Close and relaunch with the same local directory and confirm setup is retained. On a second activated fixture PC, attempt a second main till on that branch and confirm the refusal. Clear the main-till toggle and retry.
3. **Login.** On the configured test PC, select a helper in **Staff**. Enter the PIN and click **Sign in with PIN**. Confirm checkout, then **Sign out**. Enter a wrong PIN five times and check the lockout time includes the Karachi date and AM/PM. Confirm the correct PIN is refused during lockout and works after it ends. In a fixture with a staff record and no stored session, select that staff member, enter their test email and password and click **Sign in online**. Confirm an invalid credential gives a safe error and the valid credential opens checkout.
4. **Licence and banners.** Run active, due-soon and grace fixtures. Confirm checkout is available and each applicable banner appears. Run a read-only fixture and sign in. Confirm the checkout opens with the sale form disabled. In a locked fixture confirm the licence screen. Run the rollback fixture on the isolated test PC and confirm **Fix the PC date/time**. Restore its clock and click **Refresh licence**. Use local notices to check update and announcement banners and a queued operation to check the unsynced count.
5. **Catalogue and cart.** Press **F2**, search for the seeded service and confirm filtering. Clear the search, pick its category, select the item and click **Add item**. Add a product and a package if seeded, and verify the package contents. Select the service line, set its quantity and pick a helper with **Assign helper**. Press **F5**, choose **Percent**, enter a value and click **Apply to line**. Switch to **Amount**, enter a valid bill discount and click **Apply to bill**. Check displayed totals against the fixture in grouped PKR. Search for a nonexistent item and confirm the empty message.
6. **Customer.** Press **F3**. Enter a customer name or phone, click **Find**, select the result, then **Use selected customer**. Check its name is rendered as literal text. Open **New customer**, enter an isolated test name and local fixture phone, click **Create / select customer**, then check that looking up the same phone finds one customer. Click **Walk-in** and confirm the selection clears.
7. **Payments and change.** Press **F4**. Pick **cash**, enter an amount and click **Add payment**. Add another method for a split payment. Enter cash tendered and click **Set cash tendered**. Check change in PKR. Try **F9** with a short payment, with a service missing its helper, and with credit on a walk-in bill. Each case should explain why saving is blocked. Edit the cart and confirm it clears the payment lines before saving. Re-enter valid payments, press **F9** and confirm one bill number appears. Press **F9** again and confirm that no second bill appears.
8. **Cancel and keyboard.** On an unsaved bill, press **Esc** and choose **No**. Confirm the cart remains. Repeat and choose **Yes**, confirm it clears, then add another item. Use Tab and Shift+Tab through the form and check visible focus, navigation order and touch-target size.
9. **Barcode.** With the flag and local barcode setting enabled, place the cursor in the barcode box. Scan the seeded barcode twice with an Enter-terminated scanner. Confirm two additions, leading-zero preservation and focus remaining in the box. Disable the flag or set `BarcodeEnabled` to false in local hardware settings and relaunch. Confirm the barcode box is hidden.
10. **Saved bill actions.** Save a bill with a customer and follow **Checkout hardware** and **Bill sharing** above. Confirm each configured print action opens only its configured queue. Confirm the manual **Open drawer** button is hidden for a helper and present for a manager or owner with the drawer configured. Check that disabled flags hide their controls.
11. **Recent bills and elevated void.** As the helper, open **Recent bills**, click **Load recent bills**, and find the newest same-branch bill less than 24 hours old. Check its Karachi date/time and PKR total. Reprint or share the selected bill and verify the same bill number. Confirm direct **Void bill** is hidden. Click **Request manager void**, enter a reason, choose a manager, enter a wrong PIN and click **Confirm action**. Confirm it refuses the void. Start a fresh request, repeat with the correct PIN and confirm the selected bill changes to void with one reversal and manager attribution. Select a second bill and confirm it requires a fresh PIN. Repeat with a linked dues payment and confirm the K9 refusal.
12. **Offline and reconnect.** With a valid cached licence, disconnect the isolated test PC from its local services. Sign in using the cached helper PIN, build a service cart, assign the helper, take cash, save and record the bill number. Check the unsynced banner. Close and relaunch, reconnect and wait for the pending count to clear. Confirm the server has exactly one bill and payment set for that number. Use the **Recent bills** tab to check the saved bill after relaunch.

## Barcode product creation (BIL-15, BIL-16, LIC-08, SEC-05, UXX-03, SYN-09)

**Not yet run by a human.** Use a configured Windows test PC and the local fixture stack. Use only synthetic products. Enable the barcode plan flag (or salon override) and local `BarcodeEnabled` setting.

1. Sign in as a helper. Type a code absent from the catalogue and press Enter. Confirm “Product not found, ask a manager”, no dialog, an unchanged cart, and focus in the barcode box.
2. Sign in as a manager. Type a new code with leading zeroes and press Enter. The Create product dialog should display that code and focus Name. Press Escape. Confirm focus returns to Barcode and the cart is unchanged. If using a scanner, repeat with the scanner's Enter suffix and cancel with the Cancel button.
3. Scan again. Enter a name and sale price `1.001`; confirm Save shows the fixed error and keeps the form open. Enter `125.50` and save. Confirm one cart line at PKR 125.50 and focus in Barcode. Scan again and confirm a second cart line for the same product at the existing price, with no dialog. Repeat creation with a different new code as owner.
4. To test offline sale, first sign in and stage a working session. Disconnect the test PC from the local API, create a new product, and save a cash bill using it. Confirm both actions complete locally. Reconnect and verify the product and bill item sync, with stock handled by the server.
5. To test a conflict, start two configured test PCs with the same missing barcode. While both are offline, create a product with that barcode on each. Reconnect the first PC and wait for its product to sync. Save the second PC's bill offline, reconnect it, and confirm one server product for that barcode and both local and server bill lines referencing the surviving product ID.
6. Turn off the flag, then separately turn off the PC setting. In each case confirm Barcode is hidden and the scan cannot open the form.

## Slice 6 unverified items

- Receipt printer, 58/80 mm and Windows queues — not yet run by a human. Follow Checkout hardware steps 1–2.
- Cash drawer — not yet run by a human. Follow Checkout hardware steps 3–4.
- Barcode scanner — not yet run by a human. Follow Checkout hardware step 5 and Barcode product creation.
- Configured WPF click-through, including create-product flow — not yet run by a human. Follow Slice 6 desktop checkout click-through and Barcode product creation.
- Helper PIN dialog for manager approval — not yet run by a human. Follow checkout click-through step 11 and Checkout hardware step 4.
- Real GoTrue and hosted Supabase — not yet run by a human. Follow Real Supabase Cloud under owner-controlled authorization. Local mock JWT testing does not verify these services.

## Slice 7 desktop till on Windows

**Not yet run by a human.** Use synthetic staff and products on two configured Windows test PCs in a fresh disposable local branch. Set PC1 as main till in finish setup and leave PC2 as a secondary PC. Use a service priced at Rs 500. The local automation record is in TEST_EVIDENCE.md under iteration 75.

1. On PC1 sign in as manager, select Till, and confirm No open session. Press F2. Enter amount 5000, enter two 5000 notes and click Review. Expect a mismatch error. Change to one 5000 note, confirm the running total, click Review and Confirm and save. Verify the open timestamp uses Karachi 12-hour time, and opening and expected cash both show Rs 5,000.
2. Press F3. Enter amount 2000 and 20 notes in the Rs 100 field. Click Review and Confirm and save. Verify top-ups Rs 2,000 and expected Rs 7,000. Return to Checkout and save a Rs 500 cash sale. Wait for PC1 to sync, then return to Till and click Refresh online. Expect Rs 7,500.
3. Press F4; enter 1000, click Review and Confirm and save. Wait for sync. Verify withdrawals Rs 1,000 and expected Rs 6,500. After pull, confirm PC2 hides Open and Count and close and explains the restriction. As manager and owner, verify Add owner cash (F3) and Withdraw (F4) both open on PC2. Cancel each to keep the amounts above.
4. On PC2 disconnect the test API while still signed in and save a Rs 500 cash sale. Leave it unsynced and make its pending/unknown status visible to PC1. On PC1 tick All withdrawals recorded and press F5. Verify the branch PC list lists PC2 with a pending count or unknown. Enter counted 5000 and one Rs 5,000 note. Click Review. Verify expected Rs 6,500, variance Rs -1,500 and the recorded sync-warning confirmation before clicking Confirm and save. Check the session is locked. Repeat on a separate test session using offline estimates, confirming ESTIMATE and unknown sync status.
5. Reconnect PC2, allow its earlier sale to sync and let PC1 pull. Sign in as owner on PC1 and confirm the late-record banner and closed history display expected Rs 7,000, unchanged counted Rs 5,000 and variance Rs -2,000. Relaunch and check the alert persists. On PC2 sign in as manager, select this history entry, press F6, review the expected/count/variance and confirm approval. Verify Approved after sync.
6. On PC1 start a new session, confirm the amount is prefilled with 5000, change it to 4000 and enter four Rs 1,000 notes. Review and confirm without a reason; expect refusal. Enter a reason, review and confirm again. Check Escape cancels a draft and that focus, tab order, touch targets, high contrast and scrolling work at 125% and 150% scaling.
7. Sign out and sign in as helper. Confirm there is no Till tab, alert, history or access to another staff member's draft.

### Slice 7.5 checks on disposable local PCs (pending human verification)
1. Before confirming withdrawals, press F5. Counting stays closed and no error appears. After a branch session sync, save a counted top-up on PC2, then verify both PCs show the same total. Confirm the device and staff in the local test records.
2. In a separate fixture where both devices cached the main flag offline, open with different counts and enter cash. Sync one PC and then the other. Refresh the losing till and verify the unused-count warning, the winning count, and exactly one posting per movement.
3. Close offline. Remove the closing manager's branch access on the test server and reconnect. Check the access warning. Sign in as a different manager on the main PC, select the paused close, verify the locked count and complete it. Pull on PC2, go offline and compare the exact server result. Only owners should see an alert if another movement arrives late.
### Slice 7 unverified by a human

- WPF till click-through - not yet run by a human. Follow the Slice 7 desktop till on Windows steps, including keyboard, focus, touch and scaling.
- Physical two-PC test - not yet run by a human. Follow the Slice 7 and 7.5 steps on two configured Windows test PCs with synthetic local data.
- Real cash drawer - not yet run by a human. Follow Checkout hardware steps 3-4 with the configured drawer.

## Slice 8.4 | Owner checklist | NOT YET RUN

Use a disposable Windows test branch with mock sign-in. Record the commit, PC, branch, date, role, and pass or fail for each step. Use a fresh open till with PKR 5,000, an active product, an active employee, and a customer with a test mobile number and one PKR 1,000 credit bill dated three Karachi days ago. Sync before starting. Use a second PC only for the sync checks. Keep the browser link handler pointed at a local capture stub. Never send a message or make a real payment.

- [ ] At checkout choose **Money** and open the menu. Helper gets Cash payout and Dues only. Manager gets Expenses, Payables, Suppliers, Purchases, Pay supplier, Dues and Advances. Owner also gets Categories, Write-off and Salary. Sign out during a salary review and verify the next helper sees no amounts, fields or pay action. Change an owner to manager on the fixture and refresh the shell. Salary must disappear.
- [ ] FIN-09. As helper, choose Cash payout. Check the five codes 5200, 5400, 5500, 5600 and 5700. Select Food and enter Tea and 50. Choose Review, use Cancel, verify no row, then review again and double-click Confirm. Expect one paid cash payout, only the helper’s own history and expected drawer 4,950.
- [ ] FIN-10 and FIN-11. As owner add category 5650 Uniforms. Enter the same code and label a second time. Confirm and check the duplicate-code error. Under Expenses select Uniforms, enter Aprons, 300, unpaid and 31/12/2027. Review and confirm. Under Payables select Aprons, pay 100 by bank transfer and check 200 remains. Refuse 200.01. Pay 200 and check the bill disappears from Payables. Cash stays at 4,950.
- [ ] FIN-12 and FIN-13. In Suppliers add Test Supply, then select it and use Load supplier, edit its phone and save. In Purchases choose that supplier, invoice T82, stock linked to the product, quantity 2 at 50.25. Choose Add another item, unlinked equipment Dryer, 1 at 200. Pay 100 by bank transfer. Review line totals 100.50 and 200, total 300.50 and balance 200.50. Confirm once. In Pay supplier pay 50.50 cash and 150 by bank transfer separately. Verify zero supplier balance, equipment line and drawer 4,899.50. Pull stock movements and check the two units. With a negative stock fixture confirm a named warning appears.
- [ ] FIN-14 and FIN-15. In Dues enter the customer name, click Apply filter with Has dues, then repeat with All and compare bills. Confirm 1,000 outstanding and age 3 days. Check the reminder opens the captured wa.me URL for that phone with the encoded amount. Receive 250 cash. Refuse 750.01. On Write-off try 100 without a reason, then enter “Owner approved loss”, review, cancel and verify 750 still due. Confirm once and check 650 due, cash 5,149.50 and unchanged sales. Attempt void from Recent bills and verify refusal.
- [ ] FIN-16 and FIN-17. In Advances give the employee 200 cash. Expect 4,949.50. With the local mock owner session online choose Salary, salary, gross 1,200, recovery 200, cash and 01/12/2026 through 31/12/2026. Review net 1,000. Confirm twice rapidly. Expect one payment and 3,949.50 cash. Repeat for commission 150 by bank and bonus 30 by bank with zero recovery. Cash stays 3,949.50.
- [ ] In the fixture simulate loss of the successful response on a separate noncash pay. Check that only retry of the same order is available, the reconciliation warning is visible and edits and cancellation are blocked. Restore the stub, retry, verify one server row and identical request ID. After a restart reconcile the server before starting a new payment.
- [ ] UXX-01–03. Check 123456.25 displays as 1,23,456.25 and a fixture stamped 10:00 UTC displays 03:00 PM on the same Karachi date. Check keyboard navigation, scrolling, long labels, high contrast, 125% and 150% scaling. Verify loading, no records, bad decimal, invalid date, unavailable device, refresh, open sale and read-only licence. Disconnect the fixture network, check the banner, save one local expense, reconnect and verify exactly one synced record. Salary requires online sign-in. Refresh the second PC after sync before comparing branch balances.

## Slice 8 close-out — human verification pending

The Slice 8.4 owner checklist above remains NOT YET RUN by a human. Local automated WPF smoke and mock-harness checks do not establish a configured owner click-through, physical two-PC offline/reconnect, keyboard/touch/scaling, release-output scan or hosted parity. Record each result using the checklist before claiming these checks passed.
