# ADR-006: Business-key conflict ID remap

## Status
Accepted (slice 3 iteration 3.4, SYN-09, 2026-11-23)

## Context
Two offline PCs can create different UUIDs for the same customer phone, product barcode or service-category name. The first insert wins on the server; the second receives PostgreSQL 23505. Its local bills and other rows already reference the losing UUID, so retrying or dropping the parent would strand the dependants. Other unique conflicts (`bill_no`, `bill_prefix`, CNIC) are not identity aliases and remain dead letters under D4.

## Decision

1. **Lookup before the transaction.** The worker reads the business key from the failed encrypted-local payload, performs an actor-authorized PostgREST GET for exactly one server row, and uses only that row's `id`. Server error text is never used as a key. No network I/O occurs inside the local transaction.
2. **One immediate, deferred-FK transaction.** `BEGIN IMMEDIATE` plus `PRAGMA defer_foreign_keys=ON` covers the target PK, every direct referencing column derived from `SalonDbContext` FK metadata, and every pending/dead/inflight outbox payload, target `record_id` and `depends_on`. Reference updates follow `PullWorker.PullOrder`. JSON replacement is structural and replaces GUID string values, not arbitrary text. Composite-key dependants use the same metadata path and have a regression test.
3. **Merge without money/outbox deletion.** If the server id was already pulled locally, references move to it and the duplicate non-money master row is removed through EF inside the same transaction. The existing runtime/source no-delete guards remain unchanged. Only a failed INSERT outbox row is retained and marked `done` because the canonical server row already exists; it is never dropped and needs no separate deletion audit. Dead rows for other records stay dead.
4. **Identity first; field convergence is conditional, not automatic.** The remap changes identity, not the target's other fields. Copying the fetched row wholesale could introduce a device FK that has not been pulled yet. The local row also retains its newer `updated_at`, so the normal LWW pull does NOT immediately apply older canonical fields. It converges only when a later server version has a strictly newer `updated_at` and no protected pending/inflight/dead local outbox row. Until then the canonical server and remapped local non-key fields can differ; this is the explicit limit of the current design, not a claim of immediate convergence.
5. **No prior done-old-id assumption.** A business-key insert that failed with 23505 cannot previously have been pushed successfully with that same losing id. A guard rejects any done outbox row carrying that id before making changes, rather than hiding a server-side duplicate or a broken dependency graph. `SYN09_DoneOldId_IsRejected` proves rollback on this assumption violation. At worker level this local guard failure is a terminal, visible `conflict` dead letter with a manual-reconciliation message, never `network` and never an unlimited retry.
6. **Crash/idempotence.** A thrown fault before references, outbox rewriting, target update or commit rolls back everything. A fault after commit leaves the complete remap. Repeating with the original failed seq/old id is a no-op when the done row already points at the server id; startup still resets any pre-commit inflight row to pending.
7. **Privacy and failure scope.** Stored errors contain only redacted server text or a non-PII failure category/type. No phone, barcode value or payload is logged. Only the three D4 business keys on INSERT rows enter this path; `bill_no`, `bill_prefix` and CNIC conflicts remain dead. A 23505 from an UPDATE row is a terminal `conflict` dead letter with the redacted server message; it never enters remap/merge. Invalid update shapes are terminal `validation` dead letters before HTTP and do not block later queue rows.

## Consequences
- Dependants become eligible immediately after the parent is marked done and push with the server id in the same worker run.
- The real PostgREST test uses two SQLCipher DBs and two devices, one shared offline phone and one credit sale per PC. It proves one customer, both bills attached, no orphan, balanced ledger, and 200 dues on the server and on PC2 after pull.
- Product/category conflict handling is covered by real remap unit/integration paths; the two-PC money-bearing harness case is customers, as required by the cap.
- This ADR does not claim PATCH, real GoTrue, OS-process-kill coverage or the broader 3.6 fault matrix.
