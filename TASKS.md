# Implementation milestones

All boxes are intentionally unchecked. Complete only after checking the running behavior and recording verification evidence.

## M1 — Complete local demo workflow

Goal: a reviewer can upload a known sample, inspect and correct fields, approve, and export without an account or API key.

- [ ] Scaffold one .NET 10 Blazor application and one test project; pin compatible packages and SDK policy.
- [ ] Add EF Core SQLite model, migrations, and a documented migration command.
- [ ] Create original synthetic PDF fixtures, expected extraction JSON, and a hash manifest. Generate assets locally or check them into samples; do not use real invoices.
- [ ] Seed review, approved, and discrepancy examples idempotently; do not overwrite user edits on startup.
- [ ] Implement the shell, inbox, search/filter/pagination, and responsive review screen.
- [ ] Accept PDFs with file validation and storage outside the web root.
- [ ] Implement fixture extraction and explicit manual entry for unknown documents.
- [ ] Persist draft fields and line-item edits; validate totals and dates.
- [ ] Implement approval with concurrency checks, immutable approved revision, CSV download, and activity events.
- [ ] Add tests for rounding, approval rejection, duplicate upload, stale edits, immutable export, and CSV injection handling.
- [ ] Run restore/build/tests and the complete sample workflow; verify mobile layout and keyboard access.
- [ ] Update README with verified setup and actual screenshots if browser tooling is available; otherwise record that screenshot verification remains blocked.

Stop after M1 and report remaining work. Public deployment is not part of M1.

## M2 — Durable extraction and optional live AI

- [ ] Add image validation, resource limits, and safe image previews.
- [ ] Implement persistent jobs, atomic claim, expiring leases, bounded retries, and cancellation.
- [ ] Add configurable live structured extraction; keep Demo mode as the default.
- [ ] Validate provider output and display missing values and issues for human review.
- [ ] Add provider failure, malformed output, worker restart, competing claim, and expired-lease tests.
- [ ] Update UI to reflect processing states from persisted data.

## M3 — Reliable integration and access control

- [ ] Add ASP.NET Core Identity with secure cookie authentication, owner/operator roles, and workspace-scoped access.
- [ ] Protect invoice files, settings, exports, mutations, and diagnostics. Verify cross-workspace denial with two test users.
- [ ] Add webhook outbox, immutable payload snapshots, idempotency, HMAC signing, host allowlist, and destination enforcement.
- [ ] Test transient failures, receiver deduplication, redirects, forbidden destinations, concurrent delivery claims, and lost responses.
- [ ] Add connection settings, delivery history, and manual retry UI.
- [ ] Provide a local mock receiver or test receiver; do not require a real CRM or n8n account for validation.

## M4 — Portfolio release preparation

- [ ] Implement a server-enforced public demo mode with fixture-only intake, per-session isolation, no live AI, no custom webhooks, and bounded reset/retention.
- [ ] Review access controls, rate/size limits, log redaction, dependency versions, and configuration defaults.
- [ ] Add CI restore/build/tests, Docker packaging, persistent volume documentation, and health checks.
- [ ] Reproduce local startup and container startup from a clean checkout.
- [ ] Capture actual screens and record a 60–90 second walkthrough.
- [ ] Finish README, architecture notes, honest limitations, and license decision.
- [ ] Prepare deployment instructions and environment variables. Deploy only when the user requests a destination.

## Evidence log

After each milestone append: date, relevant commit if available, changed behavior, commands/results, UI checks, blocked checks, and remaining limitations. Never insert invented execution output.
