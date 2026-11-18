# NEW_SALON_SETUP.md
# Vendor onboarding a new salon (<= 10 steps)

## Prerequisites
- Vendor has admin portal access (super_admin)
- Owner has a Gmail account for Google Drive backups
- Owner has a phone number for WhatsApp notifications

## Steps

1. **Create Salon in Admin Portal**
   - Open admin portal → Salons → New Salon
   - Enter: code (slug), legal name, display name, owner name, owner phone, owner email (Gmail)
   - Select plan (Basic/Standard/Pro)
   - Click Create → provisions Supabase project, runs built SQL, creates owner Auth user

2. **Run Onboarding Wizard (Auto)**
   - Wizard runs: creates salon project, loads schema, creates owner in Auth, runs bootstrap_owner, sets app_state, creates license, issues first activation code
   - Wait for "Salon Ready" status

3. **Send Activation Code to Owner**
   - Portal shows plain activation code once (e.g., `ABCDE-12345`)
   - Send via WhatsApp/email to owner

4. **Owner Activates Desktop App**
   - Owner downloads Salon POS (Windows) from portal
   - Runs installer, launches app
   - Enters activation code, device name (e.g., "Front Desk PC")
   - App registers device, downloads license, branding, settings

5. **Owner Sets Up First Branch**
   - App prompts for branch name, address, phone
   - Creates first branch (Main Branch)

6. **Owner Configures Settings**
   - Attendance mode: PIN (default) or Fingerprint (if enabled)
   - Tax rate, receipt header/footer, WhatsApp template
   - Feature flags per plan

7. **Owner Adds Staff**
   - Adds helpers/managers with CNIC, phone, role, branch access
   - Sets PINs for helpers
   - Sets weekly schedules

8. **Owner Adds Services/Products**
   - Pulls vendor templates (optional) or creates own
   - Sets prices, categories, durations

9. **Owner Does Test Checkout**
   - Opens till, enters opening cash
   - Creates test bill, prints receipt, shares via WhatsApp
   - Closes till, verifies expected cash

10. **Go Live**
    - Salon status: Active
    - Owner begins daily operations
    - Vendor monitors via admin portal dashboard

## Notes
- Steps 1-3: Vendor only (admin portal)
- Steps 4-10: Owner (desktop app)
- Total time: ~30 minutes
- No technical skills required for owner
