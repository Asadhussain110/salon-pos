# ADR-003: Bill number allocation precedes the checkout write transaction

## Status
Accepted (slice-2 remediation F39, 2026-11-21)

## Context
BIL-11 requires device-prefixed bill numbers to be unique, never reused, and crash-safe. D4 separately requires the business row and its outbox row to commit in one `BEGIN IMMEDIATE` SQLite transaction.

`BillNumberCounter.Next` has its own immediate transaction and commits the counter before returning. `LocalWriteSession.Begin` starts another immediate transaction on the same connection. SQLite does not support nested transactions, so allocating a number inside an open write session cannot be a valid design.

A single transaction for both the counter and an unsuccessful checkout would roll the counter back and permit a later checkout to reuse the abandoned number. That violates the stronger "never reused" rule.

## Decision
Checkout uses two ordered persistence boundaries:

1. Complete practical input validation first. Immediately before opening the checkout write session, call `BillNumberCounter.Next(database)`. Its counter increment is durably committed before the formatted number is returned.
2. Call `LocalWriteSession.Begin` only after receiving that number. Stage the bill, items, payments and their outbox rows in that session, then commit them together. `BillNumberCounter.Next` must never be called while this session is open.

If checkout fails validation after allocation, loses the database lock, throws, is killed, or loses power before the checkout commit:

- the bill and outbox rows are both absent (the second transaction rolls back);
- the allocated counter increment remains committed;
- that number is permanently burned and the next allocation uses the following number.

Gaps are expected and permitted by BIL-11; duplicates and counter rollback/reuse are not. A process kill cannot leave a committed bill without its outbox row because they remain in the same second transaction.

## Consequences
- The provider's nested-transaction error is documented as invalid call ordering rather than a supported checkout mode.
- A failed checkout can consume a number even when no bill is ever created. The gap is intentional evidence that allocation preceded the failed write, not a reconciliation error.
- Restart and multi-PC collision safety continue to rely on committed per-prefix counters plus globally unique device prefixes. Restore-specific counter reconstruction remains the separately recorded BIL11-RESTORE/slice-11 work.
- `BIL11_AbandonedCheckout_BurnsNumber_AndNeverReusesIt` pins the rollback-plus-gap behavior. Checkout UI orchestration is not implemented or claimed until slice 6.
