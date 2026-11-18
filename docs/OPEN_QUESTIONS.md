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
