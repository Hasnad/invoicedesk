# InvoiceDesk

An invoice review workspace built to demonstrate practical .NET engineering: document uploads, AI extraction, human review, background processing, and reliable delivery to another system.

**Status: planning starter pack. No application has been implemented yet.** This README must be updated as features are completed. Do not present planned features as working software.

## Product story

A finance operator receives an invoice, uploads it, checks the extracted fields beside the original document, corrects any errors, and approves it for export. An activity trail explains what happened and when. Failed extraction or delivery can be retried without creating duplicate exports.

The app is inspired by the author's experience building email and invoice processing automations. This public implementation uses synthetic documents and independent code; it does not contain client data or proprietary workflow exports.

## Planned highlights

- A polished inbox with search, filters, and meaningful processing states.
- Side-by-side document review and editable invoice fields.
- A deterministic demo extraction provider that works without credentials.
- An optional live AI extraction provider with server-side credentials.
- Decimal-based totals validation, currency-aware summaries, and duplicate detection.
- Durable background jobs, bounded retries, and an export outbox.
- CSV export and a generic webhook integration suitable for connecting to n8n.
- A resettable public demo with synthetic data and restricted capabilities.

## Intended stack

ASP.NET Core on .NET 10, Blazor Web App with server interactivity for the review workspace, EF Core with SQLite, scoped services, and a hosted background worker. One application project organized into folders; add one separate test project for meaningful behavioral tests. Verify SDK and package compatibility before implementation and pin matching stable dependencies.

## Start developing

1. Read `AGENTS.md` and `SPEC.md`.
2. Follow milestones in `TASKS.md`; begin with M1 only.
3. Use `DESIGN.md` for the visual direction and `DATA_AND_PROCESSING.md` for processing rules.
4. Follow `DEMO_AND_VALIDATION.md` before calling a milestone complete.

There are no application run commands yet. After scaffolding, document the exact restore, migration, seed, run, and test commands verified against the actual repository.

## Planned repository structure

```text
InvoiceDesk.sln
src/InvoiceDesk/
  Components/{Layout,Pages,Shared}/
  Data/{Entities,Migrations}/
  Features/{Invoices,Extraction,Exports,Dashboard}/
  Services/
  Workers/
  wwwroot/
tests/InvoiceDesk.Tests/
samples/
docs/screenshots/
```

## Portfolio evidence to add after implementation

- Screenshot of the inbox and the document review page, using real rendered application screens.
- A 60–90 second walkthrough: upload, extract, correct, approve, export, inspect a retry.
- Local setup verified from a clean checkout.
- Tests and CI results for the important failure paths.
- Honest implementation notes, known limitations, and the demo/live extraction distinction.
- Live URL only after deployment; do not add placeholder badges or invented metrics.

Do not choose a license on the owner's behalf. Leave a clearly documented license decision until the owner selects one.
