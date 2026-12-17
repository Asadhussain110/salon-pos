# ADR-002: Offline cash estimates and local schema upgrades

## Status
Accepted (slice-2 remediation F37/F42, 2026-11-21)

[ADR-016](016-till-reconciliation-and-time.md) amends the timing of the connection requirement. A physical count can now be locked locally offline. Server reconciliation still requires a connection.

## Context
D4 explicitly never replicates `salary_payments`. PostgreSQL `till_expected`, however, includes every cash-account journal line for the session, including salary, commission and bonus paid in cash. A local mirror assembled only from replicated tables therefore overstates cash after such a payment.

The mirror is needed while offline, but closing a till changes money and must reconcile the complete server ledger. No local-only reconstruction can know a cash payment made by another PC while this PC was offline.

Slice 2 also created its SQLite schema only with EF `EnsureCreated`. That creates a new database but does not evolve an existing one. Slice 3 and later slices need an upgrade mechanism that preserves local business data and outbox rows.

## Decision

### Offline expected cash is always an estimate

- `salary_payments` remains on D4's NEVER-replicate list. No local salary entity or outbox payload is introduced.
- `LocalMirrors.TillExpected` returns `TillExpectedResult(ExpectedCash, IsEstimate)` and always sets `IsEstimate = true`.
- Online expected cash and every FIN-07 close use the server's `public.till_expected(session_id)` as the sole authoritative value. The offline estimate must not be sent as the expected value used to reconcile a close.
- The slice-7 close screen must label offline values **ESTIMATE** and require a refreshed server value before close. FIN-07 close UI remains pending.

### Same-PC cash-pay marker

Cash salary, commission or bonus paid through this PC additionally creates one row in migration-managed, local-only `local_cash_payments` through `LocalCashPayments.Record`.

The table contains exactly:

| Column | Meaning |
|--------|---------|
| `id` | Local UUIDv7 row identity |
| `amount` | Positive cash amount, invariant decimal text with two fractional digits |
| `paid_at` | UTC timestamp |
| `till_session_id` | Session whose estimate is adjusted |
| `actor_staff_id` | Actor who performed the action on this PC |

It deliberately has no pay kind, payee, period, advance, note or other pay details. It is not the salary business record, is not authoritative accounting, and never enters `outbox`. Slice 8 must call this marker API as part of the local cash-pay workflow; server salary persistence remains separate.

The mirror subtracts matching markers in its `[opened_at, closed_at)` window. Consequently:

- Pay executed and marked on this PC: local estimate has live parity with `till_expected` on the same data.
- Pay executed on another PC while this PC was offline: its marker is unavailable, so the local estimate remains higher by that cash amount. This is an explicitly pinned limitation, not a claim of full offline parity.

### Ordered local schema versions

`schema_version` is a local-only singleton with a monotonically increasing integer version. `LocalDatabase.Open` runs `LocalSchema.Upgrade` before outbox recovery.

- Version 1 is the original slice-2 EF schema. `EnsureCreated` is used only to bootstrap version 1 on an empty database.
- An existing unversioned slice-2 database is treated as version 1.
- Version 2 is an ordered, transactional, `CREATE TABLE IF NOT EXISTS` upgrade that adds `local_cash_payments` and its session index.
- Reopening a current database applies no step. A database newer than the application supports fails closed.
- Every future schema change appends exactly one idempotent step; existing steps are never edited or reordered.

## Consequences

- The original salary omission is fixed for same-PC payments without violating D4 or duplicating confidential pay records.
- Cross-PC offline cash cannot be represented exactly. The explicit estimate flag and server-authoritative close are mandatory safeguards.
- Existing version-1 data survives upgrades and repeated opens are harmless.
- Direct deletion or corruption of a table in a database already stamped at the current version is damage, not an older schema; `quick_check`/backup recovery remains the appropriate path rather than silently recreating business tables.
