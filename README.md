# InvoiceDesk

An invoice review application for turning incoming PDFs and scanned images into validated, approved records and traceable CSV exports.

Built with **.NET 10, Blazor Server, Entity Framework Core, and SQLite**. The workflow combines document intake, editable invoice data, financial validation, revision control, and an activity trail in a responsive workspace.

![Authenticated invoice workspace](docs/screenshots/workspace-owner-desktop.png)

## Features

- **Accounts and workspaces:** Identity sign-in, owner/operator roles, workspace isolation, member access controls, and password/session management.
- **Document intake:** PDF/PNG/JPEG validation, decoded image limits, storage outside the web root, and SHA-256 duplicate detection.
- **Background extraction:** persisted jobs, expiring worker leases, bounded retries, cancellation, manual recovery, and attempt history.
- **Optional live extraction:** opt-in OpenAI structured candidates, server-side credentials, strict response checks, and visible provenance.
- **Invoice workspace:** supplier and invoice search, state and currency filters, date sorting, pagination, and dashboard summaries.
- **Side-by-side review:** source document alongside editable supplier details, dates, line items, tax, discounts, and totals.
- **Purchase-order matching:** owner-managed order terms, explicit line mapping, quantity/price tolerances, and cumulative approval reservations.
- **Business duplicate review:** normalized supplier/invoice identities across different files, with explicit exception reasons and immutable approval evidence.
- **Financial validation:** required-field checks, explicit rounding rules, supported-currency validation, and highlighted discrepancies.
- **Approval and revisions:** locked approved records, stale-edit protection, and reopening as a new draft revision.
- **Signed webhook delivery:** immutable JSON outbox, HMAC verification, bounded retries, delivery history, and a local n8n/Postgres receiver with durable deduplication.
- **Traceable exports:** immutable CSV snapshots, spreadsheet-formula protection, and timestamped activity for review and export actions.
- **Restricted visitor demo:** isolated temporary workspaces, packaged samples only, automatic expiry, bounded changes and reset, with external integrations disabled on the server.

The sample workflow runs without external services or API keys. Recognized sample PDFs and images use deterministic extraction based on exact file hashes; other documents open with empty fields for manual entry. All included invoices and suppliers are fictional. Live mode requires explicit server configuration and a per-upload selection; the [extraction guide](docs/IMAGE_AND_LIVE_EXTRACTION.md) documents its boundaries and verification.

<details>
<summary>Review and export screenshots</summary>

### Invoice review

The Cedar Office sample preserves the document's EUR 65.00 total while identifying the expected EUR 60.00 result.

![Invoice review with a totals discrepancy](docs/screenshots/review-issue-desktop.png)

### Approved revision and export history

![Approved revision and CSV activity](docs/screenshots/approved-export-desktop.png)

[Mobile review](docs/screenshots/review-mobile.png) · [Dashboard](docs/screenshots/overview-desktop.png)

</details>

## Engineering

| Concern | Implementation |
| --- | --- |
| Monetary precision | C# `decimal` values mapped to scaled SQLite integers, with precision, range, and overflow checks. |
| Arithmetic | Line totals rounded to two decimals using midpoint-away-from-zero; subtotal and invoice total checked for exact agreement. |
| Access control | Server-resolved workspace scope, owner/operator policies, security-stamp revocation, and workspace-specific duplicate constraints. |
| Missing values | Nullable quantities and amounts stay blank; approval requires explicit values rather than inferred zeros. |
| Background processing | Atomic job claims, expiring leases, stale-worker protection, and bounded recovery on restart. |
| Concurrency | Application-managed version tokens and conditional EF updates prevent stale writes. |
| Transactional approval | Validation, revision locking, CSV snapshot creation, and the activity event commit together. |
| Revision history | Reopening creates a new draft while preserving earlier approved data and export bytes. |
| Database lifetime | A separate context per operation through `IDbContextFactory`; no shared context across Blazor circuits. |
| Currency handling | BDT, USD, EUR, and GBP remain explicit throughout storage, validation, summaries, and exports. |

The solution contains one application project organized by feature and one test project. [Engineering notes](docs/ENGINEERING.md) cover the implementation decisions in detail.

## Local stack with n8n

```sh
python3 tools/local_setup.py --start
```

Docker Compose starts InvoiceDesk at **http://localhost:5080/invoices**, n8n at **http://localhost:5678**, a private HMAC receiver, and PostgreSQL for n8n. The helper publishes the synthetic receipt workflow automatically. Local credentials are generated automatically and data persists in named volumes. In **Settings**, add `http://receiver:8090/invoices` with key alias `localn8n`, then queue an approved revision from its review page. [Delivery guide](docs/WEBHOOK_DELIVERY.md) · [Local development guide](docs/LOCAL_DEVELOPMENT.md).

## Getting started

**Requirements:** .NET SDK **10.0.404** or a compatible patch selected by `global.json`, Python 3, and access to NuGet for package restore.

```sh
git clone https://github.com/Hasnad/invoicedesk.git
cd invoicedesk

python3 tools/local_setup.py
dotnet tool restore
dotnet restore --locked-mode
dotnet ef database update --project src/InvoiceDesk
python3 tools/run_local.py
```

The application is available at **http://127.0.0.1:3000/invoices**. Sign in with the generated `INVOICEDESK_OWNER_EMAIL` / `INVOICEDESK_OWNER_PASSWORD` in ignored `.env.local`. Startup applies migrations and seeds four sample invoices in the initial workspace. Drafts, approvals, and activity persist across restarts.

Local data is stored in `src/InvoiceDesk/App_Data/`, outside the web root and excluded from Git. The optional `InvoiceDesk__DataDirectory` environment variable sets an alternative storage location.

### Restricted demo without an account

```sh
docker compose -f compose.demo.yaml up --build -d --wait --wait-timeout 180
```

Open **http://localhost:5081/demo** for a private 30-minute sample workspace. This separate profile requires no credentials or n8n, accepts only packaged synthetic documents, and disables live extraction, account management and webhook delivery. Native alternative after package restore: `python3 tools/run_demo.py`. [Demo guide, limits and deployment configuration](docs/PUBLIC_DEMO.md).

### Sample workflow

1. Open **Cedar Office / CO-2026-072** to inspect its totals discrepancy.
2. Correct the total from **EUR 65.00** to **EUR 60.00**, save, and approve.
3. Download the CSV and inspect the recorded activity. Reopening creates a new revision without changing the approved export.

The other samples cover valid invoices, a missing supplier, duplicate uploads, and manual entry for an unrecognized PDF. For purchasing review, open **Northstar Studio**, select **PO-NS-2026-104**, map its two items, and run business checks. Uploading the alternate PNG demonstrates a business duplicate with different file bytes. [Matching workflow and screenshots](docs/PURCHASE_ORDER_MATCHING.md).

## Tests and verification

```sh
dotnet build --no-restore -c Release
dotnet test --no-restore -c Release
```

Recorded verification includes **191 passing automated tests**, **15 browser workflow groups**, **four queue/restart groups**, **six image/settings groups**, **seven account/isolation groups**, **five delivery groups**, **eight purchasing groups**, and **eight restricted-demo groups**. Browser checks cover desktop **1440×900** and mobile **390×844** layouts.

Tests use real temporary SQLite databases and cover monetary rules, approval rejection, concurrent updates, duplicate intake, immutable exports, CSV escaping, PDF validation, and seed persistence. Queue tests use real SQLite and a fake clock to exercise retries, competing claims, cancellation, and lease recovery. Browser checks exercise the complete review workflow, downloads, stale tabs, filters, pagination, and keyboard navigation.

[Restricted demo and release checks](docs/PUBLIC_DEMO.md) · [Purchase-order matching and business duplicates](docs/PURCHASE_ORDER_MATCHING.md) · [Accounts and workspace isolation](docs/ACCOUNTS_AND_WORKSPACES.md) · [Image and live extraction](docs/IMAGE_AND_LIVE_EXTRACTION.md) · [Extraction and recovery](docs/EXTRACTION_JOBS.md) · [Original demo verification](docs/VERIFICATION.md) · [Browser results](docs/ui-results.json) · [Test suite](tests/InvoiceDesk.Tests/BehaviorTests.cs)

## Scope

The authenticated profile supports documents up to 10 MiB: unencrypted PDFs of 1–10 pages and single-frame PNG/JPEG images up to 20 megapixels. The restricted profile serves packaged samples in temporary visitor workspaces; no public instance is hosted. Live-provider behavior is tested with fake HTTP responses; paid extraction quality and account/model compatibility remain unverified. The local n8n receiver stores synthetic receipts; CRM/accounting actions remain outside this release. Delivery is at least once; each receiver must verify signatures and deduplicate stable keys. Matching is two-way review rather than a payment or goods-receipt ledger; justified business exceptions can be approved, while arithmetic errors remain blocked. Accounts are owner-provisioned; public registration, MFA and email recovery are outside this release.
