# ADR-014: Checkout idempotency key is the cart CheckoutId and bill id

## Status
Accepted (slice-6 iteration 6.4b, 2026-12-15)

## Context
A double-click, two payment ViewModels over one cart, or a retry after a lost response must not
create two bills. The server has no idempotency-key column, and a separate local key table would
add schema/upgrade surface without improving correctness. ADR-003 already requires bill numbers
to be allocated and burned before the checkout write transaction.

## Decision
`CartSnapshot.CheckoutId` is a client-generated UUIDv7 created when the cart is first mutated.
It is the idempotency key for that checkout attempt and is used directly as `bills.id`. Child
`bill_items`/`bill_payments` ids and all outbox ids are independently generated UUIDv7 values.

Amended 2026-12-16 (6.4r, BIL-06/K8). Each accepted cart edit starts a new sale
with a new UUIDv7 and cart revision. This includes helper changes and changes to the
staff directory. A new cart snapshot carries forward the lines still valid for checkout,
clears unavailable helpers, and invalidates old payments and cash tendered. Enter payment
again to sell it. No cart can edit an earlier bill or its commission attribution.
An equivalent directory refresh, same helper or rejected edit preserves the key.

Payment entry alone keeps the key to protect retries. The note is a save argument outside
the cart. A retry with a different cleaned note fails explicitly and requires a new cart.
An identical retry returns the original bill, even at the credit limit.

`CheckoutSaveService` checks for a committed bill before preflight readiness, since a successful credit sale can itself exhaust the credit limit. Before a new write it validates readiness, allocates a number and checks again inside `LocalWriteSession` after ADR-003's
number allocation. A sequential duplicate returns the existing bill with `AlreadySaved=true` and
writes no rows or outbox entries. A concurrent racer may burn a number (a permitted ADR-003 gap)
but the second transaction finds the committed bill and writes nothing.

## Consequences
- The bill primary key records the checkout ID without a new local table.
  Recovery must retain the same checkout ID to identify a committed sale after a crash. A fresh cart cannot infer the previous ID.
- Preflight failures burn nothing. Authoritative credit, tax, device and money checks run in the sale transaction. A fault after allocation burns the
  number while the bill/items/payments/outbox transaction rolls back; retry uses the next number.
- Server schema is unchanged. The server sees a normal client-generated UUIDv7 `bills.id`.
- The same checkout ID and saved session identify a retry. Constructing a fresh
  cart is a new sale and intentionally gets a new key.

- D4 orders an offline customer insert before its bill and the bill before items and payments. Preflight rejects a dead customer insert before allocation. The sale transaction checks again and records the pending or inflight parent outbox ID. Only a completed parent releases the sale.

- Checkout requires an active actor with an explicit branch assignment. Validate at preflight, under the counter write lock and in the sale transaction. A retry must match the saved actor, device and branch. A later failure cannot reclaim a committed number (ADR-003).
- The writer waits at most one second per gate acquisition. The sync_busy blocker permits retry with the same cart. The timeout never releases another operation's lock.
