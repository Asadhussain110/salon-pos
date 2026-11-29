# AGENTS.md — Salon POS (multi-session project)

This is a **multi-session** project: 3 apps, Edge Functions, 15 slices, ~100 requirement IDs.
A fresh session remembers nothing; the repo files carry all state.

**GOVERNING LAW:** `/docs/MASTER_PROMPT.md` governs every step of every session. On any
conflict between this file, any other doc, and the master prompt — **the master prompt wins**.
`docs/MASTER_PROMPT.md` is hash-locked in `sql/SHA256SUMS`; never edit it.

## SESSION START (mandatory, in order)

1. Read `/docs/PROGRESS.md` (slice table + **NEXT ACTION** line).
2. Read `/docs/CRITIC_LOG.md` (open findings).
3. Read only the master-prompt sections the current step needs:
   - Always: `1.10` (hard rules), `1.11` (missing info), `2.4` (the loop).
   - Coding a slice: its REQ rows (`1.6`), relevant `D#` (`1.7`), `K#` (`1.8`).
   - Critiquing: section `3`. Exiting: `4.1` / `4.2` / `4.4`.
4. Use `/docs/CONTRACT.md` and graphify (`graphify-out/`) instead of re-reading `/sql/01..04`.
   Query graphify before grepping or re-reading big files.
5. State in one line: `Slice N, iteration M, STEP X of the loop.`

## PER-STEP RULE (every iteration)

Run the full loop `PLAN → GENERATE → VERIFY → CRITIQUE → REFINE → RECORD` (master prompt 2.4).
- Never skip VERIFY or CRITIQUE.
- Evidence only: real command output pasted into `/docs/TEST_EVIDENCE.md`. "It should work" is not evidence.
- Tools that must run each iteration: `tools/trace.py`, `tools/scan_secrets.ps1`, `tools/check_sql_hashes.ps1`.

## HARD RULES (master prompt 1.10 — always in force)

- Never edit `/sql/01..04` or `/docs/MASTER_PROMPT.md`.
- Never lower, skip or delete a test to make a build pass.
- No secrets in repo or clients. `.env*` is git-ignored; only `.env.example` is committed.
- Never touch real Supabase, Google, WhatsApp or production credentials. Local stack only.
- Desktop is .NET 10 only: do not change `desktop/global.json` or `Directory.Build.props`
  target frameworks (projects must not override the framework except Salon.App → net10.0-windows).
- One slice at a time; stop at the slice tag and report. Do not start the next slice
  unless `/docs/PROGRESS.md` says it is approved.
- Size every iteration to finish inside one session (~800 changed lines).
  If context is running out: stop, run SESSION END, commit. A clean handoff beats a half-finished change.

## SESSION END (mandatory — commit after every green test run)

1. Update `/docs/PROGRESS.md`: slice table, iteration counter, trace.py output,
   open-defect counts by severity, and a precise **NEXT ACTION** (exact file/test/step to do first),
   plus the graphify commands and the "how to resume" paragraph.
2. Update `/docs/CRITIC_LOG.md` and `/docs/REQUIREMENTS.md` statuses.
3. Rebuild the graphify graph (see PROGRESS.md for the exact command).
4. `git commit -m "slice-N iter-M: summary"`; tag `slice-N-done` only when master prompt 4.1 is fully met.

## Toolchain notes (Windows, PowerShell 5.1)

- Use `tools/*.ps1` scripts (no Git Bash assumed). Full output into TEST_EVIDENCE.md.
- Test harness: two native Postgres 16 DBs + two PostgREST instances + mock JWTs (ADR-001).
  NOT real GoTrue — never claim production parity.
- Run the UI (WPF) where possible; anything not run must be listed "not verified".
- Deno functions: run `& .\tools\test_functions.ps1` from the repo root. Run **one test run at a time**;
  close other agent sessions first and never run Deno/.NET suites concurrently (shared fixture databases).
  The script preflights both
  PostgREST ports, resolves `SALON_HARNESS_PSQL` (or PostgreSQL 18/`Get-Command psql` exactly like
  the harness), and grants `--allow-net`, `--allow-env`, `--allow-read`, plus `--allow-run` only to
  that resolved binary. A bare `deno test` is not the supported test command.

Never run git push or change remotes; the owner pushes.
