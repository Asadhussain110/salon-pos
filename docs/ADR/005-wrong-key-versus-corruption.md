# ADR-005: Distinguishing a wrong key from database corruption

## Status
Accepted (slice-2 remediation D, R8-1/F40 second clause, 2026-11-22)

## Context

`LocalDatabase.Open` applies the SQLCipher key with `PRAGMA key` (which accepts any well-formed key without verifying it) and then performs its first keyed read of the database. The independent re-check of slice 2 (R8-1) found that when the protected key file exists and is well-formed but belongs to a different database — the wrong backup restored, or the key file replaced by AV/OneDrive/housekeeping — the failure surfaced as a raw `SqliteException: SQLite Error 26: 'file is not a database'`:

- indistinguishable from corruption,
- carrying no recovery instruction, and
- inviting the destructive "fix" of deleting the database.

This was the second clause of the original F40 finding ("a mismatch needs its own error type"); only the missing-key clause had been implemented.

## Decision

1. **Translation point.** The first keyed read (`SELECT count(*) FROM sqlite_schema`, immediately after `PRAGMA key` and before `PRAGMA cipher_version`, WAL, `quick_check`, and the schema upgrade) is wrapped in a catch for `SqliteException` error 26 and translated to `LocalDatabaseKeyMismatchException` with the message *"Local database key does not match the database; restore the matching key or a backup. No file was changed."* No other read is wrapped.

2. **Wrong key vs corruption.** The two failure classes are separated by WHERE they fail, not by cryptography:
   - A key that does not decrypt the database fails the **first keyed read** with SQLite 26, before `quick_check` ever runs → `LocalDatabaseKeyMismatchException`.
   - Genuine page/index corruption with the **correct** key passes the first read (the pages needed for the schema read decrypt and parse) and fails `PRAGMA quick_check` → `LocalDatabaseIntegrityException` ("quick_check failed; do not open or write this database"), pinned by `SEC03_Startup_Quick_Check_Fails_Closed_On_Index_Corruption`.

3. **Failure path contract.** On the mismatch the connection is disposed, nothing is written: the database file is byte-identical, the (wrong) key file is left exactly as found, no temp files are created, and neither the message nor the inner exception contains key material in raw or protected form. Restoring the original protected key reopens the database with data intact (`SEC03_R8_WrongKey_TypedError_OriginalKeyStillOpens`).

## Limit

SQLCipher cannot cryptographically distinguish "wrong key" from "the database header is damaged in a way that breaks decryption" — both surface as SQLite 26 at the first keyed read. The typed error therefore means **"the key does not match the database, or the header is damaged"**, and the recovery instruction deliberately covers both ("restore the matching key **or a backup**"). Corruption that preserves header decryption (the realistic page/index case) is still reported by `quick_check` as an integrity failure with its own message.

## Consequences

- The R8-1 incident shape now produces an operator-actionable, typed, side-effect-free error; F40 is fully closed (missing-key and mismatch clauses both implemented and tested).
- The wrong-key error must never be used programmatically to conclude the DATABASE is bad — only that the key/database pair does not work together.
- Slice 11 (backup/restore) should surface this exception distinctly in the restore UI, since restoring a backup brings back a matching key+DB pair.
