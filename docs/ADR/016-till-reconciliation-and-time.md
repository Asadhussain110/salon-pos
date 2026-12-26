# ADR-016. Till clock, provisional counts and late results

Accepted 2026-12-17 for slice 7.3. This extends ADR-002 for the requested offline close.

## Which clock determines the session?

SQL 02 session_for matches branch and event time in [opened_at, closed_at). Post_entry uses the supplied event time. A later upload does not move the sale to the current shift. SQL cannot infer when an unsynchronised clock was wrong.

AppComposition supplies TransactionTime to checkout and void. Use that same clock for the till in 7.4. It adds the last successful heartbeat's signed server-minus-local offset, measured using the D4 midpoint. Keep the original clock for licence rollback, drift warnings, acknowledgement and retry scheduling. Never shift an already queued payload on retry. FIN08_TillLateRecords exercises a slow PC at opening and a fast PC one PostgreSQL microsecond before closing. It checks the actual journal timestamp and assignment, plus exclusion at close.

A cold offline start has no server sample. A clock change since the sample also introduces uncertainty. An unseen offset or network timing error cannot be inferred from wall time alone. The test uses known two-hour offsets, not a claim of microsecond network accuracy.

## What is final?

Online preparation still blocks on local unsent money and rechecks the server before counting and saving. Active branch Windows PCs are identified by constrained bill prefixes. No report means unknown. The F6 note appends a warning to the opening reason. The existing SQL audit trigger records it under the closing actor.

Offline preparation is explicit. The main PC locks the count locally with an ESTIMATE and unknown sync status. This supersedes the earlier requirement to be connected at local count time. Pending inserts and sale updates with lower sequence numbers must complete before F6 can be sent, including those in backoff. A failed prerequisite must be resolved. The closing actor refreshes till_expected on reconnect before PATCH. Neither local expected cash nor local variance goes to SQL. Only SQL reconciles the count. A lost acknowledgement retries the same guarded PATCH.

## How does an owner learn about late cash?

F8 results change independently of the session row. A separate read-only, role-filtered pull follows reconciled_at and session_id with the D4 overlap. Local schema 12 keeps one result per late session, outside the writable mirror list. A fresh pull supersedes the displayed snapshot without editing the closed session. The owner sees one persistent alert per affected session in the branch. Managers see reconciled amounts without owner alerts. Screen bindings follow in 7.4.

## Branch cash and competing opens (7.5, 2026-12-26)

FIN-03/04 and D7 reserve opening and closing for the main PC. A working manager or owner on any PC in the branch may add counted cash, withdraw cash or approve a close. Helpers have no till access. Every movement keeps its device and actor.

The server exclusion constraint decides between offline opens. Only a till insert rejected with 23P01 triggers adoption. Retry an older, unresolved validation dead letter only for the named till exclusion. Fetch the branch session and any missing parent rows before taking the SQLite lock. The terminal outbox marker is done/superseded, with the replacement ID. Keep the original count and envelope. Exclude that opening from selection, history, approval and prefills. Never apply its offline close or approval to the winner. The till status warns that the opening count was unused and the drawer needs checking.

SQL 02 lines 733–745, 933–935 and 1390–1407 and SQL 04 F2/F3 assign entries by branch and time. There is no entry session FK to rewrite. In the same transaction, release the dependency of each matching in-window entry. Where the losing PC counted earlier, BIL-19 requires a new correction. Keep the unsent original and its envelope as superseded, and queue a fresh ID at the start of the accepted window with the same amount, denominations, kind, actor and device. This avoids posting into the gap before opening. Never send both. An interrupted transaction rolls back adoption and all child changes. Normal startup retries the insert. No server DDL.
## Paused closes and offline history (7.5)

A successful but empty or null till_expected response means the closing actor cannot read this session. Check can_write for a license lock. Otherwise D4 refreshes once and pauses that actor. The main PC shows the locked count and the access problem. A different manager or owner can select Complete paused close online, review the count and confirm under their own login. Recheck the server session, permission, device, license and local state. Preserve the original outbox envelope as superseded, enqueue the identical count, timestamp, denominations and note under the new actor, and move waiting dependencies in one transaction. The conditional PATCH remains authoritative. Never reopen a saved close.

Pull all reconciled F8 rows with a fresh all_till_results cursor so an old late-only cursor cannot skip earlier closes. Use the schema 12 text key regular/ plus the session UUID for ordinary results. Only a server late flag promotes that key to the bare UUID used by existing owner alerts. Both roles see late history. F6 supplies the counted amount, F8 supplies the actual expected cash, variance, reconciliation time and flag. The pending local close estimate remains distinct. A remote close without a pulled result still needs a connection. There is no offline reconstruction of a server result.