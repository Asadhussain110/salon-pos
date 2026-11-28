# ADR-009: Owner support grants and migration 000

## Status
Accepted (slice 4, iteration 4.5)

## Support-grant decision
`support-grant` reuses ADR-007 authentication by import: a valid Ed25519 device token bound to the requested salon, an active central device/salon, and a salon JWT verified by salon PostgREST `my_staff_id()` plus a service-role staff re-read. Only an active owner may create, read or revoke a grant; suspended and read-only-past tokens are refused. The decrypted salon service key stays in memory.

Create writes exactly `granted_at = function clock` and `expires_at = granted_at + 24 hours`, with `granted_via='in-app button'`. Iteration 4.6 closes A45-8: additive central-only migration `001_support_grant_singleton_central.sql` provides `create_support_grant_singleton`, which takes a per-salon `pg_advisory_xact_lock`, rechecks `has_support_grant`, and inserts in one transaction. The function maps a false RPC result to the existing 409. The migration is idempotent/forward-only, service-role execute only, applied twice only to the local central harness, excluded from salon builds, and listed HUMAN REVIEW REQUIRED; ten parallel creates produce one 200/nine 409/one active row.

Status and heartbeat use the real `has_support_grant(salon)` SQL function, which requires `revoked_at is null` and `expires_at > now()`. Revoke updates only unrevoked, unexpired rows for the caller's own salon. Expired and revoked rows therefore deny support access server-side.

Every authorized create/status/revoke request writes one `support_access_log` row before the operation. `action` is `grant_create_attempt`, `grant_status` or `grant_revoke`; the create name deliberately records an attempt rather than claiming success for singleton-RPC losers. `detail` is only `count=1 actor_staff_id=<verified staff UUID>`. The UUID resolves to the named salon staff actor without copying personal data. `admin_id` remains null because the caller is a salon owner, not a central admin. These rows record authorized requests, including a request whose subsequent database operation fails; an audit outage returns 500 before any create/revoke mutation. No grant id, reason/free text, token, JWT, key, full name or exception text is logged. Portal diagnostic reads in slice 12 must add their own action rows.

## Migration 000 decision
`000_schema_migrations.sql` additively creates `public.schema_migrations(version text primary key, applied_at timestamptz not null default now())`, inserts `000_schema_migrations` with `on conflict do nothing`, enables RLS, revokes all anon/authenticated privileges and leaves service-role select/insert plus the migration runner/owner. There is deliberately no client read policy. It runs against both local harness databases and is included in the generated salon SQL; applying it and running the builder twice are idempotent. Real GoTrue and deployed Supabase are not verified.
