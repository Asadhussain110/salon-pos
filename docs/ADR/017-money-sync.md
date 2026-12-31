
# ADR-017. Drawer, balances and linked stock cost

Slice 8, iteration 84. Local policy subject to owner re-check.

## Cash and D7

For every physical receipt or payout, require the active branch's open till at the transaction timestamp. Check inside the local write transaction before staging the expense, payout, expense payment, immediate or later purchase payment, collection or advance. Refuse and roll back the entire action if closed. For online salary check the positive net cash amount before dispatch and check the original drawer on retry. A zero net deduction moves no cash. Keep non-cash, credit, unpaid invoices and write-offs available under their own permissions. No synthetic opening or rewritten timestamps. FIN-05 includes offline cash by time. Reconcile late rows against the counted session under ADR-016.

## Collections and K5

Linked receipts and write-offs follow the bill's customer and branch, including older records with a different collection branch. Allocate unlinked credit only within its recorded customer and branch, oldest completed bill first, breaking time ties by ID. Apply linked amounts first. Recompute in the transaction and show only the remaining balance for collection and age. Allocation is a display and collection rule. Preserve the posted records, SQL open-bill parity API and separate last-sync salon report.

008 locks the payable parent. 005 and 009 lock and check the linked sale on actual insertion. Two offline attempts can both look valid. A rejected push requires manager reconciliation, including any physical money already taken. Keep the rejected record and its audit trail. See SQL_CHANGE_REQUESTS for the proposed aggregate guard for legacy unlinked credit.

## Stock and directories

Use the latest linked stock purchase unit cost for subsequent server sale snapshots, ordered by item creation time then ID. Include zero-cost stock. A retry creates no new acquisition. Earlier sales retain posted cost. Late delivery cannot reprice them. No historical backfill. Owner review should confirm this choice before rollout, especially for manually maintained costs and clock skew.

D4 permits two narrow offline lookups for working managers and owners through security-invoker views. Cache supplier details and custom expense choices only. Preserve unsent edits, require the normal owner insert envelope and use the canonical category ID after acknowledgement. A helper cannot open the directories. A new PC needs one successful manager or owner pull.
