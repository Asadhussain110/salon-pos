# ADR-011: Salon-bound secret envelopes

## Status
Accepted (slice 4, remediation 4.8)

## Decision
`salon_secrets` AES-256-GCM envelopes now use `v2.<iv>.<ciphertext>` and additional authenticated data `salon_secrets:v2:<salon UUID>`. Encryption and decryption both require a valid salon UUID; create-staff-login, templates and support-grant pass the already verified token salon. Copying a ciphertext to another salon row fails authentication instead of revealing the plaintext. Wrong keys, tampering and malformed envelopes still fail closed.

Version-1 envelopes had no salon binding and are rejected. Before deploying this handler over any existing v1 data, a human must re-encrypt each row as v2 with its own salon id; no real project was touched in this slice. Secret rotation/test-connection remains the portal's slice-12 workflow.

## Verification
The shared crypto test proves same-salon round trip, wrong-key/tamper refusal and copied-ciphertext refusal. All real harness fixtures use v2 through the actual create-staff-login/templates/support-grant decrypt paths. Real Supabase deployment and a production v1 re-encryption run are not verified.
