# TEST_EVIDENCE.md
# Command outputs for each verification step

## Slice 0, Iteration 1

### Toolchain Verification
```
dotnet --version
> 10.0.400

flutter --version
> Flutter 3.47.2 • channel stable

node -v
> v24.13.1

npm -v
> 11.8.0

python --version
> Python 3.13.2

deno --version
> deno 2.9.8 (stable, release, x86_64-pc-windows-msvc)
> v8 15.0.245.2-rusty
> typescript 6.0.3

git --version
> git version 2.56.0.windows.4

docker --version
> NOT INSTALLED

supabase --version
> NOT INSTALLED
```

### Git Init
```
git init
git add .gitignore .env.example
git commit -m "chore: git init + ignore"
> Initialized empty Git repository in C:/Users/Asad/Salon POS/.git/
> [master (root-commit) 9a831eb] chore: git init + ignore
>  2 files changed, 112 insertions(+)
```

### SHA256SUMS Creation
```
Get-FileHash sql\01_admin_control.sql, sql\02_salon_template.sql, sql\03_admin_queries.sql, sql\04_salon_queries.sql -Algorithm SHA256
> Hash                                                             Path
> ----                                                             ----
> 5CDEB64A820DD5BFED7EE5D7163C1DB1007123F5A47031B956622E0D6F92A2AE  sql\01_admin_control.sql
> 2704384E34D365C9089649C173FCC4055F2DAD6F4275AC3ABAECAF739CD5FA4A  sql\02_salon_template.sql
> 4B80A11FF4DD16573B80062FDFCE0B4A95636F3AA5C3BD062DBC29559C8ED042  sql\03_admin_queries.sql
> 148E1407AE1AC9FBCD4FE95C0EE523E20E05FD15DD54A5E55701AC27321FF3D5  sql\04_salon_queries.sql
```

### check_sql_hashes.ps1
```
powershell -File tools\check_sql_hashes.ps1
> OK: 01_admin_control.sql
> OK: 02_salon_template.sql
> OK: 03_admin_queries.sql
> OK: 04_salon_queries.sql
> All SQL file hashes verified.
```

### trace.py (before REQUIREMENTS.md)
```
python tools\trace.py
> ERROR: docs\REQUIREMENTS.md not found
> No REQ IDs found in REQUIREMENTS.md
```

### scan_secrets.ps1
```
powershell -File tools\scan_secrets.ps1
> Secret scan PASSED - no secrets found
```
NOTE: the stub was replaced in iteration 1; current output format below.

### build_salon_sql.py (no migrations yet)
```
python tools\build_salon_sql.py
> Built: sql/build/02_salon_template.full.sql
> Migrations included: []
```
NOTE: sql/build/ is transient (gitignored) output, not evidence.

---

## Slice 0, Iteration 1 (2026-11-18) — Test Harness + RLS Proof + Hello-Worlds

### Harness bootstrap (Postgres 18.4 native; ADR-001)
```
CREATE DATABASE central;
CREATE DATABASE salon;   (cluster in %LOCALAPPDATA%\salon-harness\salon-db, port 5433, trust auth)
psql -v ON_ERROR_STOP=1 -f tools\harness\supabase_shim.sql     (central + salon) -> exit 0, ends "GRANT/SET"
psql -v ON_ERROR_STOP=1 -f sql\01_admin_control.sql (central)   -> exit 0, ends "INSERT 0 3"
psql -v ON_ERROR_STOP=1 -f sql\02_salon_template.sql (salon)    -> exit 0, ends "INSERT 0 1" x2
```
pg_hba note: loopback trust lines added to central cluster's pg_hba.conf
(127.0.0.1/32 + ::1/128, marked "SALON POS TEST HARNESS", revertible by deleting 2 lines);
salon cluster is trust by initdb. Verified empirically: wrong-password connect succeeds -> trust active.

### PostgREST 16.6 (Windows)
```
& %LOCALAPPDATA%\salon-harness\pgrst\postgrest.exe --version
> PostgREST 16.6
DLL requirements discovered (copied next to exe): libpq.dll, libssl-3-x64.dll,
libcrypto-3-x64.dll (from Postgres 18 bin), libintl-9.dll  (exit 0xC0000135 without them)
Health checks:
central / : HTTP 200
salon / : HTTP 200
```

### Seed fixtures (tools/harness/seed_salon.sql)
```
seed counts:
 branches | staff | staff_branches | staff_private | devices | customers | services | products
        2 |     6 |              6 |             6 |       2 |         3 |        2 |        2
```

### RLS proof (tools/harness/test_rls.ps1, real PostgREST :3001)
```
Test                                       Expected Actual Pass Detail
owner sees 2 branches                             2      2 PASS HTTP 200
owner sees 6 staff                                6      6 PASS HTTP 200
owner sees 6 staff_private                        6      6 PASS HTTP 200
owner sees 3 bills (all)                          3      3 PASS HTTP 200
mgrA sees all 6 staff_branches                    6      6 PASS HTTP 200
mgrB sees only Gulberg bill                       1      1 PASS HTTP 200
helper1 sees 1 branch (Main)                      1      1 PASS HTTP 200
helper1 sees 2 Main bills only                    2      2 PASS HTTP 200
helper1 sees own mapping only                     1      1 PASS HTTP 200
helper1 sees 0 journal_entries                    0      0 PASS HTTP 200
helper1 sees 0 staff_private                      0      0 PASS HTTP 200
helper1 POST commission_rules denied (403)      403    403 PASS
helper1 POST customers allowed (201)            201    201 PASS
anon sees 0 bills                                 0      0 PASS HTTP 401
SUMMARY: 14 passed, 0 failed
Cleanup (idempotent, run twice):
   bills_left | customers_left | devices_left | journal_rows_left | fixture_audit_left
           0 |              3 |            2 |                 0 |                  0
```
Incidental JWT proofs: bad/empty bearer -> 401; python-built valid HS256 token -> 200.
Bug fixed en route: pg encode('base64') wraps at 76 chars (RFC 2045) -> shim test_jwt
strips \r\n; PS line-joining hid this until verified via python.

### scan_secrets.ps1 (real implementation, 15 rules)
```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\scan_secrets.ps1
> SECRET SCAN: clean (366 files scanned, 15 rules)
> exit=0
Adversarial: planted aws key + secret + github token ->
> SECRET SCAN: 3 finding(s)  (AWS access key / Assigned credential / GitHub token) -> exit 1
after removal -> clean, exit 0
Known tradeoff: allowlist value-level; AWS docs example key (contains "EXAMPLE") suppressed.
```

### trace.py
```
python tools\trace.py
> Found 131 requirement IDs ... FAIL: 131 requirement(s) not covered by any test  -> exit 1
> (0 covered is EXPECTED for slice 0 and must not fail the slice)
Adversarial: appended ZZZ-99 -> "ZZZ-99: UNCOVERED" + FAIL list, exit 1;
planted desktop\Salon.Tests\TraceAdversarial.cs containing "SEC-02" -> "SEC-02: AUTO test"
proves both detection paths; both reverted afterwards.
```

### check_sql_hashes.ps1 (fail-closed)
```
> OK: sql/01..04 + docs/MASTER_PROMPT.md -> exit 0
Adversarial: removed 02 line from SHA256SUMS ->
> SHA256SUMS is missing required entries (fail-closed): sql/02_salon_template.sql -> exit 1
restored -> exit 0
```

### Hello-world builds
```
desktop: dotnet build  (Salon.slnx, 7 projects)
> Salon.Core/Data/Sync/Services/ViewModels(net10.0-windows)/App(net10.0-windows WPF)/Tests
> Build succeeded. 0 Warning(s). 0 Error(s).
dotnet test
> Passed! - Failed: 0, Passed: 1, Skipped: 0, Total: 1 - Salon.Tests.dll (net10.0)

mobile: flutter create (org com.salonpos, project salon_mobile); flutter analyze
> No issues found! (ran in 58.0s)

admin: create-next-app (ts, app router, --src-dir so TEST_DIRS admin/src holds code); npm run build
> Route (app): / + /_not-found - prerendered as static content

functions: supabase\functions\hello.ts
deno check supabase\functions\hello.ts
> Check supabase/functions/hello.ts   (exit 0)
```

### Package verification (net10.0, runtime smoke)
```
Packages restored: NSec.Cryptography 26.4.0, Velopack 1.2.161, Konscious.Security.Cryptography.Argon2 1.3.1
dotnet run (pkgcheck):
> NSec Ed25519 verify: True
> Konscious Argon2id hash len: 32
> NSec Argon2id derive len: 32
> Velopack SimpleWebSource ok: True
> Velopack runtime present: True
API notes: NSec 26 uses SignatureAlgorithm.Ed25519 + Key.Create (no Ed25519.KeyGen);
NSec 26 also ships its own Argon2id (ambiguous with Konscious - qualify names).
```

### setup_harness.ps1 (idempotent bootstrap, 2nd run output)
```
central schema already loaded - skipping 01
salon schema already loaded - skipping 02 and seed
PostgREST :3000 -> HTTP 200
PostgREST :3001 -> HTTP 200
Harness setup complete. Next: run tools\harness\test_rls.ps1
exit=0
```

### Graphify (dev navigation tool, NEVER evidence)
```
& $python -m graphify query "test harness"   (graph.json: 289 nodes, 520 edges, 41 communities)
output dir graphify-out/ is gitignored; excluded from scan + hash gate
```
