# Demo fixtures and validation plan

## Synthetic sample set

Create these documents during M1. Use original layouts, fictional suppliers, and reserved `.example` email addresses. These are expected test fixtures, not measured AI results.

| Sample | Fields and expected outcome |
|---|---|
| Northstar Studio, NS-2026-104 | USD; 2 × 125.00 and 1 × 50.00; subtotal 300.00, tax 30.00, discount 0.00, total 330.00; approval valid |
| Harbor Services, HS-2026-018 | BDT; 3 × 1500.00; subtotal 4500.00, tax 225.00, discount 100.00, total 4625.00; approval valid |
| Cedar Office, CO-2026-072 | EUR; 4 × 12.50; subtotal 50.00, tax 10.00, discount 0.00; document total 65.00; extracted total preserves 65.00 and review flags expected 60.00 |
| Missing supplier | GBP; 1 × 80.00; total 80.00; supplier missing; approval blocked until corrected |
| Unknown PDF | Valid PDF whose hash is not in the manifest; no simulated fields; manual entry required |

Choose fixed invoice dates and optional due dates. Re-upload the identical Northstar PDF to demonstrate duplicate handling; do not create a byte-different file and call it a hash duplicate. In M2 add synthetic images and malformed/oversized upload fixtures.

## Meaningful automated checks

- Money: rounding boundaries, overprecision/range rejection, quantities, tax/discount arithmetic, and mixed-currency summary isolation.
- Review: missing fields, incorrect totals, approved edit rejection, reopen/new revision, and stale-write detection.
- Intake: exact duplicate, spoofed content type, invalid signature, oversized content, unsafe filename, and unknown fixture behavior.
- CSV: quotes, commas, newlines, formula-like text, and stable approved revision data.
- Worker, from M2: simultaneous claim attempts, crash/restart, expired lease, cancellation, and transient/permanent provider failures.
- Security/integration, from M3: unauthenticated requests, cross-workspace file/record access, role checks, unsafe destinations, stable idempotency key, and retry after lost acknowledgement.

Use unit tests for deterministic rules and integration tests with a real temporary SQLite database for persistence, transactions, uniqueness, and worker claims. Do not replace SQLite with EF's in-memory provider for relational behavior tests.

## Manual walkthrough

1. Start from a clean local database using documented commands.
2. Verify seed examples, inbox filters, and review links.
3. Upload the known USD fixture and inspect the source and candidate fields.
4. Save a correction and reload to verify persistence.
5. Open the discrepancy fixture; verify approval is blocked, correct the total, then approve.
6. Download CSV and compare fields and amounts to the approved revision.
7. Upload the same source again; confirm it opens the existing record.
8. Upload an unknown PDF; verify explicit manual entry rather than invented extracted data.
9. Test keyboard navigation, focus, empty search state, and narrow viewport.
10. Later milestones: stop/restart during a job and simulate an export receiver failure; verify recovery and event history.

## Demo release boundary

M1 is trusted local use only. A public demo requires M3 access controls and M4 restrictions. Disable arbitrary file uploads, paid provider requests, arbitrary outbound HTTP, credential editing, and persistent cross-visitor data. Keep sample documents and stored files isolated per demo session. Enforce restrictions on the server, including direct endpoint calls.

## Suggested walkthrough video

0–15 s: inbox and processing states. 15–40 s: inspect a source document and correct its fields. 40–60 s: validate, approve, and export. 60–90 s: inspect activity and show an integration retry if M3 is complete. Narrate only completed features.
