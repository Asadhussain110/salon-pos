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
