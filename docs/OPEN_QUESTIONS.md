# OPEN_QUESTIONS.md
# Questions, assumptions, impact-if-wrong

## Toolchain Verification (A1-A3)

| ID | Question | Assumption | Impact if Wrong | Verified |
|----|----------|------------|-----------------|----------|
| A1 | Does .NET 10 support NSec.Cryptography? | Yes, NSec 23+ supports .NET 10 | Slice 1 licensing blocked; fallback to BouncyCastle | VERIFIED (26.4.0 restored, Ed25519 sign/verify runtime-passed) |
| A2 | Does .NET 10 support Velopack? | Yes, Velopack claims .NET 10 support | Slice 11 auto-update blocked; fallback to MSIX | VERIFIED (1.2.161 restored, SimpleWebSource + runtime info OK) |
| A3 | Does .NET 10 support Konscious.Security.Cryptography.Argon2? | Yes | Slice 11 backup crypto blocked; fallback to PBKDF2 | VERIFIED (1.3.1 restored, Argon2id 32-byte hash runtime-passed) |

## Infrastructure

| ID | Question | Assumption | Impact if Wrong | Verified |
|----|----------|------------|-----------------|----------|
| Q1 | Google OAuth "production" status required for non-expiring refresh tokens? | Testing-status apps expire refresh tokens in 7 days; need production | Backups break after 7 days if testing status | PENDING |
| Q2 | Supabase free tier: 500 MB DB, 2 active projects/org - still accurate? | Current pricing page says so | Alerts at 400 MB may fire early/late | VERIFIED (supabase.com/pricing fetched 2026-11-18: Free = 500 MB DB, 2 active projects, and free projects PAUSE after 1 week of inactivity - dev/test projects will pause; Pro from $25/mo) |
| Q3 | Unsigned installer -> SmartScreen warning on Windows? | Yes, users will see warning | Adoption friction | PENDING |
| Q4 | Postgres 16 + PostgREST run on Windows without Docker? | Yes, native binaries available | Test harness fails; need Docker or CI | VERIFIED (PG 18.4 native + PostgREST 16.6 native; two instances :3000/:3001, health 200; see note below) |
| Q5 | Auth mock JWTs satisfy RLS policies in Postgres? | Yes, RLS uses auth.uid() from JWT | RLS tests invalid; must run real GoTrue | VERIFIED (shim auth.uid()/jwt() parse request.jwt.claims; test_rls.ps1 14/14 incl. denials) |
| Q6 | GitHub Actions free tier sufficient for daily cron? | Yes, 2000 min/month free | Maintenance job must run manually | PENDING |
| Q7 | Does the two-DB harness on Postgres 18.4 faithfully test the 01/02 SQL that targets Postgres 16? | Yes - 01/02 use only standard SQL/PLpgSQL features present in both 16 and 18 (RLS, triggers, EXCLUDE, btree_gist, pgcrypto) | A 16-only regression could slip through; CI on real Postgres 16 would catch it | CORRECTION-PASS DECISION (1.11): keep installed 18.4 rather than risk a mid-session install; harness proven (01/02 load 0 errors, RLS 14/14). Deviation documented in ADR-001; revisit if any 01/02 edit needs 16-specific semantics |

## Design Decisions

| ID | Question | Decision | Rationale |
|----|----------|----------|-----------|
| D1 | Local backend without Docker | Postgres 18.4 + PostgREST 16.6 + shim JWT mock (installed: 18.4; spec said 16 - Postgres 18 is a documented deviation, same SQL semantics for our schema) | No Docker available; real RLS in Postgres |
| D2 | Central + Salon auth | Two Postgres DBs (5432/5433) + PostgREST (3000/3001) | Spec: separate projects, separate Auth |
| D3 | Ed25519 library | NSec.Cryptography | Modern, maintained, .NET 10 compatible |
| D4 | Velopack vs MSIX | Velopack | Free, delta updates, D11 preference |
| D5 | Backup KDF | Argon2id via Konscious.Security.Cryptography.Argon2 | D10 preference |
| D6 | Cron (maintenance job) | GitHub Actions scheduled workflow | D12: free, runs in repo context |
| D7 | Walk-in rule | BIL-07 exactly: allowed only when no credit line AND no sharing | Spec is clear |
| D8 | Token staleness | D2 exactly: heartbeat accepts expired token <=60 days; +14d read_only, +30d locked | Spec is clear |
| D9 | Google OAuth | Fake in tests only (never real) | 1.10: never touch real credentials |
| D10 | Central pg_hba auth | Two loopback trust lines added (127.0.0.1/32, ::1/128, marked "SALON POS TEST HARNESS", revertible) + dedicated harness cluster with trust auth | Non-interactive local tests cannot do password prompts; scoped to loopback only |
| D11 | PostgREST install | v16.6 portable exe + Postgres DLLs in %LOCALAPPDATA%\salon-harness | Latest self-contained zip lacked libpq/libssl/libcrypto/libintl on Windows |

## Slice-1 Iteration-1 Interpretation Notes (recorded per 1.11, human may correct)

| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| D5-ALLOC | Package price allocation (D5/BIL-03) | Largest-remainder apportionment at 2dp; tie-break = larger list price then input order; shares always sum EXACTLY to packagePrice | If the intended rule is a different apportionment, unit prices differ by at most a few paisa and slice 2 just swaps the helper |
| D5-QTY | package_items.quantity (D5/BIL-03) | Expanded into [Quantity] separate quantity-1 lines; Quantity must be a positive whole number (schema allows 2dp but "2.5 haircuts" is not a separate line) | If fractional quantities are meaningful in a salon package, client must decide a unit-splitting rule |
| D5-IDS | Package line identity | Allocate returns Description/Quantity/UnitPrice/Discount; package_id/service_id/staff_id are supplied by slice 2 (mapping per expanded line index) | If slice 2 needs identity at allocation time, add an id field to PackageItem |
| D5-SCALE | Operand precision (BIL-04/D5) | Inputs with >2 decimal places are rejected client-side (numeric(10,2)/(12,2) parity) - Postgres rounds operands on insert then re-derives line_total, so sub-cent inputs would be dead-lettered | Strictly safer than the alternative (client-side dead-letter after checkout) |
| D5-CLAMP | 100% discount on half-cent gross | If discount_amount would make line_total < 0 (gross half-cent rounds UP), client clamps discount_amount down by 1 cent; SQL stores discount_amount as given and accepts | Documents a sub-paisa edge; alternative (reject 100% discount) would block a legitimate use case |

## Slice-1 Iteration-2 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| D2-CORE | Heartbeat expiration (D2) | `valid_until` supplies the whole 14-day signed trust window. No heartbeat past it -> banner; +14d read_only; +30d locked. Last heartbeat metadata cannot extend this. A renewed token supplies a NEW valid_until and lifts a stale-issued context. | If the intent was to extend token validity further using recent heartbeat-only proof, +14/+30 are miscalculated; this literal absolute-date reading is adopted and Core now tests exact boundaries. |
| D8-FORMAT | Non-PK numbers | Canonical storage remains bare digits (10-15, SQL check). Deliberate-format stripping accepts spaces/dashes only; prefixes +/00 cannot repeat a domestic zero. Malformed +92 forms reject rather than silently rescue bad typing. | If non-E164 local non-PK inputs or parentheses must also be accepted, widen via an ADR + tests; never loosen 10-15 SQL limit. |
| ATT-PAIR | Several punches vs report view | Local mirror exactly follows rpt_attendance's lead(kind) pairing and first check-in of work date; it reports only that pair's checkout/hours, not a fabricated daily sum. Alternating prevention belongs to slice 9 punch workflow. | If the goal is to aggregate every pair or change pairing, SQL+local+goldens require an additive migration; no silent divergence. |

## Slice-2 Iteration-3 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| SYN01-OPEN | Outbox crash recovery trigger | `LocalDatabase.Open` is the startup boundary and resets `inflight`→`pending` on every open. Slice 3 must own exactly one LocalDatabase/sync worker per process; opening a second connection while rows are inflight would re-queue them (pushes are idempotent, so this is safe but wasteful). | If a second connection is introduced before slice 3, move recovery to an explicit once-per-process startup call. |
| SYN01-PAYLOAD | Outbox payload scope | Payload is the full snake_case row minus D1 server-set columns (`synced_at`, `unit_cost`, `commission_*`); decimals are invariant strings. The slice 3 push layer is responsible for any PostgREST casting and for never sending the local-only outbox row itself. | If PostgREST rejects string numerics, convert at the HTTP boundary, not by changing the stored payload. |
| SEC06-OUTBOX | Exact staff_private outbox payload (F44) | DECIDED: the queue carries exactly `staff_id`, `cnic`, `pin_hash`, `pin_failed_count`, `pin_locked_until`, `address`, `emergency_contact`, `updated_at`. Raw CNIC/hash are required server fields and remain only inside the SQLCipher DB/payload and the actor-authorised POST. `StaffPrivate`/`OutboxMessage` ToString and log interpolation never contain raw CNIC, PIN hash, or emergency-contact phone. Dead-letter/support/export/log projections must use redacted summaries, never payload dumps. | If slice 3 logs a payload or slices 4/8/10 export it raw, this becomes a sensitive-data leak; keep payload handling behind the encrypted queue/TLS boundary and test redaction at every new consumer. |
| SYN03-RECOVERY | Attempts/backoff on inflight reset (F45) | DECIDED: KEEP `attempts` and `next_attempt_at` when inflight becomes pending at Open; clear only stale `error_class`/`error_message`. A crash is not a fresh retry budget and must not shorten network backoff. Slice 3 must honor `next_attempt_at` for pending rows. | If reset clears either field, repeated crashes can avoid dependency dead-letter bounds or hot-loop network retries. |

## Slice-2 Iteration-4 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| FIN05-SALARY | Offline expected cash vs salary | DECIDED (ADR-002): `salary_payments` stays unreplicated. `LocalMirrors.TillExpected` always returns `IsEstimate=true`; same-PC cash salary/commission/bonus is subtracted through local-only `local_cash_payments(amount,paid_at,till_session_id,actor_staff_id,id)`, never outboxed. Live tests prove same-PC parity and pin a +1000 offline-estimate divergence for another PC's 1000 cash pay. Online and FIN-07 close use only authoritative server `till_expected`. | If slice 7 uses offline expected cash to close instead of the server value, remote cash pay creates a false variance; the UI must label ESTIMATE and refresh before close. Slice 8 must write the marker on this PC without pay kind/payee details. |
| ATT12-TZ | Offline attendance timezone | `LocalMirrors.Attendance` fails closed (NotSupportedException) when `app_state.timezone` is anything but `Asia/Karachi`, because Slice-1 `AttendanceMath` hardcodes +05:00. Seeded template is `Asia/Karachi`. | A salon operating in another timezone cannot use the offline attendance report until `AttendanceMath` is generalized; failing closed beats silently wrong hours. |
| BIL11-RESTORE | Counter vs reinstall-restore | BIL-11's "survives reinstall-restore" clause is only partially proven: the counter survives reopen/crash (committed before the number is handed out), but the restore-from-backup path (slice 11) must seed `bill_counter` from the highest existing `bill_no` of that prefix, not from 1. | If restore forgets to seed the counter, restored installations could re-issue numbers already used before the backup; slice 11 must add a restore test for this. |
| BIL11-ORDER | Number allocation vs checkout transaction (F39) | DECIDED (ADR-003): `Next` commits BEFORE `LocalWriteSession.Begin`; bill+outbox commit separately together. A failed/killed second transaction rolls back bill+outbox but burns the allocated number forever; SQLite nested allocation is invalid. | If a refactor rolls the counter back with checkout or allocates inside its transaction, it can reuse a number or fail with nested transactions; preserve the two-commit order and regression test. |
| FIN14-WILD | Dues search wildcards | The local dues search uses `Contains` (literal `%`/`_`), while SQL `customer_dues_list` uses `ilike`/`like` (wildcards). Names/phones contain neither character in practice. | If a user types `%` or `_` in search, local and server results can differ on those literal characters; the slice 6 UI should escape wildcards before calling either. |
| D1-PAYLOAD-SCOPE | D1 "clients never send unit_cost/commission_*" vs sql/02 | Master prompt D1 states clients never send `unit_cost`/`commission_*`, but in /sql/02 that is true ONLY for `bill_items` (server-set by trigger). `purchase_items.unit_cost` is client-supplied NOT NULL with no default. SQL wins: `OutboxPayload` strips those columns only on `BillItem`, keeps them on `PurchaseItem`. | If a future table adds a server-set cost/commission column, add a table-specific exclusion in `OutboxPayload` after matching the /sql/02 trigger - never blanket-strip. |

## Slice-3 Iteration-2 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| SYN05-BACKOFF | D4 retry bounds/jitter | Dependency retries are bounded at 3 send attempts because D4 specifies no number. Network/429/5xx are unlimited. Delay = min(5 min, exponential base 2,4,8... seconds × (1 + injected random sample/2)); the cap is applied after jitter. | If the owner requires a different dependency budget or jitter distribution, change the two constants/pure calculation and its deterministic tests together; crash recovery preserves the budget. |
| SYN05-LICENSE | Distinguishing license 403 from actor auth 403 | PostgREST emits the same 42501/RLS shape for both. The worker classifies 403 as license only when its replicated local `app_state` is locked/read-only or past those absolute timestamps; heartbeat/token refresh is the explicit resume boundary. A stale local state can temporarily classify a new server lock as actor auth until the next pull/heartbeat. | If local app_state is stale, the queue can pause an actor instead of the whole queue; data remains pending and idempotent, and the next heartbeat/pull corrects the state. No response-body guessing or PII is used. |

## Slice-3 Iteration-3 (3.2b) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| SYN05-RESOLVE-AUDIT | Dead-letter resolve note storage | DECIDED: the resolve note stays LOCAL-ONLY in the encrypted SQLite table `dead_letter_resolutions` (schema v4). Grep of /sql/02 found no client-writable place to queue it: `audit_log` (sql/02:892) is inserted only by a trigger (sql/02:1517), is owner-select-only (policy sql/02:2159), and is on the D4 NEVER-replicate list, so it cannot enter the outbox; inventing a server table/column is forbidden (master prompt 1.10/1.11). The audited record (outbox seq, named actor, mandatory note, resolved_at) therefore lives on the device and is covered by SQLCipher + backup/restore (slice 11 must include it in backups). | The resolution history is not visible on other PCs or in the owner's server-side audit trail; if a server-side record is later required, it needs a real schema change (SQL_CHANGE_REQUESTS), not a silent outbox hack. |
| SYN06-CURSOR-GAPS | D4 cursor/paging columns absent on three replicated tables | `/sql/02` gives `staff_branches` and `package_items` no timestamp or `id`; `staff_leaves` has only `created_at`. Relation tables use full keyset pulls ordered by their composite PK on every run; leaves use the append-only `created_at` cursor and `id`. `staff_private`/`staff_schedule` use their real natural keys as page tie-breakers. `till_sessions` uses `updated_at`, not only `synced_at`, so close/approve changes arrive. | A future SQL trigger/timestamp addition could make relation pulls incremental; until then they reprocess idempotently. No invented server identifier or local overwrite/delete is used. |
| SYN06-UNSENT-COMPOSITE | Outbox `record_id` is one Guid but some replicated PKs are composite/non-Guid | For pull protection, composite-key outbox rows use the FIRST EF/`/sql/02` primary-key component (`package_id` for package_items, `staff_id` for staff_branches/staff_schedule). A pending/inflight/dead row protects server rows sharing that first component, not the whole table. Non-Guid singleton tables (`app_state`, `salon_settings`) protect their one row table-wide. The protection snapshot is read inside BEGIN IMMEDIATE. | If a future composite outbox writer uses a different component, its local row could be overwritten; writers must use the documented first PK component. Conservative first-key protection may defer unrelated server edits for the same package/staff until the outbox row completes, but never loses local data. |

## Slice-3 Iteration-4 (3.4) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| SYN09-FIELDS | Fetched server row fields during id remap | DECIDED (ADR-006): only the server `id` is applied during the immediate remap; canonical non-key fields arrive through the existing parent-first pull/LWW rules. Applying all fetched fields can introduce a not-yet-pulled device FK and abort the merge. | Until the next pull, the remapped local master row can retain its local display fields. Server state is already canonical, dependants use the right id, and pull convergence is tested; no money/dues value depends on those display fields. |
| SYN09-DONE-OLD-ID | Prior successful outbox rows carrying the losing id | Assumed impossible for the same failed business-key insert, and guarded before any change: any done outbox payload/record/dependency containing that id aborts the remap for manual reconciliation. | If such a row exists, continuing could conceal a duplicate or corrupt dependency history. The guard makes that state visible without a partial remap rather than silently deleting history. |

## Slice-3 Iteration-5 (3.5) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| SYN05-UPDATE-DEPENDS-ON | PATCH of a locally-created row whose insert is not yet pushed | An update outbox row whose target row does not exist on the server yet gets HTTP 404 from PostgREST (no rows match the PATCH), which the existing 3.2 classifier maps to Validation → immediate dead letter (visible, never silently skipped). Inserts in the same situation receive 23503 → dependency → three bounded retries. DECIDED: the outbox writer must set `depends_on` to the record's own insert outbox row for updates of locally-created rows — the same contract inserts already follow; no new classification rule was added without a test, per owner instruction. | A caller that queues an update without `depends_on` for an unpushed local row dead-letters it on the first send; the row is visible on the dead-letter screen with the server message and can be retried after the insert lands, so nothing is lost silently. |
| SYN07-STATUS-COUNTS | `device_sync_status.pending_sync_count` meaning | DECIDED: `pending_sync_count` counts every UNSENT outbox row (pending + inflight + dead — none of them is on the server yet). The /sql/02 table has no separate dead column and inventing one is forbidden; `last_sync_at` is the latest of the caller-supplied last successful push/pull timestamps. Counts only: no business content, phone or CNIC ever leaves the device. | An owner reading the L6 query sees dead rows included in "unsent data", which is the intended reading; if a separate dead count is ever required it needs a real schema change (SQL_CHANGE_REQUESTS). |

## Slice-4 Iteration-3 (4.3) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| D11-ROLLOUT-HASH | D11 does not name a hash/byte order | SHA-256 of the UTF-8 `salons.code`, first four bytes interpreted big-endian unsigned, modulo 100; releases are ordered by `published_at DESC` and the newest row with `bucket < rollout_percent` wins. | A different client/admin rollout calculator would target different salons; use this exact documented algorithm everywhere and change it only with a versioned ADR. |
| D14-BACKUP-STATUS | `salon_health.last_backup_status` has no central CHECK | Accept only the `/sql/02 backup_log.status` values `success` and `failed`; timestamp and status must both be null or both be present. Reject timestamps more than five minutes in the future while permitting old backups. | If another backup state is later introduced, both the salon schema and heartbeat enum need an explicit additive contract change; no free client text is stored. |

## Slice-4 Iteration-4 (4.4) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| STF06-AUTH | Verifying the salon JWT without a salon JWT secret | ADR-007: salon PostgREST validates the caller JWT and `my_staff_id()` derives the active staff identity from `auth.uid()`; service-role then re-reads caller/target roles. Request-body role/CNIC are only comparisons, never authority. | A deployment that bypasses PostgREST signature verification would forge callers; production must keep the normal Supabase REST boundary and real-GoTrue verification remains pending. |
| STF06-AUDIT | Named-actor audit vs SEC-06 no personal telemetry | `error_logs.message` contains only outcome/count and verified `actor_staff_id`, which resolves to the named `staff.full_name`; unauthenticated calls say `unverified`. No name/email/CNIC/free text is copied. | If a UUID alone is deemed insufficient attribution, an additive audit schema with a staff actor column is needed; putting names in central telemetry would violate SEC-06. |
| STF06-PASSWORD | D3 first-login credential delivery | ADR-007 chooses a generated one-time temporary password returned only on creation; repeat = 409 and no credential. Slice 5 must force a password change at first online sign-in. | Until slice 5 implements forced change, the temporary password remains usable; real GoTrue password/email behaviour is not verified on the auth shim. |

## Slice-4 Iteration-4b (4.4b) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| ADM11-READONLY | Templates refusal for suspended/read-only device tokens | ADR-008: although the vendor-master fetch itself is read-only, a token past `read_only_after` (or suspended) gets 403 exactly like create-staff-login, because the fetch exists only to feed a catalogue import, which is a write. | A read-only salon cannot even browse the vendor list until payment; if the owner wants browsing allowed, drop only the `read_only_after` clause in `templates/mod.ts` (one line) and update ADR-008 plus the refusal test. |
| ADM11-PACKAGE-ITEMS | Package templates whose items reference inactive/absent service templates | Items are passed through as vendor data (only malformed entries are dropped); the vendor master is portal-controlled, so referential consistency is the portal's duty. The import client must skip or report items whose `service_template_id` was not imported. | An imported package could reference a service the salon did not import; the slice-5/6 import UI must surface that instead of creating a dangling local package. |

## Slice-4 Iteration-5 (4.5) Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| ADM13-SECOND | Second active support grant | ADR-009: refuse with 409 rather than extend. The real SQL has neither active-row uniqueness nor an extension rule. The PostgREST check/insert is not one transaction, so simultaneous isolates can both create same-owner, same-salon rows capped independently at 24 h; a transactional central RPC/advisory lock is requested for human review. | If strict singleton semantics under concurrency are mandatory, the reviewed RPC is required; the current function guarantees sequential refusal but cannot prove database-level singleton creation. |
| K12-CLIENT-READ | `schema_migrations` owner read | Choose no anon/authenticated read or write, which the task permits. Service role can select/insert; the migration runner owns the table. | If a salon UI later needs its schema version, add a reviewed owner-only policy rather than broad authenticated access. |

## Slice 5 Iteration 5.1 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| LIC01-FINGERPRINT | Stable desktop machine identifier | Use only the local Windows `MachineGuid`, prefixed with `SalonPOS-machine-fingerprint-v1\0` and SHA-256 hashed; raw values never enter activation state or HTTP. | If a salon replaces Windows or the MachineGuid, central treats it as a new device; replacement-PC recovery must use the normal revoke/new-prefix flow. |
| LIC01-ACTIVATION-EXPIRY | Fresh activation versus expired-token heartbeat | Activation refuses a newly returned token when local UTC is past `valid_until`; D2's separate heartbeat path may still accept an expired token for up to 60 days. | A severely wrong PC clock can block first activation instead of silently persisting a token that is already untrusted; correcting the clock retries safely under ADR-010. |
| LIC01-HARNESS | Desktop-to-hosted-Deno transport proof | ADR-001 has no real hosted Edge runtime. C# transport uses a strict fake HTTP handler plus the committed real Deno handler token; the real Deno handler and central PostgREST are separately gated by the 43-test suite. | A deployment-only HTTP/proxy difference remains unverified until human cloud testing; no production parity is claimed. |
| LIC01-TRANSPORT | Connection metadata authentication and response bound | LIC-02 signs only its enumerated license claims; D13 returns salon URL/anon key/logo separately. Non-loopback salon URLs must use HTTPS, making the configured central endpoint/TLS the response-authentication boundary. Responses are capped at 64 KiB before JSON parsing. | If deployment permits plain HTTP or an untrusted proxy, unsigned connection metadata could be redirected; production must keep HTTPS and trusted central configuration. |

## Slice 5 Iteration 5.2 Interpretation Notes
| ID | Area | Interpretation | Impact if Wrong |
|----|------|----------------|-----------------|
| LIC06-CLOCK-INIT | Distinguishing first run from deleted `max_seen_utc` | `InitializeAsync` is an activation-only operation. Startup and every later state evaluation call only `ObserveAsync`, which refuses a missing/corrupt file; therefore deletion never silently creates a new baseline. | If activation composition calls initialization on every startup, deletion protection is lost. 5.2b must wire initialization only into successful first activation and add a restart regression. |
| LIC06-CAP | 5.2 cap-first scope | Items 1/3/4/8 are delivered first. Scheduler, ViewModel idle orchestration, production drift/status composition (X3-7), and notice/banner data move intact to 5.2b; no completion is claimed for them. | Treating 5.2 as the full heartbeat/licensing iteration would overstate SYN-07/LIC-05/LIC-09 and leave the app without its scheduler. |
