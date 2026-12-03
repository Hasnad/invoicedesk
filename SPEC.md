# Product specification

## Positioning

InvoiceDesk is an invoice intake and review application for a small operations team. Its portfolio value is the complete path from an imperfect document to an approved, traceable export. Target roles include .NET full-stack developer, backend developer, and automation engineer.

## Primary workflow

1. Upload a synthetic PDF, PNG, or JPEG invoice.
2. Validate the file and create a durable extraction job.
3. Extract candidate data using Demo mode or an explicitly configured live provider.
4. Show the document beside editable candidate fields and validation issues.
5. Correct data, save a draft, and approve a valid invoice.
6. Download a CSV or queue a webhook delivery.
7. Inspect activity and retry recoverable failures.

## Milestone-one boundary

M1 is a local-only, single-user demo. It accepts PDF files only and uses packaged synthetic fixtures for extraction. It must clearly reject unsupported uploads, including images, until M2 adds them. Recognized fixture hashes map to known expected values; unknown files move to manual entry with a visible explanation. Do not invent an extraction result for an arbitrary document.

M1 includes a seeded invoice inbox, review screen, draft editing, totals validation, approval, CSV download, and an activity trail. All screens use actual persisted state. Authentication and network AI calls are excluded from this milestone.

## Screens

### Overview

Show invoice counts by workflow state, recent activity, a review queue, and actionable links. Display monetary totals grouped by currency; never sum different currencies into an unlabeled number. Compare periods only when data exists. No decorative charts with fabricated values.

### Invoice inbox

Columns: supplier, invoice number, received date, total and currency, processing state, and issue count. Search supplier/invoice number; filter by state and currency; sort by received date. Paginate. Include upload, loading, empty, and error states. Preserve useful filters when returning from review.

### Invoice review

Desktop: approximately 55% document, 45% form. Fields: supplier name, supplier email, invoice number, invoice date, optional due date, ISO currency code, line items, subtotal, tax, discount, and total. Each line has description, quantity, unit price, and line total. Highlight missing required values and inconsistent arithmetic. Keep financial checks separate from model-reported confidence.

Actions: Save draft, Approve, Download CSV. Approved content is locked. Reopen creates a new review revision; previously exported snapshots remain immutable. Warn before leaving with unsaved edits.

### Activity and exports

Show timestamp, actor, action, result, and revision. M3 adds export attempts, next retry time, and an operator-triggered retry for failed deliveries. Errors must be useful without exposing secrets or full provider response bodies.

### Settings, added after M1

Demo/live extraction selection, provider readiness, export destination, and connectivity status. Show saved-secret presence without returning the secret. Only an authorized owner may change integrations.

## State and validation

Extraction state: Queued → Processing → NeedsReview, or Failed; unsupported unknown M1 documents go directly to NeedsReview with empty candidate fields. Review state is Draft or Approved and independent of extraction state. Export state is None, Pending, Delivered, or Failed for a specific approved revision.

Approval requires supplier, invoice number, invoice date, recognized supported currency, at least one valid line, nonnegative supported amounts, and consistent totals. Negative credit notes are outside MVP and must be rejected with an explanation. Treat invoice dates as dates, not UTC instants. Store operational timestamps in UTC.

## Final MVP acceptance criteria

- A clean checkout can run the demo without API keys.
- Sample documents yield the documented expected fields in Demo mode.
- Unknown documents are never presented as successfully extracted in Demo mode.
- Corrections survive reload; approval enforces validation and optimistic concurrency.
- CSV exports correspond exactly to the selected approved revision.
- Live provider failures are recoverable and never become fake successes.
- Webhook retries do not create a second logical export.
- Operators can inspect state, issues, and activity without reading logs.
- The UI works with keyboard navigation at desktop and narrow mobile widths.
- A deployed public demo cannot accept arbitrary uploads, network destinations, or paid AI calls.

## Explicitly deferred

IMAP intake, real CRM adapters, OCR training, multi-tenant SaaS, subscriptions, accounting/tax advice, payment handling, credit notes, foreign exchange conversion, mobile apps, and Kubernetes. Generic webhook export is the first integration; an n8n workflow can consume it later.
