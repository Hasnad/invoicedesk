# Durable extraction jobs

Uploads persist an empty draft, one extraction job, and intake activity in one SQLite transaction after PDF validation. The response does not wait for extraction. SHA-256 uniqueness returns an existing invoice without another job or any reset of reviewed fields. Files remain outside the web root. A file write or database save failure removes the new file; an abrupt process crash before database commit can leave an unreferenced file. Filesystem garbage collection is not implemented.

## State and ownership

The hosted worker polls every second and processes one eligible job at a time. Each operation uses its own context. A short SQLite write transaction selects an eligible queued job or expired processing lease, then claims it with a conditional update of state, due time, and the previous lease token. Competing workers cannot both win. A fresh random token and two-minute expiry identify each claim. No provider request runs inside a database transaction.

Completion checks the active token, unexpired lease, expected invoice version, current revision, and draft state inside a write transaction. Applying candidate fields, completing the attempt, moving the invoice to review, and appending activity commit together. An expired or cancelled worker cannot overwrite a newer result or a human edit. Invoice detail reads use a deferred SQLite read transaction to keep the document, job, and attempt history consistent while a worker commits.

| Job state | Invoice behavior |
| --- | --- |
| Queued | Waiting for the next eligible attempt; editing and approval locked. |
| Processing | Worker owns a lease; editing and approval locked. |
| Completed | Fixture candidate available for review, or empty manual entry for an unknown PDF. |
| Failed | Automatic processing stopped; operator can retry or choose manual entry. |
| Cancelled | Lease invalidated; manual entry available. |

The review page refreshes queued/processing state every second. It stops replacing the draft once review is available, preserving unsaved human input. The inbox exposes queued, processing, and failed filters. Validation errors appear when review is available.

## Failure and recovery

- Transient failures retry after approximately 5, 30, and 120 seconds, with ±10% jitter. Four total automatic attempts include the initial attempt. `TimeProvider` and the retry policy are injectable.
- Invalid candidate values and typed permanent failures stop immediately. Unknown demo hashes complete with empty manual entry; they do not retry or invent fields.
- Provider calls have a 30-second cancellation deadline, shorter than the lease. This implementation does not renew leases; longer-running providers would need a revised timeout/lease strategy.
- Host shutdown leaves an interrupted lease durable. A restarted worker reclaims it after expiry, records `LeaseExpired`, and consumes the next attempt. Four interrupted claims exhaust the budget without a fifth provider call.
- Cancel-and-enter-manually invalidates the lease and changes the invoice version immediately. An in-flight provider may continue until its deadline, but its result is rejected. No request to an external provider exists in the current demo.
- Explicit retry starts a new four-attempt cycle only for an unchanged failed job. Old attempt records remain. Completed, cancelled, edited, and approved drafts cannot be retried over human work.
- Attempt history contains provider kind, UTC timing, and fixed result codes. Provider exception messages, document text, and credentials are not persisted or logged. The review page displays the latest 20 attempts; retention cleanup is not implemented.

The upgrade migration adds jobs and attempts without re-extracting existing invoices. Fresh sample seeding uses the same queue processor to prepare review examples before startup; existing records are never reseeded. The worker continues pending user work after startup.

## Verification

On 4 December 2026, the Release suite passed **45 tests**, including **15 new queue cases**, against real temporary SQLite databases. Queue tests use a fake clock and fixed retry delays without sleeps. They cover competing claims, rollback on job insertion failure, lease expiry, stale completion, shutdown, manual cancellation/retry, transient/permanent failures, sanitized diagnostics, version protection, and upgrading an existing review database.

```sh
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
```

The existing **15 browser workflow groups** passed with background extraction, covering draft corrections, approval/export/reopen, duplicates, manual entry, stale tabs, keyboard navigation, and desktop/mobile layouts. The upload helper waits until background processing enables review.

```sh
# Against a fresh four-invoice instance:
python3 tools/verify_ui.py http://127.0.0.1:3000
# Starts and stops its own isolated application, with dotnet on PATH:
python3 tools/verify_queue_ui.py
```

The queue browser script passed **four additional groups**, with no JavaScript page errors. It prepares synthetic queued, failed, and interrupted lease records while its disposable application is stopped, then tests actual UI controls and the real hosted worker. This controlled fault injection does not represent a live-provider outage. Restart recovery is exercised by stopping and restarting the application process with an expired persisted lease.

[Queue browser results](queue-ui-results.json) · [Existing workflow results](ui-results.json) · [Queue tests](../tests/InvoiceDesk.Tests/ExtractionTests.cs)

![Queued extraction](screenshots/extraction-queued-desktop.png)

[Failed extraction](screenshots/extraction-failed-desktop.png) · [Mobile processing](screenshots/extraction-processing-mobile.png) · [Recovered attempt history](screenshots/extraction-recovered-desktop.png)

GitHub CI runs the complete test suite, migration and fixture checks, and a clean Compose startup/recreation against the PR head. Its result is recorded on the linked feature PR. The original #4 delivery was fixture-only. [Issue #5 extraction notes](IMAGE_AND_LIVE_EXTRACTION.md) describe image intake and the optional provider, including nullable amounts and a 25-second provider deadline inside the worker deadline. [Accounts and workspace isolation](ACCOUNTS_AND_WORKSPACES.md) now protect user-facing job controls. The trusted background worker processes queued work across workspaces; webhook delivery remains separate.
