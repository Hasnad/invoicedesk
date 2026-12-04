# InvoiceDesk

**Invoice review, approval and reliable export.**

A .NET application for turning PDF and scanned invoices into validated records with a traceable review history. It combines document intake, purchase-order matching, revision control and signed delivery to a local n8n workflow.

**.NET 10 · Blazor Server · EF Core · SQLite · Docker Compose · n8n · PostgreSQL**

![InvoiceDesk sample workspace](docs/screenshots/portfolio-inbox-desktop.png)

[Watch the captioned walkthrough](docs/demo/invoicedesk-walkthrough.mp4) · [Desktop and mobile evidence](docs/PORTFOLIO.md) · [Architecture](docs/ENGINEERING.md)

## Features

- **Document intake:** validated PDF, PNG and JPEG sources, protected previews and SHA-256 duplicate detection.
- **Review and validation:** editable drafts, explicit monetary rounding, highlighted discrepancies and supported-currency checks.
- **Purchasing checks:** immutable purchase-order terms, manual item mapping, quantity/price tolerances and business duplicates across different source files.
- **Approval and revisions:** stale-edit protection, locked approvals, documented exceptions and immutable CSV snapshots.
- **Durable processing:** atomic job claims, expiring leases, bounded retries, cancellation and visible recovery history.
- **Reliable delivery:** signed webhook outbox, stable idempotency keys and an n8n/PostgreSQL receipt workflow with durable deduplication.
- **Access control:** Identity accounts, owner/operator roles, workspace isolation and session revocation.
- **Restricted demo:** temporary visitor workspaces, packaged samples only, reset/expiry controls and server-enforced integration restrictions.

Sample extraction matches exact fixture hashes to deterministic candidates; unknown documents require manual entry. All included documents are fictional. Optional OpenAI structured extraction requires deliberate server configuration and per-upload selection; provider quality has not been measured.

## Run locally

### Full workspace with n8n

Requires Docker Compose v2 and Python 3:

```sh
git clone https://github.com/Hasnad/invoicedesk.git
cd invoicedesk
python3 tools/local_setup.py --start
```

InvoiceDesk: **http://localhost:5080/invoices** · n8n: **http://localhost:5678**. Generated sign-in credentials are in ignored `.env.local`. Setup applies migrations, seeds fictional invoices and publishes the synthetic receipt workflow. Named volumes preserve data. [Local setup and storage](docs/LOCAL_DEVELOPMENT.md) · [Webhook configuration](docs/WEBHOOK_DELIVERY.md).

### Sample demo without an account

```sh
docker compose -f compose.demo.yaml up --build -d --wait --wait-timeout 180
```

Open **http://localhost:5081/demo** for a private 30-minute workspace. This separate profile needs no API keys or n8n and disables arbitrary uploads, account management, live AI and webhooks. [Limits and hosting configuration](docs/PUBLIC_DEMO.md).

### Native .NET startup

Requires .NET SDK **10.0.404** (see `global.json`), Python 3 and NuGet access:

```sh
python3 tools/local_setup.py
dotnet tool restore
dotnet restore --locked-mode
python3 tools/run_local.py
```

Open **http://127.0.0.1:3000/invoices** and use the InvoiceDesk owner credentials from `.env.local`. Startup applies migrations. Data lives in ignored `src/InvoiceDesk/App_Data/`; `InvoiceDesk__DataDirectory` selects another location. Native restricted alternative: `python3 tools/run_demo.py`.

## Try the workflow

1. Open **Cedar Office** and inspect the EUR 65.00 document total against the expected EUR 60.00 arithmetic.
2. Correct the total, save, approve and download the CSV.
3. Reopen as a new revision; the earlier approved export remains unchanged.

For purchasing review, match **Northstar Studio** to **PO-NS-2026-104** and map its two items. An alternate image of the same bill demonstrates business duplicate review. [Walkthrough and expected results](docs/WALKTHROUGH.md).

## Verification

```sh
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
```

Recorded verification includes **191 automated tests**, **53 browser workflow groups**, and clean CI builds/recreation of both Compose profiles. Tests use real temporary SQLite databases; browser evidence covers desktop and 390px layouts. [Verification index, recovery scenarios and exact commands](docs/PORTFOLIO.md) · [Completed features and merged PRs](docs/ROADMAP.md) · [CV summary](docs/CV_SUMMARY.md).

## Scope

The normal profile accepts documents up to 10 MiB: PDFs of 1–10 pages and single-frame PNG/JPEG images up to 20 megapixels. Matching is two-way review; this application does not process payments or maintain a goods-receipt ledger. Webhook delivery is at least once and requires receiver deduplication. Paid-provider quality, external receiver compatibility and public hosting remain unverified. No public instance is hosted.

[License status](docs/LICENSE_STATUS.md): no open-source license has been assigned.
