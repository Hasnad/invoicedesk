# Architecture and engineering decisions

InvoiceDesk uses one ASP.NET Core application, organized by feature, and one test project. Blazor Server handles the interactive workspace; EF Core persists business state to SQLite. PostgreSQL belongs to the local n8n receiver workflow, not to the application's primary database.

```mermaid
flowchart LR
    Browser[Blazor browser] --> App["ASP.NET Core<br/>accounts and feature services"]
    App --> SQLite[("SQLite<br/>workspaces, revisions, jobs, outbox")]
    App --> Files[Protected source files]
    Extraction[Extraction worker] <--> SQLite
    Extraction --> Fixtures[Deterministic sample extractor]
    Extraction -. opt-in normal profile .-> Provider[OpenAI structured candidates]
    Delivery[Delivery worker] <--> SQLite
    Delivery --> Gateway[HMAC verification receiver]
    Gateway --> n8n[n8n webhook workflow]
    n8n --> Receipts[("PostgreSQL<br/>stable ID and payload hash")]
```

The restricted profile replaces account sign-in with expiring visitor sessions, accepts only server-owned samples, and disables provider and delivery paths. Its app container joins only an internal network; a separate non-root nginx ingress publishes the local port. [Profile boundaries](PUBLIC_DEMO.md).

## Structure and context lifetime

`src/InvoiceDesk/Features` contains Accounts, Invoices, Extraction, Purchasing, Delivery and PublicDemo. `Data` holds the EF model and real migrations; `Components` holds Razor pages and controls. `tests/InvoiceDesk.Tests` contains deterministic rule tests and relational/HTTP integration tests against temporary SQLite databases. No generic repository or mediator layer sits between feature services and EF.

Each service operation obtains a context from `IDbContextFactory<InvoiceDb>` and disposes it. A Blazor circuit never owns a long-lived shared context. Multi-collection aggregate reads use an explicit single query where needed. Background workers create their own contexts and operate on persisted jobs; browser requests resolve workspace access again before reading or changing data.

## Arithmetic and storage

Money is C# `decimal`, mapped to SQLite scaled integers: totals, tax, discount and line totals ×100; quantities and unit prices ×10,000. Converters reject overprecision and checked overflow. Nullable missing values stay missing; zero is an explicit value.

Each quantity × unit-price result rounds to two decimals using `MidpointRounding.AwayFromZero`. Subtotal sums rounded lines; total must equal subtotal + tax − discount exactly. Tax and discount are amounts, not rates. BDT, USD, EUR and GBP have explicit two-decimal support. Currency totals remain separate; no exchange conversion is inferred. These are documented application conventions, not a universal accounting policy.

See [Money rules](../src/InvoiceDesk/Features/Invoices/Draft.cs) and [behavior tests](../tests/InvoiceDesk.Tests/BehaviorTests.cs).

## Approval, stale writes and immutable evidence

An application-generated version token is an EF concurrency token. Commands compare the caller's version and update it conditionally; stale saves roll back while the browser retains its unsaved input. SQLite write transactions serialize approval decisions and quantity reservations.

Approval commits the validated locked revision, CSV snapshot, frozen business-review report and activity together. Reopen copies approved fields into a new draft revision. Prior approved JSON/CSV bytes remain unchanged. A CSV download event records the response action; it does not prove the user saved or opened a file.

CSV is UTF-8 with invariant numbers and ISO dates. Quoted text doubles internal quotes and preserves newlines. Formula-like textual cells receive a leading apostrophe; validated numeric columns remain numeric. [InvoiceService](../src/InvoiceDesk/Features/Invoices/InvoiceService.cs) · [CSV implementation](../src/InvoiceDesk/Features/Exports/CsvWriter.cs).

## Two kinds of duplicate

A workspace-scoped SHA-256 constraint recognizes identical file bytes and opens the existing invoice without replacing edits or adding a job. A separate normalized supplier/invoice identity detects potentially duplicate bills across different PDF/image bytes. A match is a warning for human review, not proof of fraud or a payment decision.

Purchase-order terms are immutable, owner-managed records. Operators explicitly map invoice lines to order items. Checks include supplier/currency, price and quantity tolerances, unmatched/missing items, and reservations from other invoices' latest approved revisions. Business warnings require a fresh assessment and a 10–500 character reason; they cannot override arithmetic errors. Approval freezes the report rather than recomputing historical evidence later. [Matching decisions and concurrency evidence](PURCHASE_ORDER_MATCHING.md).

## Extraction as durable work

Intake validates file size/type/signature and parser/decoded limits, writes a generated source key outside `wwwroot`, and persists the invoice/job before acknowledging success. Worker claims use conditional updates inside write transactions. Two-minute leases and fresh attempt tokens fence expired workers; cancellation and human edits prevent a late result from overwriting current work.

Transient failures use a bounded four-attempt cycle with approximately 5/30/120-second delays and jitter. Process shutdown leaves recoverable persisted work. Explicit manual retry preserves earlier attempts. Fixture extraction uses exact hashes; unknown files retain empty candidates. The optional live provider is opt-in, has strict bounded schema validation and no model tools. No extraction accuracy is claimed from fake-HTTP tests. [Recovery and fault injection](EXTRACTION_JOBS.md) · [Provider boundary](IMAGE_AND_LIVE_EXTRACTION.md).

## Outbox and receiver acknowledgement

Queueing an approved revision creates a unique revision/destination outbox row with immutable JSON and a stable delivery ID. Conditional claims, leases and attempt tokens protect concurrent workers. A 20-second request deadline includes DNS and bounded acknowledgement reads. Manual retry uses the same delivery ID and exact payload bytes.

HMAC binds key alias, timestamp, delivery ID and payload hash. Destination configuration requires owner access. Ordinary destinations require server allowlisting, HTTPS and public DNS results checked again at connection time; redirects are disabled. The local Development exception targets only the fixed synthetic receiver. The gateway verifies signatures before n8n stores a parameterized PostgreSQL receipt and returns a matching committed acknowledgement.

A receiver may commit before its response is lost. Delivery is therefore at least once; durable receiver-side deduplication handles that ambiguity. A receipt confirms sample storage, not execution of a downstream CRM/accounting action. [Protocol, SSRF policy and recovery evidence](WEBHOOK_DELIVERY.md).

## Access and isolation

The normal profile uses ASP.NET Core Identity cookies, owner/operator roles, workspace-scoped queries and server-side security-stamp/member validation. Files, exports, job controls and evidence downloads use the same scope. Only owners manage members, order terms, destinations and live extraction selection. Background processors are trusted cross-workspace services, with leased work bound to persisted invoices.

The restricted profile issues a separate session/workspace-bound cookie, rechecks expiry on requests/hub invocations, and never grants owner access. Reset invalidates old workspace claims; end/expiry remove the dependent records before source-file cleanup. Its marked directory cannot adopt account data. [Accounts](ACCOUNTS_AND_WORKSPACES.md) · [Demo limits, cleanup and configuration](PUBLIC_DEMO.md).

## Tradeoffs and operational limits

SQLite keeps the local application easy to run and exercises real relational constraints in tests. Its single-writer behavior, local source files and in-process lifecycle coordination suit this single-host portfolio application; distributed scaling and measured throughput are outside the verified scope. Hosted use needs a chosen destination, TLS/trusted-proxy verification, storage monitoring and edge controls. Public-mode cleanup is logical deletion, not forensic erasure.

The normal Compose stack binds published ports to loopback and preserves credentials/data in ignored local configuration and named volumes. No production SLA, compliance certification, measured AI quality or independent security assessment is claimed. [Verification index](PORTFOLIO.md) records source commits, recovery checks, limitations and the distinction between current and historical evidence.
