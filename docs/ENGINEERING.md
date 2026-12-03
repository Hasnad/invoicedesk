# M1 engineering decisions

This records the original M1 boundary. Current background processing is documented in [durable jobs](EXTRACTION_JOBS.md); image intake, nullable amounts and the optional provider are documented in [structured extraction](IMAGE_AND_LIVE_EXTRACTION.md). Current authorization is covered by [accounts and workspace isolation](ACCOUNTS_AND_WORKSPACES.md).

## One application, one test project

The Blazor Server workspace, EF model, PDF intake, fixture extractor, and feature services live in `src/InvoiceDesk`. `tests/InvoiceDesk.Tests` exercises deterministic rules and real temporary SQLite databases. There are no application/domain/infrastructure assemblies, generic repository, mediator, or external service calls.

Every service operation creates and disposes its own context through `IDbContextFactory<InvoiceDb>`. Multi-collection reads explicitly use one SQL query to read the invoice aggregate together. No context is retained in a Blazor circuit. SQLite transactions for `SaveChanges` commit the version update, changed lines, revision, snapshot, and audit event together.

## Arithmetic and SQLite

Domain values are `decimal`. SQLite columns use EF converters to `INTEGER`: totals/tax/discount/line totals ×100; quantity/unit price ×10,000. Conversion checks for fractional scaled values and checked integer overflow rather than truncating. Two-decimal totals are limited to 1,000,000,000; quantity to 1,000,000; unit price to 1,000,000,000; at most 100 lines. Drafts may omit required values, but cannot persist unsupported precision, negative amounts, or out-of-range numeric values.

For approval, quantity must be positive, descriptions nonempty, currency one of BDT/USD/EUR/GBP, and supplier/number/date present. Supplier email and due date are optional; a supplied email must parse and a due date cannot precede the invoice date. Round each quantity × unit price to two decimals, midpoint away from zero. Sum these rounded lines into subtotal. Total must equal subtotal + tax − discount exactly. Tax and discount are amounts, not rates. This convention is an explicit demo policy, not a claim about all accounting systems.

Dashboard amounts are grouped by currency, using current approved revisions only. No exchange conversion or period comparison is invented.

## Drafts, approval, and concurrency

Each invoice has an application-generated GUID version token configured as an EF concurrency token. Reads return that token; Save/Approve/Reopen compare the caller's expected version and change it on a successful mutation. EF's conditional update also protects the interval between reading and committing. A stale save rolls back and leaves the browser's form intact. The operator can explicitly reload the latest revision after confirming loss of unsaved edits.

Approval validates and locks the revision and creates its CSV snapshot in the same transaction. Reopen copies the approved data to a new draft revision and increments the invoice version. Approved revisions are never edited by service commands. Earlier CSV bodies survive later edits and approvals.

An immutable snapshot is created at approval; it is not a claim that a file was delivered. A successful CSV HTTP response records a `CSV downloaded` event. The application cannot prove that a user saved/opened that file. Repeated downloads return the same stored bytes and do not create extra snapshots. This is local export idempotency, not exactly-once networking.

## Intake and extraction

Intake checks extension, media type, a `%PDF-` signature, 10 MiB streaming bound, strict PdfPig parsing, and a 1–10-page bound. Files use generated storage keys outside `wwwroot`; original filenames are reduced to a bounded display basename. Preview endpoints send `application/pdf`, `nosniff`, a restrictive document CSP/sandbox, and a generated inline filename. These endpoints have no authentication in M1 and must not be publicly exposed.

An exact SHA-256 match against a manifest entry with expected JSON returns simulated candidate fields. The unknown sample intentionally has no expected JSON, even though its file is packaged. Any other PDF also starts with empty fields and explicit manual-entry labeling. No OCR, LLM, provider confidence, or model accuracy is implied.

Unique file hash isolates duplicates. A duplicate opens the existing invoice and does not overwrite edits or extract again. A competing insert is resolved by the database's unique constraint. A losing upload removes its unreferenced temporary document. PDF parser errors are presented as safe messages rather than parser internals.

M1 extraction runs within the intake operation. There is no pretend queue, durable job, lease, retry, or recovery claim. Those features belong to M2. A process crash between writing a document and committing its invoice could leave an orphan file; bounded storage retention/cleanup is future work.

## CSV escaping

Exports are UTF-8, comma-separated, with CRLF records. User-controlled text is always double-quoted, internal quotes doubled, and embedded newlines preserved. Text beginning with formula markers (`=`, `+`, `-`, `@`), tabs, or carriage returns after relevant leading whitespace is prefixed with a single quote. Validated numeric columns stay invariant numbers, not quoted user input. Dates use ISO `yyyy-MM-dd`.

## Local boundary

M1 has no authentication, authorization, provider configuration, webhooks, secrets, Docker, CI, or public deployment. Do not expose the upload/document/export endpoints on an unrestricted public host. M3 adds access control; M4 adds a bounded fixture-only public demo. No license has been selected by the owner.
