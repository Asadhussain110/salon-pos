# DEPENDENCIES.md
# name, version, licence, why, alternative rejected

## .NET (desktop)

| Package | Version | License | Why | Alternative Rejected |
|---------|---------|---------|-----|---------------------|
| BCrypt.Net-Next | 4.2.0 | MIT | Verify cached pgcrypto/bcrypt staff PINs offline with the library's constant-time comparison (D3/SEC-04; net10.0 target restored) | Home-grown bcrypt/constant-time comparison (unsafe); server-only verification (not offline) |
| NSec.Cryptography | 26.4.0 | MIT | Ed25519 signing for license tokens; .NET has no built-in Ed25519 (restore + runtime smoke verified, net10.0) | BouncyCastle (larger, older API) |
| Velopack | 1.2.161 | MIT | Delta updates, free, D11 preference (restore + runtime smoke verified) | MSIX (requires Store/cert, no delta) |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | MIT | Argon2id for backup encryption (D10) (restore + runtime smoke verified; NSec 26 also ships Argon2id - qualify usages) | PBKDF2-HMAC-SHA256 (weaker, fallback) |
| Microsoft.EntityFrameworkCore.Sqlite.Core | 10.0.3 | MIT | EF Core net10.0 provider, deliberately without the unencrypted SQLite bundle (restore verified) | Full Sqlite metapackage (conflicting native sqlite3 provider) |
| SQLitePCLRaw.bundle_e_sqlcipher | 2.1.11 | MIT wrapper; bundled SQLCipher BSD-3-Clause | Actual SQLCipher database encryption for EF Core SQLite (restore + runtime `PRAGMA cipher_version` verified) | System.Data.SQLite (no SQLCipher); bundle_e_sqlite3 (not encrypted) |
| System.Security.Cryptography.ProtectedData | 10.0.3 | MIT | Windows CurrentUser DPAPI for local DB keys/tokens behind an interface (restore verified; runtime proof recorded in TEST_EVIDENCE) | Plaintext key files or custom home-grown encryption (forbidden) |
| CommunityToolkit.Mvvm | Latest | MIT | MVVM for ViewModels | Prism (heavier) |
| Microsoft.Extensions.DependencyInjection | Latest | MIT | DI container | Autofac (heavier) |
| Microsoft.Extensions.Logging | Latest | MIT | Structured logging | Serilog (additional dep) |
| Polly | Latest | MIT | Retry policies for sync | Custom (reinventing) |
| FluentAssertions | Latest | Apache-2.0 | Readable test assertions | xUnit built-in (less readable) |
| xunit | Latest | Apache-2.0 | Unit testing framework | NUnit (preference) |
| FsCheck.Xunit | 3.6.0 | BSD-3 | Property-based testing for money math vs real SQL CHECK constraints (Fluent API: Prop.ForAll(Gen->ToArbitrary())) | Example-based tests only (cannot cover the input space) |
| Npgsql | 10.0.3 | PostgreSQL | Direct ADO.NET access to the local salon DB for SQL CHECK-constraint parity property tests (BEGIN..ROLLBACK) | EF Core for tests (adds unnecessary layer); PostgREST (cannot express the CHECK parity assert) |
| Bogus | Latest | MIT | Test data generation | AutoFixture (heavier) |

## Flutter (mobile)

| Package | Version | License | Why | Alternative Rejected |
|---------|---------|---------|-----|---------------------|
| supabase_flutter | Latest | MIT | Supabase client for Flutter | http + manual JWT (reinventing) |
| flutter_secure_storage | Latest | MIT | Encrypted local storage for tokens | shared_preferences (not encrypted) |
| crypto | Latest | BSD-3 | Hashing for device fingerprint | pointycastle (heavier) |
| intl | Latest | BSD-3 | PKR formatting, date formatting | Custom (error-prone) |
| uuid | Latest | MIT | UUIDv7 generation | Custom (error-prone) |
| freezed_annotation / json_serializable | Latest | MIT | Immutable models, JSON | Manual (boilerplate) |

## Next.js (admin portal)

| Package | Version | License | Why | Alternative Rejected |
|---------|---------|---------|-----|---------------------|
| @supabase/supabase-js | Latest | MIT | Supabase client | PostgREST direct (reinventing) |
| otplib | Latest | MIT | TOTP for MFA | speakeasy (unmaintained) |
| zod | Latest | MIT | Schema validation | Yup (slower) |
| react-hook-form | Latest | MIT | Form handling | Formik (heavier) |
| @tanstack/react-table | Latest | MIT | Data tables | Material UI Table (less flexible) |
| recharts | Latest | MIT | Charts for dashboard | Chart.js (wrapper needed) |

## Deno (Edge Functions)

| Package | Version | License | Why | Alternative Rejected |
|---------|---------|---------|-----|---------------------|
| @supabase/supabase-js | Latest | MIT | Supabase client | Native fetch (reinventing) |
| Deno Web Crypto API (Deno runtime) | 2.9.8 | MIT (Deno runtime); Web Crypto standard | Ed25519 license tokens and AES-256-GCM salon-secret envelopes without shipping a third-party crypto package (runtime tests verified) | jsr:@std/crypto (unnecessary dependency; current runtime provides both primitives) |

## Notes
- All dependencies are free/open-source
- Versions pinned at first use (see harness/toolchain notes below)
- Run `dotnet list package --vulnerable` / `npm audit` / `flutter pub outdated` regularly

## Toolchain (dev machine, not shipped)

| Tool | Version | License | Why | Alternative Rejected |
|------|---------|---------|-----|---------------------|
| graphify (pip) | latest (pip) | MIT | Codebase knowledge graph for navigation (graphify-out/, gitignored; NEVER evidence) | Manual grep of /sql (slow) |
| PostgREST (Windows) | 16.6 | MIT | Local API over Postgres for RLS tests (ADR-001) | Docker Supabase (no Docker) |
| Postgres 18.4 (Windows) | 18.4 | PostgreSQL licence | Real RLS execution, two clusters 5432/5433 (spec said 16 - deviation documented) | SQLite (no RLS/PostgREST) |
| pefile (pip, one-off) | latest | MIT | Diagnosed PostgREST missing DLLs | None (diagnostic only) |
