# Implementation milestones

This checklist records verified implementation. Smaller feature branches and GitHub issues are tracked in [docs/ROADMAP.md](docs/ROADMAP.md).

## M1 — Complete local demo workflow

Goal: a reviewer can upload a known sample, inspect and correct fields, approve, and export without an account or API key.

- [x] Scaffold one .NET 10 Blazor application and one test project; pin compatible packages and SDK policy.
- [x] Add EF Core SQLite model, migrations, and a documented migration command.
- [x] Create original synthetic PDF fixtures, expected extraction JSON, and a hash manifest. Generate assets locally or check them into samples; do not use real invoices.
- [x] Seed review, approved, and discrepancy examples idempotently; do not overwrite user edits on startup.
- [x] Implement the shell, inbox, search/filter/pagination, and responsive review screen.
- [x] Accept PDFs with file validation and storage outside the web root.
- [x] Implement fixture extraction and explicit manual entry for unknown documents.
- [x] Persist draft fields and line-item edits; validate totals and dates.
- [x] Implement approval with concurrency checks, immutable approved revision, CSV download, and activity events.
- [x] Add tests for rounding, approval rejection, duplicate upload, stale edits, immutable export, and CSV injection handling.
- [x] Run restore/build/tests and the complete sample workflow; verify mobile layout and keyboard access.
- [x] Update README with verified setup and actual screenshots if browser tooling is available; otherwise record that screenshot verification remains blocked.

M1 is delivered. Further authorized work follows the issue-linked sequence in [docs/ROADMAP.md](docs/ROADMAP.md). Public deployment requires a specified destination.

## M2 — Durable extraction and optional live AI

- [x] Add image validation, resource limits, and safe image previews.
- [x] Implement persistent jobs, atomic claim, expiring leases, bounded retries, and cancellation.
- [x] Add configurable live structured extraction; keep Demo mode as the default.
- [x] Validate provider output and display missing values and issues for human review.
- [x] Add demo worker failure, invalid candidate, restart, competing claim, and expired-lease tests.
- [x] Add live-provider schema/malformed response coverage with the optional provider.
- [x] Update UI to reflect processing states from persisted data.

## M3 — Reliable integration and access control

- [x] Add ASP.NET Core Identity with secure cookie authentication, owner/operator roles, and workspace-scoped access.
- [x] Protect invoice files, settings, exports, mutations, and diagnostics. Verify cross-workspace denial with two test users.
- [x] Add webhook outbox, immutable payload snapshots, idempotency, HMAC signing, host allowlist, and destination enforcement.
- [x] Test transient failures, receiver deduplication, redirects, forbidden destinations, concurrent delivery claims, and lost responses.
- [x] Add connection settings, delivery history, and manual retry UI.
- [x] Provide a local mock receiver or test receiver; do not require a real CRM or n8n account for validation.

## Purchasing review — issue #8

- [x] Add workspace-scoped immutable purchase orders, owner status controls, explicit line mappings and decimal tolerances.
- [x] Compare current quantities with other invoices' latest approved reservations; display currency, supplier, missing/unmatched item and price exceptions.
- [x] Flag supplier/invoice-number business duplicates across different file hashes using documented normalization.
- [x] Require current warning acknowledgement and an explicit reason; freeze approval evidence without changing invoice arithmetic or earlier exports.
- [x] Verify boundaries, concurrent approvals, currency isolation, duplicate history, roles, migration, restart and responsive UI.

## M4 — Portfolio release preparation

- [x] Implement a server-enforced public demo mode with fixture-only intake, per-session isolation, no live AI, no custom webhooks, and bounded reset/retention.
- [x] Review access controls, rate/size limits, log redaction, dependency versions, and configuration defaults.
- [x] Add CI restore/build/tests, Docker packaging, persistent volume documentation, and health checks.
- [x] Reproduce local startup and container startup from a clean checkout.
- [x] Capture actual screens and record a 60–90 second walkthrough.
- [x] Finish README, current architecture notes, honest limitations, and documented license status (existing unlicensed status preserved).
- [x] Prepare deployment instructions and environment variables. Deploy only when the user requests a destination.

## Evidence log

After each milestone append: date, relevant commit if available, changed behavior, commands/results, UI checks, blocked checks, and remaining limitations. Never insert invented execution output.


### 2026-12-04 — M1 local demo

Implemented the one-app/one-test-project Blazor workspace, original synthetic PDFs/hash manifest, migrated SQLite persistence, validated PDF intake, fixture/manual extraction, responsive inbox/review/overview/activity, editable drafts, transactional approval/version checks, immutable CSV snapshots, and reopen revisions. No later milestone was implemented.

Evidence: [verification report](docs/VERIFICATION.md), [engineering decisions](docs/ENGINEERING.md), [browser results](docs/ui-results.json), and [actual screens](docs/screenshots/inbox-desktop.png). Release build: 0 warnings/errors. Automated suite: 30 passed. Browser walkthrough: 15 groups passed at 1440×900 and 390×844, plus dialog-focus and endpoint checks. Migration applied; no pending model changes; all fixture hashes verified. README contains run, migration, seed, test, and optional browser commands.

README setup, migrations, build, all 30 tests, and the final 15 browser groups were also reproduced from a separate clean local clone of implementation commit `7b19150`.

GitHub creation/push is blocked: authenticated API check returned HTTP 401 Bad credentials. Source and review artifacts are local; no deployment or PR was created. Current M1 limitations and M2 scope remain documented. This entry is included in the M1 implementation commit; see Git history for its hash.


### 2026-12-04 — Local development stack

Issue #3 adds a pinned, non-root application image and loopback-only Compose services for InvoiceDesk, n8n, and PostgreSQL, generated local credentials, owner bootstrap, readiness probes, and named-volume persistence. Local stack startup/recreation, n8n sign-in, all 30 application tests, fixture hashes, and all 15 containerized browser workflow groups passed. See [Compose verification](docs/COMPOSE_VERIFICATION.md) for actual commands, proxy-CA handling, and disk-cache recovery. CI adds a clean Compose smoke job; its remote result is recorded on the feature PR. Invoice webhook delivery remains separate.


### 2026-12-04 — Durable extraction jobs

Issue #4 moves extraction out of intake into a persisted SQLite queue with conditional claims, two-minute leases, fencing, four-attempt retry budgets, sanitized history, cancellation, manual retry, and draft protection. Added a backward-compatible migration and queued/processing/failed review controls. Locked restore, Release build (zero warnings/errors), all 45 tests, migration drift, and five fixture hashes passed. The 15 existing browser groups and four isolated queue/restart groups passed at desktop/mobile sizes with no page errors. [Design, commands, evidence, and limitations](docs/EXTRACTION_JOBS.md). Extraction remains simulated; optional image/live extraction remains issue #5, so M2 is not complete.


### 2026-12-04 — Image intake and optional structured extraction

Issue #5 adds validated PNG/JPEG intake and previews, three synthetic image fixtures, opt-in per-upload OpenAI extraction with server-side configuration, strict bounded response validation, and nullable amounts that cannot silently become zero. Existing PDFs, queued jobs, approvals and immutable CSVs upgrade without losing values. Locked restore and Release build passed with zero warnings/errors; all 89 tests, migration drift and eight fixture hashes passed. All 25 browser groups passed (15 workflow, four queue/restart, six image/settings). [Commands, screens, configuration, evidence and limits](docs/IMAGE_AND_LIVE_EXTRACTION.md). M2 implementation is delivered; all provider tests use fake HTTP and no paid calls were made, so live account/model compatibility and extraction quality remain unverified. Identity and workspace access are next in issue #6.


### 2026-12-04 — Accounts and workspace isolation

Issue #6 adds ASP.NET Core Identity, owner/operator roles, workspace-bound records and duplicate constraints, authenticated files/exports/job controls, generated owner bootstrap, operator management, password changes and session revocation. The upgrade adopts existing local data into the default workspace and preserves prior snapshots. All 98 tests passed; nine new Identity/HTTP cases use real cookies, antiforgery and SQLite. All 32 browser groups passed, including seven account/isolation groups with two CLI-provisioned workspaces and an already-open revoked operator circuit. Release build: zero warnings/errors; no migration drift; eight fixture hashes verified. [Configuration, run commands, screenshots, boundaries and evidence](docs/ACCOUNTS_AND_WORKSPACES.md). Local HTTP is an explicit loopback-only development exception; deployment and the M3 webhook outbox remain separate. Next: issue #7.


### 2026-12-04 — Signed outbox and local n8n delivery

Issue #7 adds owner-managed immutable destinations, approved-revision JSON snapshots, HMAC envelopes, unique outbox rows, conditional leases, bounded retries, manual recovery, authenticated payload downloads and delivery/attempt activity. The private development receiver verifies signatures and schema before forwarding to the fixed local n8n workflow; a parameterized Postgres upsert durably deduplicates stable IDs and rejects conflicting hashes. All 144 tests passed; Release build had zero warnings/errors; no migration drift; eight fixture hashes verified. All 37 browser groups passed (15 invoice, six image, four queue/restart, seven account/isolation, five delivery), including the real stopped-receiver recovery and open revoked-operator circuit. Actual n8n/Postgres acknowledgement, signature rejection, duplicate/conflict handling, image codecs, non-root execution and named-volume persistence passed. [Protocol, screens, commands, evidence and limitations](docs/WEBHOOK_DELIVERY.md). M3 implementation is complete; external receiver compatibility and public deployment remain unverified. Next: issue #8, purchase-order matching and business duplicates.


### 2026-12-04 — Purchase-order matching and business duplicates

Issue #8 adds workspace purchase orders with immutable terms/items, owner status history, manual invoice item mapping, absolute quantity/price tolerances and cumulative latest-approval reservations. Normalized supplier/invoice identities flag potentially duplicate bills across different source hashes; financial amounts remain untouched. Business warnings require fresh assessment fingerprints and a 10–500 character reason. Approval commits the immutable review report, financial revision, CSV and activity together. Locked restore, zero-warning Release build, all 169 tests, migration drift and eight document hashes passed. All 45 browser groups passed, including eight purchasing groups and all prior invoice/image/extraction/account/delivery groups. The old-schema upgrade and all three real existing outbox hashes were preserved. [Behavior, screenshots, run commands, evidence and limitations](docs/PURCHASE_ORDER_MATCHING.md). Matching is two-way review; quantity reservations are not a payment ledger. Next: issue #9, restricted public-demo mode and release checks.


### 2026-12-04 — Restricted demo and release checks

Issue #9 adds a separate Production demo profile with packaged-only intake, temporary per-visit workspaces, non-sliding session expiry, reset/end controls, transactional cleanup and bounded changes. Server services deny live extraction, arbitrary uploads, owner settings and webhook delivery; startup refuses credentials, integration settings and existing normal data. Added the real session migration, trusted-proxy validation, resource controls, minimal readiness, logging restrictions and a dependency-advisory gate. Locked restore, zero-warning Release build, all 191 tests, migration drift and eight fixture hashes passed. All 53 browser groups passed (45 existing plus eight restricted-demo), with a final container run reporting no page/console errors. Fresh-clone native restore/build/startup passed, and PR #18 CI rebuilt and started the restricted multi-stage image from clean checkout. Both Compose profiles passed direct smoke/recreation; the normal stack preserved n8n receipts, and the restricted app had no default IPv4 route. [Run commands, actual screens, evidence and deployment preparation](docs/PUBLIC_DEMO.md). The local rootless daemon lacks cgroups, so kernel resource-limit enforcement remains unverified locally; CI checks actual kernel cgroup-v2 limits on its standard runner and builds the multi-stage image from a clean checkout. No host was deployed, paid provider used or independent security review performed. The recorded walkthrough and portfolio packaging remain issue #10.


### 2026-12-04 — Portfolio documentation and recorded walkthrough

Issue #10 consolidates the recruiter-facing README, current architecture/decision notes, CV summary, feature/merged-PR references and a verification index. A 69.27-second H.264 walkthrough and four actual desktop/mobile screenshots were recorded against unchanged application source `f0e16e4`. Nine capture assertions passed: private workspace, decoded JPEG, arithmetic rejection and persisted correction, cross-format duplicate review, locked approval, actual CSV, byte-identical historical export after revision 2, 390px keyboard/overflow checks, and revoked access after end visit. No page or console errors occurred. Captions are below the unmodified browser frames; mobile is captured separately. Locked restore, zero-warning Release build, all 191 tests, migration drift, eight fixture hashes and the NuGet advisory check passed again. The complete encoded video decoded without errors; metadata, SHA-256, screenshot dimensions and local documentation links were checked. [Portfolio evidence](docs/PORTFOLIO.md), [walkthrough and reproduction](docs/WALKTHROUGH.md), [CV summary](docs/CV_SUMMARY.md), and [license status](docs/LICENSE_STATUS.md). Historical 53-group browser results remain explicitly dated evidence, not a claim that every previous script was rerun for this documentation update. No open-source license grant, application behavior change, paid request or public deployment was introduced. Final exact-head CI and self-review are recorded on [PR #19](https://github.com/Hasnad/invoicedesk/pull/19).
