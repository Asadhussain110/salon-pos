# BUDGET_AMENDMENT.md

Dated amendments to the iteration budget in `/docs/MASTER_PROMPT.md` §4.3 / §4.4.
The master prompt is the governing law and is hash-pinned in `sql/SHA256SUMS`; it is
never edited silently. Every amendment here is owner-authorized, dated, and accompanied
by a deliberate hash-gate re-pin in its own commit.

---

## Amendment 1 — 2026-12-08 — iteration cap 100 → 250

**Status:** ACTIVE
**Authorized by:** the project owner, in session on 2026-12-08
**Files touched:** `docs/MASTER_PROMPT.md` (2 lines), `sql/SHA256SUMS` (1 line),
`docs/PROGRESS.md` (budget + estimates), `.gitattributes` (new, LF pin), and `AGENTS.md`
(governing-law note — that file is git-ignored, so this document is the durable record)

### What changed

| Location | Before | After |
|---|---|---|
| `MASTER_PROMPT.md` §4.3 `BUDGET` | "hard limit of **100** total iterations" | "hard limit of **250** total iterations" + pointer to this file |
| `MASTER_PROMPT.md` §4.4 final report | "Iterations used: N of **100**" | "Iterations used: N of **250**" |

No other requirement, design note, gate, severity rule, test obligation or exit
condition was changed. §4.1 slice exit, §4.2 gates G1–G12, §4.3 STALL/RISK and the
"never mark COMPLETE to end the loop" rule are untouched.

### Why

- **Measured burn:** 45 iterations were used to finish slices 0–4 and reach slice 5
  iteration 5.5 (5 of 15 slices, ~9 iterations per slice). Slice 4 alone took 14.
- **The old forward estimate was already over cap:** 45 used + 56 estimated remaining
  = 101/100. The prior plan therefore required the owner to *merge or remove* a later
  iteration before the cap was reached, i.e. to weaken planned work to fit a number.
- **Slices 6–14 are the bulk of the register:** checkout/hardware (BIL-*), till
  (FIN-01…08), money screens (FIN-09…17), staff/attendance (STF-*, ATT-*), owner
  reports (REP-*), backup/update (BAK-*), admin portal (ADM-*), mobile (MOB-*),
  hardening + E1–E8. They are materially larger than slices 0–5, not smaller.
- **Owner's judgment:** at the current pace the remaining slices need "well over 100
  more iterations". A 100 cap stopped the loop mid-project and forced a final report
  of unfinished work; 250 keeps verification funded instead of cutting scope.

### Planning envelope (owner-directed, not a measurement)

| Remaining work | Planning iterations |
|---|---|
| Slice 5 remainder (5.5b + close-out) | 3 |
| 6 checkout / sharing / printing / drawer / barcode / hardware | 18 |
| 7 till | 10 |
| 8 money screens | 18 |
| 9 staff, commission rules, attendance | 14 |
| 10 owner reports + export | 10 |
| 11 backup/restore + auto-update client | 12 |
| 12 admin portal | 16 |
| 13 mobile app | 12 |
| 14 hardening, E1–E8, installer, docs, final regression | 14 |
| Regression passes, defect remediation, re-verification | 25 |
| **Total remaining** | **≈152** |

Projected total ≈ 45 used + 152 = **≈197 of 250**, leaving ≈53 iterations of headroom.
These per-slice figures are planning numbers, deliberately generous because the prior
56-iteration estimate proved too low. They are not commitments and they do not
authorize padding: an iteration still has to do real, verified work. If the measured
projection approaches 250, the loop stops for a *further dated amendment* — it never
continues past the cap and never silently reinterprets it.

### What this amendment does NOT do

- It does not raise the per-iteration size cap (~800 changed lines; slice-specific
  350/400 line caps stay as recorded in `CRITIC_LOG.md`).
- It does not skip, weaken or delete any test, gate, critic pass or evidence step.
- It does not make 250 a target or a deadline. 250 is a stopping ceiling; finishing
  earlier with all gates green is the desired outcome.
- It does not retroactively change historical log entries: `CRITIC_LOG.md` /
  `TEST_EVIDENCE.md` entries that say "x/100" are accurate for the date they were
  written. `PROGRESS.md` carries the live budget line.

### Hash-gate re-pin

`docs/MASTER_PROMPT.md` is pinned in `sql/SHA256SUMS`; the gate
`tools/check_sql_hashes.ps1` fails closed if a pinned file or a pinned entry is
missing. This amendment was applied in two commits on purpose:

1. **Content commit** — this file, the two master-prompt lines, `AGENTS.md`,
   `PROGRESS.md`. At the end of this commit the gate is intentionally RED, because
   the pinned hash no longer matches the amended text. That failure is the gate
   doing its job.
2. **Gate commit** — `sql/SHA256SUMS` re-pinned, plus a `.gitattributes` rule
   (`text eol=lf`) that keeps the five pinned files LF on every checkout so a Windows
   `core.autocrlf=true` checkout cannot rewrite line endings and produce a false hash
   mismatch. At the end of this commit `tools/check_sql_hashes.ps1` is GREEN again.

| Field | Value |
|---|---|
| File | `docs/MASTER_PROMPT.md` |
| Old SHA-256 | `7f973808dbbee3925e0e0dc966d739327263126d046375ecf90703c3fd2239b5` |
| New SHA-256 | `56b43ef42c190131c1aa5cbb5987f10e9aa43e73a1d6dfd4fc535eab5b6c6b35` |
| Git blob at `12f949e` verified | yes — blob bytes hashed to the old value |
| Gate command | `& .\tools\check_sql_hashes.ps1` |
| Evidence | `docs/TEST_EVIDENCE.md`, "Budget amendment (2026-12-08)" |

### Future amendments

Repeat this file's shape: new dated section (never rewrite an old one), describe the
before/after and the measured reason, edit the master prompt deliberately, then re-pin
`sql/SHA256SUMS` in its own commit and record both hash-gate runs in
`TEST_EVIDENCE.md`. Never edit the master prompt or its hash without a section here.
