# ADR-010: Recoverable, atomic activation

## Status
Accepted (slice 4, remediation 4.8)

## Decision
Activation uses additive central migration `002_activation_recovery_central.sql`; the immutable baseline `redeem_activation_code` is not changed and is no longer called by the Edge Function.

1. `prepare_activation_code` validates the code and fingerprint without mutating either table. For an unused code it returns the salon and any existing active device for that fingerprint. For the same code and fingerprint redeemed within the last 15 minutes it returns the original device; any other fingerprint, an expired retry window, or a revoked device receives the existing generic `invalid_code` response.
2. The handler reads and validates salon configuration and signs the token **before** fresh redemption. A configuration, clock, or signing failure therefore consumes no code and creates no device. The Edge handler generates the proposed device UUID so it can sign before the SQL mutation.
3. `redeem_activation_code_v2` is the last mutating step. It locks the activation-code row and takes a per-salon advisory transaction lock before checking `max_devices` and inserting/updating the device. Code consumption and device registration commit in that one database transaction. A concurrent retry may return the already-persisted device id; the handler re-signs if that id differs from its proposal.
4. A lost HTTP 200 is recoverable for 15 minutes by repeating the same code from the same fingerprint: the response contains the same device id and a newly signed 14-day token, never a second device. The retry window starts at the original redemption and is not extended by retries.
5. Activation never clears `is_revoked` or `revoked_at`. A fresh code cannot override portal revocation; only the explicit portal unrevoke operation may do that.

## Consequences
The 15-minute recovery deliberately trades strict one-request semantics for crash/lost-response recovery; possession of both the one-time code and the same 64-hex fingerprint is required. Configuration/signing work may occur for a request that subsequently loses the device-limit race, but no code or device is consumed for that loser. Migration 002 is additive/idempotent/forward-only, central-only, service-role execute only, applied twice only to the local harness, and requires human review before deployment. Real Supabase/Edge deployment is not verified here.
