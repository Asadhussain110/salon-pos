# ADR-009: Owner support grants and migration 000

## Status
Accepted (slice 4, iteration 4.5)

## Support-grant decision
`support-grant` reuses ADR-007 authentication by import: a valid Ed25519 device token bound to the requested salon, an active central device/salon, and a salon JWT verified by salon PostgREST `my_staff_id()` plus a service-role staff re-read. Only an active owner may create, read or revoke a grant; suspended and read-only-past tokens are refused. The decrypted salon service key stays in memory.

Create writes exactly `granted_at = function clock` and `expires_at = granted_at + 24 hours`, with `granted_via='in-app button'`. The real SQL has no active-grant uniqueness constraint and no extension rule, so the function chooses **409 for a second observed active grant**, not extension. The status check and insert are separate PostgREST calls; concurrent requests in separate isolates can therefore both pass the check. Every row is still owner-created for the same salon and capped at 24 hours, heartbeat remains boolean, and revoke updates every observed active row. A transactional central RPC with an advisory lock is listed for human review; no unrequested central SQL migration is authored here.

Status and heartbeat use the real `has_support_grant(salon)` SQL function, which requires `revoked_at is null` and `expires_at > now()`. Revoke updates only unrevoked, unexpired rows for the caller's own salon. Expired and revoked rows therefore deny support access server-side.

Every authorized create/status/revoke request writes one `support_access_log` row before the operation. `action` is `grant_create`, `grant_status` or `grant_revoke`; `detail` is only `count=1 actor_staff_id=<verified staff UUID>`. The UUID resolves to the named salon staff actor without copying personal data. `admin_id` remains null because the caller is a salon owner, not a central admin. These rows record authorized requests, including a request whose subsequent database operation fails; an audit outage returns 500 before any create/revoke mutation. No grant id, reason/free text, token, JWT, key, full name or exception text is logged. Portal diagnostic reads in slice 12 must add their own action rows.

## Migration 000 decision
`000_schema_migrations.sql` additively creates `public.schema_migrations(version text primary key, applied_at timestamptz not null default now())`, inserts `000_schema_migrations` with `on conflict do nothing`, enables RLS, revokes all anon/authenticated privileges and leaves service-role select/insert plus the migration runner/owner. There is deliberately no client read policy. It runs against both local harness databases and is included in the generated salon SQL; applying it and running the builder twice are idempotent. Real GoTrue and deployed Supabase are not verified.
