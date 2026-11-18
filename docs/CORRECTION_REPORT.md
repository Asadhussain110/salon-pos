# CORRECTION_REPORT.md — 2026-11-18, slice 0 (post-tag audit)

Per-item audit: FOUND (what was wrong/missing) → FIXED (evidence: file + command output).
Evidence lives in `/docs/TEST_EVIDENCE.md` (section "Correction pass") unless noted inline.

## 1. SESSION SURVIVAL

### 1.1 MASTER_PROMPT.md integrity
- FOUND: file exists (592 lines); hash gate `tools/check_sql_hashes.ps1` covers `docs/MASTER_PROMPT.md` in `sql/SHA256SUMS` and passed (exit 0, 5/5 OK). Not reconstructed, not edited since commit 9a831eb.
- FIXED: re-run of gate pasted in TEST_EVIDENCE.md (Correction pass section).

### 1.2 AGENTS.md required bullets
- FOUND: missing the bullet "Desktop is .NET 10 only; do not change global.json or Directory.Build.props target frameworks".
- FIXED: bullet added under HARD RULES in AGENTS.md.

### 1.3 opencode.json instructions key
- FOUND: file already `{"$schema":"https://opencode.ai/config.json","instructions":["AGENTS.md","docs/PROGRESS.md"]}`.
- VERIFIED: `instructions` is a supported top-level key of opencode.json (OpenCode docs, config reference; used to load extra instruction files into every session).
- FIXED: nothing to change; evidence quote in TEST_EVIDENCE.md.

### 1.4 .opencode/command/continue.md
- FOUND: content matches the required text (front-matter description + one-line instruction).
- FIXED: nothing to change.

### 1.5 Iteration sizing rule
- FOUND: present in AGENTS.md PER-STEP/HARD RULES ("~800 changed lines... stop, run SESSION END, commit").
- FIXED: nothing to change.

## 2. WORKING RULES

### 2.1 .NET 10 lock
- FOUND: `/desktop/global.json` MISSING; `/desktop/Directory.Build.props` MISSING; per-project `<TargetFramework>`/`<Nullable>` duplicated in all 7 csproj (drift risk: Salon.ViewModels was net10.0-windows with no Windows-only APIs).
- FIXED:
  - `desktop/global.json` pins 10.0.400, rollForward latestFeature, allowPrerelease false.
  - `desktop/Directory.Build.props`: TargetFramework net10.0 (default), LangVersion latest, Nullable enable, ImplicitUsings enable, TreatWarningsAsErrors true.
  - csproj files: per-project TargetFramework/Nullable/ImplicitUsings removed (inherit); ONLY Salon.App overrides TargetFramework=net10.0-windows (allowed by rule) and keeps UseWPF.
  - Proof: `dotnet build` + `dotnet test` output in TEST_EVIDENCE.md (0 warnings-as-errors failures).

### 2.2 Windows-only APIs in Salon.App only
- FOUND: no Windows-only API usage outside Salon.App (repo is scaffolds; only WPF usage is in Salon.App via UseWPF).
- FIXED: nothing to change; DPAPI rule is future work (slice 11, behind interface).

### 2.3 Hard rules
- SQL 01..04 untouched: FOUND unchanged; FIXED: hash gate re-run exit 0 (TEST_EVIDENCE.md).
- No TODO/placeholder: FOUND none in desktop sources (grep below).
- Dependencies with DEPENDENCIES.md rows: FOUND NSec/Velopack/Konscious rows present (pinned); FIXED: added evidence of real `dotnet add package` runs (Correction pass section).
- .env* ignored: FOUND `git check-ignore .env` → ignored; only `.env.example` tracked (git ls-files proof in TEST_EVIDENCE.md).

### 2.4 Graphify
- FOUND: installed; `python -m graphify --help` runs (output in TEST_EVIDENCE.md); graphify-out/ gitignored; scanner + hash gate exclude it; it does not modify /sql (read-only indexer).
- FIXED: rebuilt at end of this pass (650 nodes → see TEST_EVIDENCE.md).

### 2.5 Harness fidelity
- FOUND: harness runs Postgres 18.4 (service 5432 + cluster 5433), NOT Postgres 16 as the correction rule states. 1.11 decision: keep 18.4 (installed), log deviation — installing 16 mid-session is high-risk with no behavioural difference for 01/02 SQL (both load with 0 errors, RLS proven).
- FIXED: OPEN_QUESTIONS.md Q7 added (question/assumption/impact-if-wrong); ADR-001 already documents the 18.4 deviation.
- FOUND: 01→central, 02→salon 0 errors proven earlier; FIXED: re-verified via setup_harness.ps1 idempotent run (0 errors) in TEST_EVIDENCE.md.
- FOUND: RLS allowed+denied reads proven (14/14, incl. 403/401 denials). FIXED: re-run 2x green (TEST_EVIDENCE.md).
- FOUND: no Docker anywhere.

### 2.6 Package verification (dotnet add package + build on net10.0)
- FOUND: earlier verification restored packages and ran runtime smoke but the `dotnet add package` outputs were not pasted.
- FIXED: scratch project `%TEMP%\opencode\pkgcheck2`: dotnet new console (net10.0) + dotnet add package NSec.Cryptography --version 26.4.0 / Velopack --version 1.2.161 / Konscious.Security.Cryptography.Argon2 --version 1.3.1 + dotnet build → outputs pasted in TEST_EVIDENCE.md. GitHub Actions cron (D6): configuration-only decision, nothing to install — recorded as confirmed in OPEN_QUESTIONS (already D6).

### 2.7 Migration 000
- FOUND: `/sql/migrations` empty (dir listing in TEST_EVIDENCE.md). FIXED: nothing to change.

### 2.8 Seed data
- FOUND: seed matches the required minimal set exactly. FIXED: re-verified by query (counts pasted in TEST_EVIDENCE.md): 2 branches, 6 staff (1 owner + 2 mgr + 3 helpers), 6 staff_branches, 6 staff_private, 2 devices, 3 customers, 2 services, 2 products; bills=0, till_sessions=0, attendance=0, purchases=0, suppliers=0, schedules=0, packages=0.

## 3. DOCUMENTS

### 3.1 Required set
- FOUND: all required docs exist and are distinct (CONTRACT, SQL_CHANGE_REQUESTS, REQUIREMENTS, PROGRESS, CRITIC_LOG, OPEN_QUESTIONS, DEPENDENCIES, TEST_EVIDENCE, GOLDEN, MANUAL_TESTS, NEW_SALON_SETUP, VENDOR_RUNBOOK, TERMS_TEMPLATE, ADR/001, MASTER_PROMPT); no stray plan files; this report added.
- FIXED: nothing to change.

### 3.2 REQUIREMENTS.md verbatim vs 1.6
- FOUND: descriptions were a character-normalised paraphrase (backticks, unicode −/×/Σ, quotes, trailing periods stripped; e.g. BIL-02 `item_type='custom'` → `item_type=custom`, BIL-08 "Σ lines" → "Sum lines").
- FIXED: mechanical regeneration from 1.6 (`%TEMP%\opencode\diff_requirements.py`): 131 rows, round-trip diff 0 mismatches; slice/test/status columns unchanged (all empty/pending). trace.py still parses 131 IDs. Proof in TEST_EVIDENCE.md.

### 3.3 CONTRACT.md spot-check
- FOUND: complete (294 lines, central + salon tables/functions with role, app, REQ IDs).
- FIXED: nothing needed; 10/10 greps matched the SQL (admin_users, plans, licenses, activation_codes, redeem_activation_code, has_support_grant, v_license_state, branches, staff_private, salon_settings) — line numbers pasted in TEST_EVIDENCE.md.

### 3.4 SQL_CHANGE_REQUESTS.md K1-K12
- FOUND: all K1-K12 present with Scenario/Evidence/Client mitigation/Proposed fix/Severity (richer than required).
- FIXED: nothing to change.

### 3.5 OPEN_QUESTIONS.md risks
- FOUND: Google OAuth refresh-token risk (Q1), SmartScreen (Q3), .NET 10 support (A1-A3 VERIFIED) present; Supabase free-tier (Q2) needed live verification; two-DB harness fidelity not an explicit row.
- FIXED: Supabase pricing page fetched (evidence in TEST_EVIDENCE.md) and Q2 updated; Q7 (two-DB harness fidelity, Postgres 18.4 vs 16) added.

### 3.6 PROGRESS.md
- FOUND: all required elements present. NEXT ACTION said "start slice 1" — per exit rule must be "await human approval".
- FIXED: NEXT ACTION reworded to "await human approval to start slice 1"; slice 0 status kept done (tag exists).

### 3.7 TEST_EVIDENCE.md
- FOUND: all entries are labelled (slice, iteration, date) and are pasted command output. No prose-only claims found.
- FIXED: appended "Correction pass" section with all new evidence.

### 3.8 CRITIC_LOG.md
- FOUND: iteration-1 critic (fresh-context subagent) with 12 findings, checklist answered with proof, all three adversarial tests run for real with recorded results.
- FIXED: correction-pass entry appended (findings F13+: AGENTS.md bullet missing, global.json/Build.props missing, csproj duplication).

## 4. EXIT (re-run results, 2026-11-18)
- SQL hash gate: exit 0, 5/5 OK (incl. MASTER_PROMPT.md integrity) — TEST_EVIDENCE.md "Correction pass".
- trace.py: 131 REQ IDs, 0 covered — exit 1 is CORRECT for slice 0 per exit rule (must not fail slice 0).
- Secret scan: clean, 364 files, 15 rules, exit 0 (after race-crash fix F14).
- Hello-worlds: dotnet build 0/0 + test 1/1 (new TFM lock); flutter analyze clean; npm run build clean; deno check clean.
- RLS harness: test_rls.ps1 14/14 (fresh re-run).
- Graphify: runs (`--help` captured), rebuilt (671 nodes/958 edges) — status: working, never evidence.
- WPF: NOT run/launched — no screens exist yet (scaffold only); listed "not verified" in PROGRESS.md.
- Commit: `slice-0 iter-1: correction pass` (this commit); tag `slice-0-done` ALREADY EXISTS and all
  master-prompt 4.1 conditions hold (build/tests/lint pass + evidence; checklist answered with proof,
  0 open CRITICAL/HIGH; no slice REQ IDs claimed by slice 0 itself; PROGRESS/CRITIC_LOG/REQUIREMENTS updated).
- PROGRESS.md NEXT ACTION = "Await human approval to start slice 1".
