# ADR-007: Staff login creation, one-time password, and audit identity

## Status
Accepted (slice 4, iteration 4.4)

## Decision
`create-staff-login` requires a currently valid Ed25519 device token, a matching `salon_id`, an active central device/salon, and the caller's salon JWT. The function does not decode or trust that JWT locally: salon PostgREST validates it and executes `my_staff_id()`, which derives identity from `auth.uid()` and the active `staff` row. A service-role read then confirms the caller and target rows. The central device token selects the only salon whose secrets and staff may be touched.

Owners may create manager/helper logins; managers may create helper logins only. Target `role` and CNIC must match the database. Owners cannot be created here; `bootstrap_owner` remains their only creation path. `staff.auth_user_id` is linked only while null.

A cryptographically random 24-byte temporary password is returned exactly once in the successful creation response, with `email_confirm=true`; no request password is accepted. The client must require a password change at first sign-in when that flow is implemented in slice 5. A repeated request for an already-linked staff row is HTTP 409 `conflict`, never a second Auth user or another returned password. Recognized GoTrue duplicate-email responses also return 409; unrelated Auth failures remain fixed 500. A lost-link race compensates by deleting the newly created Auth user.

Every outcome writes fixed, count-only central `error_logs` text. A verified `actor_staff_id` is the stable reference to the named row in `staff`; unauthenticated/malformed calls use `unverified` because no honest actor name exists. No free input, email, CNIC, password, JWT, device token, service-role key or exception text is logged. The ordinary salon `audit_log` trigger also records the successful staff link. After a successful link, failure of the final central `allowed` audit is best-effort: the original 200 credential payload is returned and the Edge operational log receives the fixed fallback `create_staff_login_audit_failure count=1`. Earlier audit failures still fail closed before Auth creation.

## Harness boundary
Real central/salon Postgres and PostgREST, RLS/SQL identity functions, encrypted-secret decryption, staff linking, conflicts and cross-salon refusal are tested. The documented auth shim stands in only for GoTrue admin create/delete; password verification, email confirmation semantics and real GoTrue transaction/race behaviour are **not verified on real GoTrue**.

## Consequences
Auth creation and staff linking are not one distributed transaction. Compensation covers link failure; a successful link followed by a central audit outage returns the successful payload plus the fixed counts-only operational fallback, so no account is stranded and a retry does not issue another credential. A lost successful HTTP response still cannot reveal the one-time password again: the retry is 409. Slices 5/12 own an explicit manager/owner temporary-password reset/reissue flow for that separate R4S-7 case; it is not silently emulated by create-staff-login.
