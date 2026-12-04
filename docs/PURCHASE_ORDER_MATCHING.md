# Purchase-order matching and business duplicates

InvoiceDesk compares reviewed invoices with workspace purchase orders and surfaces possible duplicate bills across different files. Matching never rewrites invoice amounts. Approval stores the check result, reviewer, timestamp and any exception reason alongside the immutable financial revision.

## Run the sample

```sh
python3 tools/local_setup.py --start
```

Sign in using the generated owner values in ignored `.env.local`. Open **Purchase orders** to inspect the seeded `PO-NS-2026-104` for fictional Northstar Studio. The original [sample order](../samples/purchase-orders/northstar.json) has two items, USD prices, zero quantity tolerance and a USD 0.01 unit-price tolerance. Startup preserves existing terms and closed status.

1. Review **Northstar Studio / NS-2026-104**. Select `PO-NS-2026-104` and explicitly map Design consultation to `CONSULT`, and Asset preparation to `ASSETS`.
2. Choose **Run business checks**. Both items match. Save/approve and download **Review JSON** from Approved business reviews.
3. Upload `samples/northstar-scan.png`. It has different source bytes but the same supplier and invoice number, so the review shows a potential business duplicate. Inspect the linked record before entering a justification or correcting its identity.
4. To demonstrate an order exception, create a fictional Cedar Office order for three units at EUR 12.50. The sample invoice bills four units. Correct its arithmetic total from EUR 65.00 to EUR 60.00 explicitly, map the line, and run checks. Approval requires a fresh assessment and a reason for exceeding the order quantity.

![Purchase-order terms](screenshots/purchase-orders-desktop.png)

[Matched invoice](screenshots/purchase-match-desktop.png) · [Overbilling exception](screenshots/purchase-exception-desktop.png) · [Business duplicate](screenshots/business-duplicate-desktop.png) · [Mobile review](screenshots/purchase-review-mobile.png)

## Matching decisions

Owners create orders and close/reopen them; operators can read terms, map invoice lines, review warnings and approve with a justification. Every operation resolves current account/workspace permissions on the server. Foreign order IDs, item mappings and historical review downloads are rejected without exposing another workspace's data.

Order numbers are unique within a workspace after normalization. Terms and items are immutable: create a replacement order to change supplier, currency, quantities, prices or tolerances. Status changes use a version token and append owner activity. A closed order requires a review exception rather than silently appearing as an ordinary match.

| Check | Behavior |
| --- | --- |
| Item identity | The reviewer chooses an order item for each invoice line. Text similarity does not select or alter mappings. Foreign or inconsistent item IDs are rejected. |
| Quantity | Sum all invoice lines mapped to the same item, add other invoices' current approval reservations, and compare against ordered quantity plus tolerance. Equality at the boundary passes. |
| Unit price | Compare the absolute decimal difference per invoice line against the order's unit-price tolerance. Both excess and unexpected lower prices outside tolerance are visible. |
| Tolerances | Absolute units per order item and absolute price per unit, not percentages. Up to four decimals; quantities/tolerances up to 1 million and prices/tolerances up to 1 billion. Stored as scaled integers. |
| Partial invoice | Unbilled order items are listed as missing from this invoice, with an informational label. Partial invoices are allowed. |
| Unmatched invoice item | An invoice line without an item mapping is a business warning when an order is selected. |
| Supplier | A normalized supplier mismatch is a business warning. |
| Currency | A mismatch is shown explicitly. Unit prices are not compared across currencies; no FX conversion is performed. |
| Financial arithmetic | Existing required-field, precision, rounding, totals and currency rules remain mandatory and cannot be overridden by a business exception. |

A quantity reservation comes from each **other invoice's latest approved revision**. Reopening retains the prior reservation until replacement approval. Reapproval replaces that invoice's contribution rather than counting every revision; changing/removing its order releases the old order reservation. Quantities from an explicitly acknowledged currency exception still consume the mapped item units; monetary amounts are never combined across currencies.

These are review reservations, not payment or goods-receipt records. Replacing a reservation does not retract an earlier CSV or remote webhook receipt. Previously approved financial exports stay immutable. Three-way matching, payment execution, tax reconciliation, returns, supplier master data and external order imports are outside this feature.

## Duplicate identities

The warning key combines supplier name and invoice number after Unicode NFKC normalization, invariant uppercase, and removal of characters other than letters/digits. Case, punctuation, spacing and compatibility-width differences therefore match; accents remain meaningful. This is a documented heuristic, not legal supplier identity or a financial uniqueness constraint.

Candidates are restricted to the current workspace, other invoice IDs and different file hashes. Current saved drafts and historical approved identities are inspected, with at most one displayed candidate per document. A renamed/reopened draft does not hide its old approved identity. Duplicate warnings can span currencies, which remain individually labeled; no amounts are summed. Exact file duplicates still reopen the existing record without extraction.

False positives are possible, for example two legitimately different invoice-number formats that normalize to the same key. The application never merges, deletes or pays a suspected duplicate. Reviewers must inspect and resolve the identity or justify the warning.

## Approval and audit

Approval takes a SQLite write transaction before reading order terms, other approvals and duplicate candidates. It recomputes checks against the submitted draft and current workspace records, then freezes the revision, CSV, activity and business report in the same transaction. Competing approvals cannot both consume the same remaining quantity without a fresh exception acknowledgement.

Any business warning requires a fingerprint of the current assessment and a trimmed **10–500 character** reason. Changes to invoice data, mapping, order status, displayed reservation quantities or duplicate evidence invalidate a stale acknowledgement. The UI clears draft acknowledgements on relevant field changes. A SHA-256 fingerprint detects changes; it is not an authorization credential or external attestation.

Approved review reports are immutable SQLite snapshots with the exact warnings, comparisons, duplicate references, reviewer, UTC timestamp and reason. Reopening does not change prior report downloads. Approvals from before this migration have no retrospective report; the UI says so rather than inventing historical checks. Order terms/items and business review updates are protected by database triggers as well as service rules.

Business metadata is excluded from provider extraction and the existing v1 webhook JSON. Purchase-order references, assessment tokens and exception reasons remain in the protected local review evidence. Financial CSV and existing webhook snapshot bytes are preserved.

## Verification

```sh
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
python3 tools/verify_compose.py --recreate
```

For browser checks, start a **fresh disposable native database** with `InvoiceDesk__DataDirectory` set, then run `python3 tools/verify_purchasing_ui.py http://127.0.0.1:3000`. The script requires Python Playwright and Chromium. It changes only synthetic records and provisions a synthetic operator. Other browser scripts use separate disposable databases; the delivery script targets the local Compose stack.

### Recorded results — 4 December 2026

- SDK 10.0.404 and EF/runtime 10.0.15 retained; locked restore succeeded; Release build had zero warnings/errors; **169 automated tests passed**.
- Migration drift reported no pending changes; all eight synthetic document hashes passed. The original order fixture seeded idempotently and retained its closed state across restarts.
- **45 browser groups passed with no page errors:** 15 invoice, six image/settings, four extraction/restart, seven account/isolation, five delivery and eight purchasing groups. Desktop 1440px and mobile 390px were verified. The mobile matching table scrolls within its container and keyboard arrows reveal the price columns without page overflow.
- Real migration from the preceding schema preserved approved totals, CSV bytes and outbox snapshots without fabricating historical reviews. All **three existing Compose outbox payload hashes** were compared before/after upgrade and remained identical.
- Actual local n8n delivery and operator recovery passed after the upgrade. Compose health, image codecs, non-root execution, seeded order visibility and named-volume persistence are checked by the smoke verifier.

[Browser results](purchasing-ui-results.json) · [Behavior tests](../tests/InvoiceDesk.Tests/PurchasingTests.cs)

The Cloud Docker host initially had very little free disk. Disposable build cache, superseded task images and prior temporary publish output were removed while preserving data volumes. Local container verification used host-published Release output with the pinned runtime image; the unchanged multi-stage Dockerfile is built by exact-head CI. A transient local MSBuild restore worker failure was resolved by retrying with one node (`-m:1 /nr:false`). No new dependency or SDK downgrade was introduced.

Only synthetic inputs and local services were used. No external receiver/provider, public deployment, independent review, matching accuracy rate or production workload performance is claimed.
