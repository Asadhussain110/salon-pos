# ADR-013: Staff login lost-password reissue (R4S-7)

## Status
Accepted decision (slice 5, iteration 5.5); desktop request model is 5.5b and server implementation is slice 12.

## Decision
Use an explicit owner/manager **reissue** operation, exposed through the `create-staff-login` family rather than changing create semantics, to recover a lost successful response:

1. The owner may reissue a manager or helper; a manager may reissue a helper only. The caller must be an active owner/manager with a valid salon session and the same role/CNIC checks as creation.
2. Reissue generates a fresh cryptographically random one-time temporary password, invalidates the previous credential, and returns the new password exactly once over the authenticated response. Retry of a *create* request remains HTTP 409 `conflict`; it never silently becomes a reissue.
3. No email, SMS, push, or other external delivery dependency is introduced. The operator hands the temporary password to the staff member, who must change it at first sign-in when the forced-change flow is implemented. Every outcome uses the same count-only audit/logging rules as ADR-007; the password is never logged.

## Out of scope
Email/self-service password reset, changing the create-only 409 contract, forced-password-change UX (STF06-PASSWORD design), real GoTrue/email verification (ADR-001), and any client display of a stored password. The desktop request model must not persist the returned temporary password.

## Consequences
R4S-7 has a safe operational path without weakening ADR-007. Implementation remains open under 5.5b/12; this ADR does not claim the Edge operation or desktop flow already exists.