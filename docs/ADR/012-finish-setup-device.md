# ADR-012: Finish-setup device registration and main-till ownership

## Status
Accepted (slice 5, iteration 5.5)

## Decision
`FinishSetupService` is a desktop-only D13 operation for an active owner or manager. A manager may choose only a branch assigned in `staff_branches`; the owner may choose any active branch. This mirrors the `devices_insert` RLS policy (`is_mgr()`, `can_write()`, `can_access_branch`). Mobile apps have no implementation of this service and never create salon `devices` rows.

1. The service loads the DPAPI-protected activation state and uses its central `device_id` as `devices.id`; the salon row uses `platform='windows'`. It never accepts a caller-supplied id or prefix.
2. Prefixes are unique across the whole salon because `/sql/02` declares `devices.bill_prefix` globally unique. `D1`, `D2`, ... are suggested from all local device rows, including revoked rows; a collision therefore picks the next free prefix. The view model's suggestion is only a preview: `CompleteAsync` recomputes it inside `BEGIN IMMEDIATE` and the server unique constraint remains the final race guard.
3. The device row and its `insert` outbox row commit in one `LocalWriteSession` (SYN-01). The insert uses the normal sequence-ordered outbox path, so an earlier queued branch insert is pushed first and the device exists before any later bill/till rows that reference it. No business record is created by finish setup.
4. **One main till per branch:** if a different non-revoked device in the branch already has `is_main_till_pc`, a request for main till is rejected with a fixed message. The service never silently demotes the existing till. The SQL filtered unique index `devices_one_main_till_per_branch` is the cross-PC race backstop; the losing queued row can become a visible dead letter rather than silently creating two main tills.
5. After commit, `DeviceIdentityStore.Activate` reads the newly inserted local device row and writes the local-only `local_device` singleton; `GetRequired` continues to fail closed on missing/revoked/mismatched rows (F30 rechecked). A crash between the two steps leaves a valid device row and outbox insert, never a false activated identity.

## Consequences
The desktop can finish setup offline after activation because the only inputs are the local activation store and replicated local tables. Server rejection remains visible through the normal dead-letter path. Branding/feature-flag presentation is separately scoped to 5.5b.