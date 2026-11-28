# ADR-008: Templates vendor-master read and import contract

## Status
Accepted (slice 4, iteration 4.4b)

## Decision
`templates` is a read-only Edge Function. It reuses the exact `create-staff-login` (4.4) authentication model without duplicating it: a currently valid Ed25519 device token whose `salon` must equal the request `salon_id`, an active central device/salon connection with an encrypted `salon_secrets` service-role key decrypted in memory only, and the caller's salon JWT verified server-side — the function never decodes or trusts that JWT locally; salon PostgREST executes `my_staff_id()` and a service-role re-read confirms the active `staff` row and its role. Only `owner` and `manager` callers may fetch the vendor master (D15); a helper, an unverifiable/forged JWT, an expired token, an unknown or revoked device, a token for another salon, and a suspended or read-only-past token are all refused with fixed generic `{"error":...}` responses (400/401/403/500) before any vendor row is read. Suspended and read-only tokens are refused because the fetch exists only to feed a catalogue import, which is a write.

The vendor master is read from the real central tables only: active `service_templates` (id, category, name, default_price, duration_minutes, sort_order) and active `package_templates` (id, name, description, price, items). No separate central category or package-item table exists: `categories` is the distinct sorted projection of `service_templates.category`, and package items are the embedded `items` jsonb entries (`service_template_id`, `quantity`) filtered to well-formed rows. No salon table is ever queried; nothing is written anywhere.

## Response contract
Every response carries `import_rule = { source: "admin", id_field: "admin_template_id", mode: "add_missing", never_overwrite_local_prices: true }`. Each service/package row carries `admin_template_id` and the vendor default price as an invariant decimal string. The client imports selected rows into its own catalogue with `source='admin'` and `admin_template_id`, add-missing by default; a local row matched by `admin_template_id` is never updated, so owner price edits can never be overwritten by an import or a vendor push. Malformed vendor rows are dropped and counted in `dropped_rows.services/packages`; a package with any malformed item is dropped as a whole rather than imported without that item. A read returning more than 5000 rows fails closed.

## Harness boundary
Real central and salon Postgres/PostgREST, real `service_templates`/`package_templates` rows, real device/salon/secrets state and real `my_staff_id()` JWT verification are tested. The documented auth shim supplies mock JWTs; real GoTrue, the portal push path, and the client-side import UI are **not verified here**.
