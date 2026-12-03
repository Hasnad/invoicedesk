# InvoiceDesk

A local invoice review workspace built with .NET 10, Blazor Server, EF Core, and SQLite. Upload a synthetic PDF, review candidate fields beside the source, correct arithmetic, approve a revision, and download its immutable CSV snapshot.

**M1 is implemented. Trusted local use only; no API keys or provider accounts.** Extraction is simulated for exact packaged fixture hashes. Unknown PDFs start with empty fields and require manual entry. There is no live AI, authentication, webhook delivery, background worker, or public deployment in M1.

InvoiceDesk is a working title; brand uniqueness has not been verified. All bundled suppliers, addresses, and documents are fictional. No client invoices or proprietary workflow exports are included.

## Run from a clean checkout

Install the .NET **10.0.404** SDK selected by `global.json` (latest patch in that feature band is allowed). The tested runtime and EF Core packages are **10.0.15**. Git and access to NuGet are needed for initial restore. A PDF-capable browser such as Chromium is recommended.

Run these commands from the repository root:

```sh
dotnet tool restore
dotnet restore --locked-mode
dotnet ef database update --project src/InvoiceDesk
dotnet run --project src/InvoiceDesk --no-launch-profile --urls http://127.0.0.1:3000
```

Open **http://127.0.0.1:3000/invoices**. Startup applies the committed EF migrations and idempotently seeds four invoices. The explicit migration command above is verified and useful before startup; there is no `EnsureCreated` shortcut and no separate seed command to guess. Stop with Ctrl+C.

Default data lives in `src/InvoiceDesk/App_Data/`: a SQLite database and a `documents/` directory outside `wwwroot`. It is ignored by Git. To choose another directory, set `InvoiceDesk__DataDirectory` to an absolute path before running the app. No API credentials or environment file are required. `appsettings.Example.json` documents the optional path configuration.

To get a fresh demo, **stop the application first**, then move `src/InvoiceDesk/App_Data` to a backup location. Restarting creates a new local database and synthetic files. Existing invoices and corrections are preserved on normal restarts.

## Try the workflow

1. Open **Cedar Office / CO-2026-072**. The source and fixture candidate both preserve the incorrect EUR 65.00 total. The validation issue explains that 50.00 + 10.00 − 0.00 is **60.00**. Approval is blocked.
2. Correct Total to 60.00, save the draft, and reload. Your correction persists. Approve to lock revision 1.
3. Download CSV. The file uses approved values, and the activity trail records the returned snapshot.
4. Reopen as a new revision and edit it. The earlier approved CSV remains available and unchanged.
5. Download the **Northstar sample** beside Upload, then upload those exact bytes. The seeded invoice opens instead of creating a duplicate; saved corrections are not overwritten.
6. Upload `samples/unknown.pdf`. Its visible content is not simulated into the form: every candidate field is empty, with a manual-entry explanation. Fill the supplier, invoice details, and line items; use **Use calculated totals**, then save or approve.
7. Open an invoice in two tabs. Save one tab, then try to save the other. The stale tab keeps its text and explains how to reload the latest revision.

| Synthetic source | Candidate outcome |
| --- | --- |
| Northstar Studio / NS-2026-104 | USD 330.00, valid draft |
| Harbor Services / HS-2026-018 | BDT 4,625.00, seeded approved |
| Cedar Office / CO-2026-072 | EUR 65.00 preserved; expected 60.00 flagged |
| Missing supplier / MS-2026-009 | GBP 80.00; approval requires supplier |
| Unknown PDF / MP-2026-011 | Not seeded; empty manual-entry candidate on upload |

The inbox supports supplier/number search, state/currency filters, received-date sorting, and eight-row pagination. Returning from review preserves the inbox query. Overview summaries group amounts by currency. Activity shows UTC timestamps, actor, result, and revision.

## Verify

```sh
dotnet build --no-restore
dotnet test --no-restore
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk
```

The automated suite uses temporary **real SQLite databases**, committed migrations, and the actual PDF parser. It covers rounding, precision/range rejection, missing fields, discrepancy correction, duplicate/racing intake, stale/racing saves, approved edit rejection, reopen, immutable/idempotent CSV snapshots, CSV quoting/formula neutralization, PDF validation, unsafe filenames, page limits, cancellation, and idempotent seeding.

[Verification report](docs/VERIFICATION.md) records executed commands, browser results, environment limitations, and screenshot evidence. Tests are local results, not CI claims.

### Repeat the browser walkthrough

Optional development tools: Python with Playwright and a Chromium executable. The application itself needs neither Python nor Node. The script expects `/usr/bin/chromium` by default; change `INVOICEDESK_CHROMIUM` if needed.

Start a **fresh, isolated** data directory on a second port, leaving your ordinary workspace untouched:

```sh
# POSIX shell; choose a new, empty directory.
InvoiceDesk__DataDirectory="$(mktemp -d)" dotnet run --project src/InvoiceDesk --no-launch-profile --urls http://127.0.0.1:3100
# In another terminal:
python tools/verify_ui.py http://127.0.0.1:3100
```

It exercises the sample workflow, creates additional synthetic invoices to verify pagination, tests stale edits and navigation protection, downloads actual CSVs, and captures 1440×900 / 390×844 screens. It deliberately fails if the starting inbox is not the fresh four-invoice seed. The fixtures are already committed; regenerating them is optional with `python tools/generate_samples.py` and ReportLab 4.4.9.

## Actual application screens

These are captures from the running application with synthetic data, not generated mockups. The review screen shows the Cedar discrepancy; the focused export-history capture shows an approved Harbor revision and its CSV activity.

![Invoice inbox](docs/screenshots/inbox-desktop.png)

![Review with a totals issue](docs/screenshots/review-issue-desktop.png)

![Approved invoice and CSV activity](docs/screenshots/approved-export-desktop.png)

Additional mobile and overview captures are in `docs/screenshots/`.

## Engineering decisions and limits

[Engineering notes](docs/ENGINEERING.md) explain integer-scaled storage, checked decimal arithmetic, concurrency, approval transactions, fixture boundaries, and CSV escaping. Text cells are quoted and formula-like input is prefixed with a single quote; numeric columns remain invariant numbers. Dates are date-only; operational timestamps are UTC.

M1 accepts unencrypted PDFs only, up to 10 MiB and 10 pages. Images are rejected. All four supported currencies have two decimal minor units. Negative credit notes, currency conversion, accounting-policy interpretation, and large-scale inbox querying are outside this demo. PDF rendering depends on browser support; **Open original** offers the full native viewer.

Do not expose M1 on an unrestricted public host: its document, export, and upload flow has no authentication. M2 adds durable jobs and optional live extraction; M3 adds access control and reliable webhook delivery; M4 adds public-demo restrictions, CI, containers, and release preparation. See [TASKS.md](TASKS.md). None of those later milestones is implemented or implied by these screenshots.

The owner has not selected a license; no license grant is assumed.
