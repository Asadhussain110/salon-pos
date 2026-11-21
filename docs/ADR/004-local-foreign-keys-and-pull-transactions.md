# ADR-004: Local foreign keys and deferred pull transactions

## Status
Accepted (slice-2 remediation C, F41/F31, 2026-11-22)

## Context

Independent review 2 (CRITIC_LOG F41) found the local EF model declared **zero** foreign keys: `PRAGMA foreign_keys = ON` enforced nothing, the startup assertion only read the pragma back (an oracle that cannot fail), and the F31 regression test toggled `PRAGMA foreign_keys = OFF` as a no-op. The orphan-row class that produced F31 (a mid-pull `receivable_payments` row whose customer had not arrived) was therefore possible on every one of the 29 replicated tables, and nothing detected a pulled child pointing at a parent that never arrives.

D4 pull cursors are per-table (`updated_at` for mutable master tables, `synced_at` for append-only transaction tables), so a pull cannot guarantee parents-first ordering without re-architecting the cursor contract. At the same time, mid-pull, a mirror may be asked to render data while a child row is transiently orphaned, and F31 requires the mirrors not to crash.

`/sql/02` declares 107 REFERENCES clauses. 75 of them join two tables that are both in the D4 29-table replicate list. The remaining 32 involve principals that are never replicated (`staff.auth_user_id -> auth.users`, `purchases.supplier_id -> suppliers`, `expenses.account_code -> ledger_accounts`, ledger/journal/salary/bill_shares/etc. child tables) and cannot be constrained locally without inventing local tables D4 forbids.

## Decision

### 1. The local model declares exactly the 75 in-scope foreign keys

- Every relationship in `SalonDbContext.ConfigureForeignKeys` is copied verbatim from `/sql/02`, including its `ON DELETE` behaviour (`cascade` -> `DeleteBehavior.Cascade`, plain `references` -> `DeleteBehavior.NoAction`, which SQLite reports as `NO ACTION`).
- References whose principal is not replicated are deliberately NOT modelled. `purchases.supplier_id` and `expenses.account_code` therefore remain unconstrained locally; the server still enforces them on push.
- `EntityRoundTripTests.SYN06_ForeignKeys_MatchSql02` derives the expected set mechanically from `/sql/02` (not from a hand-written list) and compares it against BOTH the EF model metadata AND the physical `pragma_foreign_key_list` rows, so an invented, missing, or wrongly-behaved FK fails the test. A mutation check (removing one FK) is recorded in TEST_EVIDENCE.
- `LocalDatabaseTests.SEC03_ForeignKeys_RejectOrphanChildInsert` proves real enforcement: an orphan `bill_payments` insert fails with SQLite error 19 (`FOREIGN KEY constraint failed`).

### 2. Schema version 3 upgrades existing local databases

`LocalSchema` version 3 (`AddForeignKeysV3`) rebuilds the 29 replicated tables so they carry the FKs:

1. Fresh databases created by the current model already declare the keys and skip the rebuild.
2. A legacy database (no FKs, any version stamp below 3) is upgraded transactionally: each replicated table is renamed to `legacy_v3_<table>`, the canonical current-model DDL (generated on a throwaway non-pooled in-memory database, so it can never drift from the EF model) is applied, and every original column/value is copied back unchanged. A legacy column the current model does not know aborts the upgrade with a diagnostic instead of being silently discarded; a missing legacy column fails the copy loudly.
3. `PRAGMA foreign_key_check` runs INSIDE the upgrade transaction. Any legacy row that would violate an FK aborts the whole upgrade (rollback) with a "restore from backup or repair" message — legacy orphans are never silently imported, and the failure is deterministic on reopen (no partial upgrade is committed).
4. `PRAGMA foreign_keys` is toggled OFF around the rebuild (it is a no-op inside a transaction) and restored ON afterwards; `LocalDatabase.Open` re-verifies enforcement after the upgrade completes, so a future step that left FKs off would fail the open.
5. A legacy database that is missing a replicated table gets that table created empty — the F42 "EnsureCreated does not evolve an existing schema" failure mode is healed, not reported. `SYN06_OldSchema_Upgrade_PreservesData_AndIsIdempotent` drops `bills` in its legacy simulation, so the healing is pinned by the test, not assumed.

`SYN06_OldSchema_Upgrade_PreservesData_AndIsIdempotent` simulates the shipped slice-2 layout faithfully: sentinel rows are written through EF first (exact storage formats), then every replicated table is converted to its legacy no-FK shape via `pragma_table_info` reconstruction, and `schema_version`/`local_cash_payments` are dropped. The upgrade preserves the sentinels and their relationships, is idempotent, and `SYN06_OldSchema_Upgrade_RejectsLegacyOrphans` proves the fail-closed path.

### 3. Pulls apply rows in one deferred-FK transaction

Slice 3's pull worker MUST use `LocalDatabase.BeginPullTransaction()`:

- `BEGIN IMMEDIATE` + `PRAGMA defer_foreign_keys = ON`. Inside that single transaction, per-table cursors may apply child rows before their parents (receipt before customer, bill_payment before bill) without ordering logic; the constraint set is checked when the transaction commits.
- **Commit is the integrity gate**: an unresolved orphan (parent never arrived in the batch) makes `Commit` throw SQLite error 19; `LocalPullTransaction` then rolls the whole pull back — nothing partial is persisted. Slice 3 should treat that as a pull-level failure (retry the batch; if a parent is permanently missing server-side, surface it rather than dropping the row).
- Outside a pull transaction, FK enforcement is immediate: the same orphan insert is rejected outright. The old F31 test's `PRAGMA foreign_keys = OFF` tautology is gone; the rewritten tests exercise the real constraint from both sides.
- Mirrors opened while a pull is active are enlisted in the pull transaction (`LocalDatabase.CreateMirrorContext`), so they observe mid-pull state on the same connection. The F31 mirror behavior is preserved: `LocalMirrors.CustomerDues` skips receipt/write-off rows whose customer is not yet present and does not crash; when the parent arrives in the same transaction and commits, the balance self-heals (pinned by `FIN14_DuesMirror_MidPullOrphan_DeferredTransaction_SelfHeals`).
- `defer_foreign_keys` automatically resets to OFF when the transaction ends, so a crash cannot leak deferral into normal writes.

**Rejected alternative**: parents-first application ordering per D4. It would require a topological sort over per-table cursors that change per pull (and cannot express cross-cursor parents that arrive in a later page), and it still could not prevent a mirror read racing a half-applied pull. One deferred transaction is simpler and gives an all-or-nothing guarantee the ordering approach cannot.

### 4. Implementation notes for slice 3

- Guid values must be bound as typed parameters (EF and `Microsoft.Data.Sqlite` bind Guids as text in one canonical form); interpolated Guid literals in raw SQL silently match nothing (observed during the remediation-C cascade probe, TEST_EVIDENCE).
- A second `BeginPullTransaction`/`LocalWriteSession.Begin` while one is active fails with the provider's nested-transaction error — fail-closed, by design.
- `stock_movements.ref_id` is polymorphic (`ref_type`/`ref_id`) and has no REFERENCES clause in `/sql/02`; it stays unconstrained locally, exactly as on the server.

## Consequences

- The F31 orphan class can no longer be persisted outside a pull transaction, and can no longer be committed at all if the parent never arrives.
- Legacy databases upgrade in place without data loss; corrupt ones fail closed with a recovery instruction instead of silently importing orphans.
- Local delete semantics now match `/sql/02` (`ON DELETE CASCADE` on staff dependents etc.), verified physically in TEST_EVIDENCE.
- Slice 3's pull worker has a single, testable contract to follow; deviations (writing outside `BeginPullTransaction`, or committing unresolved orphans) fail loudly.
