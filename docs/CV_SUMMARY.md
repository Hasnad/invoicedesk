# InvoiceDesk — CV summary

**InvoiceDesk | .NET 10, Blazor Server, EF Core, SQLite, Docker, n8n, PostgreSQL**  
[Source](https://github.com/Hasnad/invoicedesk) · [Recorded walkthrough](demo/invoicedesk-walkthrough.mp4)

Built an invoice review application with validated PDF/image intake, purchase-order matching, versioned approvals and reliable export workflows.

- Implemented decimal financial validation, optimistic concurrency and immutable approval/CSV snapshots, verified against real SQLite databases.
- Built durable extraction and signed webhook workers with atomic claims, expiring leases and bounded retries; integrated a local n8n/PostgreSQL receiver with persistent idempotency checks.
- Added Identity roles, workspace isolation and a restricted sample-only visitor profile; verified the application with 191 automated tests and 53 browser workflow groups.

## Short version

**InvoiceDesk:** Built a .NET/Blazor invoice review system with purchase-order matching, concurrency-safe approvals, immutable exports and signed n8n delivery; verified with 191 automated tests, browser workflows and Docker Compose CI.

## Evidence behind the wording

| Claim | Implementation and verification |
| --- | --- |
| Decimal validation and concurrency | [Architecture decisions](ENGINEERING.md), [behavior tests](../tests/InvoiceDesk.Tests/BehaviorTests.cs) |
| Durable background work | [Extraction recovery](EXTRACTION_JOBS.md), [extraction tests](../tests/InvoiceDesk.Tests/ExtractionTests.cs) |
| Signed n8n delivery and deduplication | [Delivery protocol and actual receiver checks](WEBHOOK_DELIVERY.md), [delivery tests](../tests/InvoiceDesk.Tests/DeliveryTests.cs) |
| Purchase-order and duplicate review | [Matching evidence](PURCHASE_ORDER_MATCHING.md), [purchasing tests](../tests/InvoiceDesk.Tests/PurchasingTests.cs) |
| Roles and isolated visitor workspaces | [Account checks](ACCOUNTS_AND_WORKSPACES.md), [restricted profile](PUBLIC_DEMO.md) |
| Test counts, source commits and merged features | [Verification index](PORTFOLIO.md), [roadmap](ROADMAP.md) |

This summary describes completed portfolio behavior. It makes no claim about customers, production throughput, measured extraction accuracy, compliance, public hosting or years of professional experience. Provider behavior is tested with fake HTTP responses; the recorded workflow uses deterministic synthetic fixtures. [Known limitations](PORTFOLIO.md#verification-boundaries).
