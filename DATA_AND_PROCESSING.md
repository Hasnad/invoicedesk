# Data and processing contract

## Suggested entities

| Entity | Important fields |
|---|---|
| Invoice | Id, file hash, stored file key, original display name, received UTC, extraction state, current revision, concurrency token |
| InvoiceRevision | Id, InvoiceId, revision number, supplier fields, invoice number, invoice/due dates, currency, subtotal, tax, discount, total, review state, approved UTC |
| InvoiceLine | RevisionId, position, description, decimal quantity, decimal unit price, decimal line total |
| ExtractionJob | Id, InvoiceId, state, attempt count, next attempt UTC, lease owner, lease expiry UTC, safe error code |
| ExtractionAttempt | JobId, provider kind, start/end UTC, result code, schema version, bounded diagnostic metadata |
| ExportDelivery | Id, RevisionId, destination identifier, idempotency key, payload snapshot, state, attempts, next attempt UTC, lease fields |
| ActivityEvent | InvoiceId, RevisionId optional, actor, action, result, occurred UTC, safe structured metadata |

Use a unique invoice file-hash index for the local workspace; on duplicate upload return the existing invoice without enqueuing another job. When authentication is added, enforce workspace scope in queries and uniqueness constraints. SQLite needs an application-managed optimistic concurrency token; do not assume SQL Server rowversion behavior.

## Money rules

Use decimal values. For MVP explicitly support BDT, USD, EUR, and GBP, all with two decimal minor units. Reject unsupported currencies until their rounding rules are implemented. Quantity supports up to four decimal places; unit price up to four. Round each quantity × unit-price line total to two decimals using MidpointRounding.AwayFromZero. Sum rounded line totals for subtotal, then compute total = subtotal + tax − discount. Tax and discount are document-level amounts, not rates. Require exact agreement after this rounding; display discrepancies for human correction. This is an MVP arithmetic convention, not universal accounting policy.

EF Core SQLite mappings must preserve decimal correctness. Store fixed-scale monetary values as integer minor units and use scaled integers for four-decimal quantities/unit prices, exposing decimal domain properties through explicit conversions. Validate scale, ranges, and checked overflow. Do not use REAL for money or silently truncate precision. CSV formatting uses invariant decimal representation and ISO currency codes.

## Upload and preview

Final MVP allows PDF, PNG, and JPEG, up to 10 MiB per file; M1 allows PDF only. Validate size, extension, media type, and file signature, then reject malformed content safely. Limit PDFs to 10 pages and decoded images to 20 megapixels when relevant parsers are added. Store files outside wwwroot using generated names. Never derive storage paths from user filenames. Serve previews through an authorized endpoint using safe content types, nosniff, and restrictive headers. On public demo deployments serve only packaged fixtures.

## Extraction boundary

Define `IInvoiceExtractor` with cancellation support and a typed extraction result. Demo implementation maps the exact hashes of packaged sample files to expected structured candidates. Unknown documents return a manual-review result. Live implementation must be an opt-in server-side provider using an officially supported structured output mechanism, with strict schema validation, timeouts, and bounded input/output.

Document text is untrusted data. The extraction prompt must instruct the provider to extract fields only; do not expose tools, destination URLs, credentials, or privileged application actions. Missing values remain null, and validation issues remain visible. A provider's self-reported confidence is uncalibrated; do not use it as a guarantee or sole approval rule. Record provider kind and timing, not document bodies in routine logs. External document submission requires deliberate live-mode operation by the app user.

## Durable worker

Persist jobs before acknowledging upload. Claim jobs atomically using a transaction and a conditional update; a read-then-write claim without a condition is invalid. Use expiring leases so another worker can reclaim interrupted processing. Commit state changes and activity records together where practical. On restart resume queued work and reclaim expired leases. Respect cancellation without converting an interrupted operation into success.

Retry transient failures at approximately 5 seconds, 30 seconds, and 2 minutes with bounded jitter; cap automatic attempts at four total including the first attempt. Validation failures and unsupported documents do not retry automatically. Manual retry is explicit and logged. Use injectable clock and delay policies so tests need no real sleeps.

## Approval and exports

Approval is transactional: validate the revision, compare the concurrency token, lock that revision, and append activity. Export operates on an immutable approved snapshot. Reopen copies into a new draft revision. Reapproving a new revision does not overwrite earlier export payloads.

CSV export is available in M1, UTF-8 with correct quoting. Neutralize spreadsheet formulas in user-controlled textual cells, including leading =, +, -, @, tabs, and carriage returns after relevant leading whitespace. Preserve numeric columns as validated numbers. Document the escaping policy and test malicious text.

M3 webhook delivery uses an outbox row with a stable export idempotency key and header. Unique revision + destination prevents duplicate logical deliveries. A remote response can be lost after receipt, so delivery is at-least-once; require receiver-side deduplication. Never promise exactly-once networking.

Webhook destinations must be owner-configured HTTPS hosts on an allowlist. Reject loopback, private/link-local/reserved IPs, userinfo URLs, and non-HTTPS schemes; disable redirects. Validate DNS results and enforce destination constraints at connection time or via an egress proxy to mitigate rebinding. Disable arbitrary destination entry in public demo mode. Store signing secrets outside the database; use a documented HMAC envelope and replay window. Treat non-2xx responses as failures, honor bounded Retry-After, and never log authorization headers.
