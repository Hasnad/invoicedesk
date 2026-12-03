# M1 verification report

Verified on **4 December 2026 (Asia/Dhaka)** in the selected Codex Cloud workspace. These are local execution results, not CI or deployment claims.

## Environment and versions

- Debian 13, Linux x64.
- Initially no .NET SDK. Installed Microsoft's SDK **10.0.404** into a task-owned directory; runtime **10.0.15**. No downgrade from the requested .NET 10.
- EF Core SQLite, Design, and local `dotnet-ef` tool: **10.0.15**; PdfPig **0.1.16**.
- Tests: xUnit **2.9.3**, VS runner **3.1.4**, Microsoft.NET.Test.Sdk **18.12.0**.
- Versioned NuGet lockfiles and `global.json` are committed. Package versions were checked against the NuGet indexes and actually restored.
- Python Playwright and system Chromium were available. ReportLab **4.4.9** generated the original committed fixtures. Python is not an application runtime dependency.

The restricted command sandbox blocked .NET's named mutex initialization (`NuGet-Migrations`). The authorized command runner outside that restriction was used for .NET commands. No filesystem or security configuration was changed. Normal .NET commands in README remain the owner-facing instructions.

## Executed .NET checks

| Command | Result |
| --- | --- |
| `dotnet tool restore` / pinned tool setup | EF 10.0.15 available |
| `dotnet restore --locked-mode` | Passed |
| `dotnet build --no-restore -c Release` | Passed, 0 warnings and 0 errors |
| `dotnet test --no-restore -c Release --logger 'console;verbosity=minimal'` | **30 passed, 0 failed, 0 skipped** |
| `dotnet ef database update --project src/InvoiceDesk` | Committed migration applied successfully |
| `dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk` | No changes since the last migration |
| `git diff --check` | Passed |
| SHA-256 manifest recheck | All 5 committed PDFs match their entries |

Tests use real temporary SQLite files with migrations and separate contexts. Competing intake/save checks use separate tasks. Coverage includes rounding and precision/range failures; approval rejection; cancellation and file validation; exact duplicate isolation; stale edits; immutable approved revisions and exports; CSV quoting and formula-like inputs, including Unicode leading whitespace; and reseeding without overwriting edits. There are no worker/job-claim tests or webhook tests because those features are not in M1.

The host's test runner emits an informational `VSTEST_ARTIFACTS_DIRECTORY` fallback notice without that host variable; the final run supplied a temporary artifacts directory and passed. This did not require application changes.

## Clean checkout reproduction

Cloned local commit `7b19150` into a separate directory with no build output or data. The README tool restore, locked package restore, explicit migration, Release build, and all 30 tests passed there. Starting that checkout created the four-invoice seed without configuration or API keys. The final 15-group browser walkthrough and supplemental checks also passed against that independent checkout. Source behavior was unchanged when the resulting evidence was copied back.

## Browser walkthrough

Ran the Release build with a fresh isolated database and **no API keys**:

```sh
dotnet run --project src/InvoiceDesk -c Release --no-build --no-launch-profile --urls http://0.0.0.0:3000
python tools/verify_ui.py http://127.0.0.1:3000
```

`InvoiceDesk__DataDirectory` selected a new task-owned temporary directory for this verification. The repeatable script assumes a fresh four-invoice seed and writes screenshots plus `docs/ui-results.json`.

**15 walkthrough groups passed, with no JavaScript page errors:**

1. Four persisted seed invoices and loaded styles.
2. Search and preserved inbox filters after returning from review.
3. Cedar total discrepancy blocks approval; corrected draft survives reload.
4. Approval locks fields; actual downloaded CSV includes EUR 60.00; activity records the export response.
5. Reopen creates revision 2; the revision 1 download remains byte-identical.
6. A stale second tab is rejected and retains its unsaved text.
7. Dismissing the unsaved-navigation confirmation preserves the current form.
8. Re-uploading the exact Northstar PDF opens the same invoice.
9. Unknown PDF has no invented supplier, number, currency, or line items.
10. Manual entry, calculated totals, and approval work for the unknown PDF.
11. Unsupported image reports an error; Escape closes and allows reopening the upload modal on the same page.
12. Nine distinct synthetic invoices paginate across two pages.
13. No-results state and Clear filters work.
14. At **390×844**, inbox, overview, activity, and review have no page-level horizontal overflow; mobile menu and sequential form Tab navigation work. The inbox/activity tables scroll inside their containers.
15. Activity displays persisted review/export events.

Supplemental checks also verified ten consecutive Tab presses cannot reach application controls behind the native upload dialog, Escape closes it, PDF responses carry `application/pdf`, `nosniff`, and a sandbox CSP, and unapproved-revision exports / unknown sample names return HTTP 404.

During verification, static-asset loading outside the Development profile, newly replaced EF line tracking, and an absolutely positioned screen-reader label causing mobile overflow were corrected. The final listed checks ran after those fixes.

## Actual screenshots

- [Populated inbox, desktop](screenshots/inbox-desktop.png) — fresh four-invoice seed.
- [Totals discrepancy review, desktop](screenshots/review-issue-desktop.png) — original EUR 65.00 and highlighted expected EUR 60.00.
- [Approved revision and CSV history, desktop](screenshots/approved-export-desktop.png) — focused capture of the approved Harbor revision and its CSV activity.
- [Inbox, mobile](screenshots/inbox-mobile.png) — the nine-invoice pagination scenario.
- [Review, mobile](screenshots/review-mobile.png).
- [Overview, desktop](screenshots/overview-desktop.png) and [mobile](screenshots/overview-mobile.png).
- [Activity, mobile](screenshots/activity-mobile.png).
- [Empty search](screenshots/empty-search-desktop.png).

Screens were captured from actual Chromium rendering. The export-history capture focuses on the application panels to avoid native PDF-plugin artifacts in full-page captures. Browser screen capture is not a measured model-accuracy result or a full accessibility certification.

## External blocker and remaining boundaries

GitHub CLI authentication was invalid. The direct `gh api user --jq .login` check returned **HTTP 401 Bad credentials**. No GitHub repository was created, no code was pushed, and no PR exists. Local source, review diff, and an archive are prepared independently; repository creation/push require a working user connection.

M1 is a trusted local, single-user demo. There is no authentication, live extraction, durable job recovery, webhook, public-demo isolation, Docker, deployment, or CI. Native PDF rendering was checked in Chromium only. No live provider calls, client invoices, credentials, or workflow exports were used. License selection remains with the owner.
