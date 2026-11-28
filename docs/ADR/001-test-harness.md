# ADR-001: Test Harness Architecture

## Status
Accepted

## Context
The Salon POS system requires two separate Supabase projects (Central + per Salon) with separate Auth (GoTrue) instances. The development environment lacks Docker, making `supabase start` unavailable. We need a local test harness that:
1. Runs real Postgres with real RLS policies
2. Provides two isolated databases (Central on 5432, Salon on 5433)
3. Runs PostgREST on 3000/3001 for API access
4. Supports authentication for RLS testing

## Decision
Use **native Postgres 16 + PostgREST on Windows** with an **Auth Shim** loaded before the SQL schemas.

### Architecture
```
┌─────────────────────────────────────────────────────────────┐
│                    Windows Host                             │
├─────────────────────┬───────────────────────────────────────┤
│  Central DB (5432)  │  Salon DB (5433)                      │
│  PostgREST (3000)   │  PostgREST (3001)                     │
├─────────────────────┴───────────────────────────────────────┤
│  Auth Shim (SQL) - loaded in BOTH databases                 │
│  - Creates auth schema, auth.users, roles                   │
│  - Implements auth.uid(), auth.jwt(), auth.role()           │
│  - Reads JWT from request.jwt.claims (PostgREST)            │
└─────────────────────────────────────────────────────────────┘
```

### Auth Shim (`tools/harness/supabase_shim.sql`)
The shim provides minimal Supabase Auth compatibility:
- `auth` schema with `users` table
- Roles: `anon`, `authenticated`, `service_role`, `authenticator`
- Functions: `auth.uid()`, `auth.jwt()`, `auth.role()`
- JWT claims read from `current_setting('request.jwt.claims', true)` (set by PostgREST)
- Extension stubs: `pgcrypto` (gen_random_uuid, digest, crypt), `btree_gist`

### PostgREST Configuration
Two instances with different `PGRST_DB_URI` and `PGRST_JWT_SECRET`:
- Central: `postgres://authenticator:<fill-in-.env>@localhost:5432/central`
- Salon: `postgres://authenticator:<fill-in-.env>@localhost:5433/salon`
- JWT secret shared for token signing (value lives in git-ignored `.env`; the shim's
  `test_jwt()` uses the same secret — test-only, must never ship to real Supabase)

### Test Authentication
Tests obtain JWTs by:
1. Inserting test user into `auth.users` with known ID
2. Generating JWT with `role`, `staff_id`, `branch_id` claims
3. Using token in `Authorization: Bearer` header for PostgREST requests

RLS policies execute in Postgres and see `auth.uid()` from the JWT.

## Consequences

### Positive
- Real Postgres RLS execution (no mock)
- Real PostgREST behavior (pagination, filtering, on_conflict)
- No Docker dependency
- Fast startup (~2 seconds per DB)
- Two truly isolated databases matching production architecture

### Negative / Limitations
| Limitation | Impact | Mitigation |
|------------|--------|------------|
| No real GoTrue | Password flow, refresh rotation, MFA, email confirm not testable | Mark gates "not verified on real GoTrue"; test RLS only |
| No real Edge Functions | activate, heartbeat, templates, create-staff-login, support-grant not testable locally | Test EF logic in Deno unit tests; integration test against real Supabase in CI |
| No Realtime | Not used in current spec | N/A |
| Auth.shim is simplified | May miss edge cases in GoTrue JWT format | Validate JWT claims match Supabase format |

### Gates Affected
- SEC-02 (RLS matrix): **VERIFIED** - real RLS in Postgres
- STF-06 (create-staff-login): **PARTIAL** - Deno handler + SQL auth shim/link paths tested; real GoTrue admin API not verified
- LIC-01 (activation): **PARTIAL** - Deno handler + real central PostgREST tested; deployed Edge runtime not verified
- ADM-03 (onboarding): **PARTIAL** - requires real GoTrue user creation

## Implementation Notes
1. Install Postgres 18 Windows binaries (EDB; 16 not installed - 18 is a documented deviation)
2. Install PostgREST Windows binary (v16.6 portable) + copy libpq/libssl-3-x64/libcrypto-3-x64/libintl-9
   DLLs from the Postgres bin dir next to postgrest.exe (else 0xC0000135)
3. Bootstrap with `tools/harness/setup_harness.ps1` (idempotent: creates harness cluster on 5433 with
   trust auth, databases, loads shim -> 01/02, seed, writes PostgREST configs, starts both instances)
4. The central cluster's pg_hba.conf carries two loopback `trust` lines (127.0.0.1/32, ::1/128,
   marked "SALON POS TEST HARNESS", revertible by deleting them)
5. Run migration 000_schema_migrations.sql on both - **migration 000 is authored in slice 4**, so this
   step is deferred until then
6. Insert seed fixtures via SQL script (already done by setup_harness.ps1)
7. Start PostgREST instances (already done by setup_harness.ps1)
8. Verify: run `tools/harness/test_rls.ps1` (14 checks through the real PostgREST)
9. Run **one test run at a time**: close other agent sessions and never run Deno/.NET suites concurrently,
   because the two databases and fixture rows are shared. Setup harness BOM fail-fast covers both
   `tools/harness/*.sql` and `sql/migrations/*.sql`; any BOM-strip copy uses a GUID name and is deleted in `finally`.

## Alternatives Considered
| Alternative | Rejected Because |
|-------------|------------------|
| Supabase CLI + Docker | Docker not available |
| Single DB with schema separation | Violates "separate projects" architecture; RLS would not match |
| Full GoTrue mock in Node | Complex; Postgres RLS still needs real auth.uid() |
| SQLite for tests | No RLS, no PostgREST, different SQL dialect |

## Verification (2026-11-18, see TEST_EVIDENCE.md)
- [x] Both Postgres instances start and accept connections (5432 service + 5433 harness cluster)
- [x] Both PostgREST instances respond to `/` health check (HTTP 200 on :3000 and :3001)
- [x] 01_admin_control.sql loads on central with 0 errors (ON_ERROR_STOP=1)
- [x] 02_salon_template.sql loads on salon with 0 errors (ON_ERROR_STOP=1)
- [x] RLS test: helper JWT can read own branch bills, cannot read other branch
- [x] RLS test: owner JWT can read all branches
- [x] Seed fixtures queryable via PostgREST with correct JWT (test_rls.ps1 14/14)
