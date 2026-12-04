# Salon POS

A point-of-sale and information system for beauty salons in Pakistan, sold by one vendor to many salons. Each salon runs its own isolated backend, and the vendor manages licensing, branding and updates from a single admin portal.

> **Status: work in progress.** See [Project status](#project-status). Not production-ready.

## The idea

Salons in Pakistan run on paper registers and phone chats. This system gives a salon a fast checkout, honest cash tracking and clear owner reports. It keeps working when the internet drops, which is the normal condition in many shops.

Design goals:

- **Offline first.** Checkout never waits for the network. Everything syncs later and safely.
- **Money you can trust.** Append-only records, a double-entry ledger, no deletes, every action attributed to a named person and PC.
- **Isolation.** One separate backend per salon. The vendor cannot read a salon's sales, customers or cash.
- **Simple for staff.** Keyboard-first checkout, PIN login, large touch targets.
- **Cheap to run.** Free-tier infrastructure only.

## What it contains

| App | Stack | Users |
|---|---|---|
| Salon desktop app | .NET 10, WPF, local encrypted SQLite (SQLCipher) | helpers, manager, owner |
| Salon mobile app | Flutter (Android and iOS) | owner, manager |
| Vendor admin portal | Next.js (App Router, TypeScript) | the vendor only |
| Edge Functions | Supabase Edge Functions (Deno): `activate`, `heartbeat`, `templates`, `create-staff-login`, `support-grant` | the apps |

Backend: Supabase only. One central project owned by the vendor (licences, plans, devices, releases) plus one project per salon (branches live inside it).

```mermaid
flowchart LR
  D[Desktop app<br/>WPF + SQLCipher] -->|salon JWT, RLS| S[(Salon project<br/>Postgres + Auth)]
  M[Mobile app<br/>Flutter] -->|salon JWT, RLS| S
  D -->|signed device token| F[Edge Functions<br/>central project]
  M -->|signed device token| F
  F --> C[(Central project<br/>licences, devices)]
  A[Admin portal<br/>Next.js] -->|vendor JWT + MFA| C
  A -. allowlisted ops only .-> S
```

## Features

**Checkout and billing**
- Services grouped by category, search, packages and open-price lines.
- Per-line and whole-bill discounts (percent or rupees), reported to the owner.
- A performing staff member per service line.
- Mixed payments: cash, Easypaisa, JazzCash, bank transfer, other, and credit ("pay later").
- Customer keyed by normalised phone number; autocomplete.
- Receipts on 58 mm and 80 mm thermal printers and normal printers; cash drawer; barcode scanner.
- WhatsApp bill sharing through `wa.me` links (no WhatsApp API).
- Void with a reason, nothing deleted.

**Cash and finance**
- Till sessions with denomination counts, expected cash, and variance that is never hidden.
- Owner top-ups and withdrawals, multi-PC close warnings, late-record handling.
- Expenses, payables, suppliers, purchases, equipment as assets.
- Customer dues and receipts, write-offs, staff advances.
- Owner reports from the double-entry ledger: income statement, balance sheet, cash flow, trial balance.

**Staff and attendance**
- Commission rules (default, per staff, per service), salary and commission payments.
- PIN or fingerprint attendance (one method per salon), schedules, grace minutes, late, absent, overtime, leave, night shifts.
- Attendance never changes payroll.

**Owner reports**
- Sales summaries, bill search and sorting, popular services, staff performance, discount report, customer retention, payment-method and expense breakdowns, busiest hours, receivables and payables, audit trail.

**Licensing and updates**
- One-time activation codes, Ed25519-signed licence tokens, five licence states that work offline, server-side enforcement.
- Remote branding, feature flags per plan, device limits, instant revocation.
- Signed update releases with rollout percentages.

**Backup**
- Encrypted nightly snapshots to the owner's own Google Drive, with a passphrase only the owner holds.

**Vendor admin portal**
- Salon onboarding wizard, plans, payments and invoices, block and unblock, reminders, activation codes, device management, health alerts, releases, template pushes, announcements, support grants, audit log. It never shows a salon's business data.

## Security model

- Row-level security decides what each role can do; helper, manager and owner permissions are tested against real RLS.
- Local database encrypted with SQLCipher; keys protected by Windows DPAPI.
- Every sync write is made with the acting staff member's own session, so audit trails name the real person.
- PIN login throttling; sensitive actions need a manager or owner PIN or password.
- Support access by the vendor only inside an owner-approved 24-hour grant, and every use is logged.
- No secrets in the repo or in any client.

## How it is built

The project is specification-driven and built with AI coding agents under a written master prompt. The owner wrote the specification and the process, assigns the work, and verifies the results. The process has these parts:

- Every requirement has an ID and must end with a passing automated test or a written manual test.
- Work is split into slices and small iterations. Each iteration runs a loop: plan, generate, verify, critique, refine, record.
- Evidence rules: command output is pasted into `docs/TEST_EVIDENCE.md`; no result is claimed without it.
- Independent reviews by a different model at the end of each slice, with fixes proven by failing tests first.
- Fault-injection tests, including real process kills during sync.

## Repository layout

```
/desktop              .NET 10 solution (Core, Data, Sync, Services, ViewModels, App, Tests)
/mobile               Flutter app
/admin                Next.js admin portal
/supabase/functions   Edge Functions (Deno)
/sql                  schema baseline and additive migrations
/tools                trace, secret scan, harness scripts
/docs                 spec, progress, evidence, review log, ADRs
```

## Project status

Planned in 15 slices. Slices 0 to 4 (foundation, core maths, local data, sync engine, Edge Functions) are complete and independently reviewed. Slice 5 (desktop activation, licensing, sessions) is in progress. Checkout, till, finance screens, staff, reports, backup, admin portal and the mobile app are planned. Current counts are in `docs/PROGRESS.md`.

## Honest limits

- Tested against a local Postgres plus PostgREST harness, not against real Supabase or GoTrue.
- Hardware (thermal printer, cash drawer, scanner, fingerprint reader), Google Drive and WhatsApp are not yet verified on real devices.
- SQL migrations await human review before any deployment.
- Not production-ready.

## Running the tests

Windows, PowerShell 5.1, .NET 10 SDK, Deno, PostgreSQL 16 or newer, PostgREST.

```
powershell -ExecutionPolicy Bypass -File tools\harness\setup_harness.ps1
powershell -ExecutionPolicy Bypass -File tools\test_functions.ps1
dotnet test desktop
```

Run one test run at a time; the harness shares fixtures.

## Licence

Copyright (c) 2026 Asad Hussain. All rights reserved. Source is visible for evaluation only.
