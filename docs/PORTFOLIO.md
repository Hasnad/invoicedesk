# Portfolio evidence

InvoiceDesk's portfolio story is the complete path from an imperfect document to a reviewed, approved and traceable export. [CV summary](CV_SUMMARY.md) · [Architecture decisions](ENGINEERING.md) · [Feature delivery and merged PRs](ROADMAP.md).

## Recorded application

[Watch the captioned walkthrough](demo/invoicedesk-walkthrough.mp4) · [Step-by-step guide and reproduction](WALKTHROUGH.md) · [Capture report](demo/walkthrough-results.json)

The 69-second recording and these four captures were produced from the running application at source commit `f0e16e4dc7cf8d0119b059341eaf3dceb05eb0d3`. This documentation update changes no application behavior. The video shows desktop review; mobile is a separate actual browser capture. Captions sit below the recorded app rather than replacing its content.

| Capture | What is visible |
| --- | --- |
| [Desktop inbox, 1440px](screenshots/portfolio-inbox-desktop.png) | Four persisted seed invoices and the restricted-profile banner |
| [Desktop review, 1440px](screenshots/portfolio-review-desktop.png) | Decoded JPEG, truthful fixture provenance and the EUR 65.00/60.00 discrepancy |
| [Approved revision, 1440px](screenshots/portfolio-approved-desktop.png) | Locked EUR 60.00 revision, business exception evidence and revision/export history |
| [Mobile review, 390px](screenshots/portfolio-review-mobile.png) | Revision 2, preserved prior evidence and keyboard focus; no horizontal page overflow |

These are screenshots of real persisted states. No generated UI mockups or real client documents are included.

## Verification index — 4 December 2026

The current update reran locked restore, Release build, all **191 automated tests**, model-drift and fixture checks. Release build reported zero warnings/errors; the model had no pending changes and all eight document hashes matched. The capture exercised **nine asserted workflow checks**, with no browser page or console errors. A full video decode, metadata/hash checks and local documentation-link checks validate the published artifacts.

The preceding application release (#9 / PR #18) verified the following **53 browser groups**. Those results remain evidence for the unchanged application; this documentation update does not claim to have rerun every earlier browser script.

| Area | Groups | Results / recovery evidence |
| --- | ---: | --- |
| Invoice review/export | 15 | [Results](ui-results.json): arithmetic, stale tabs, duplicate intake, manual entry, immutable exports and navigation |
| Image intake/settings | 6 | [Results](image-ui-results.json): decoded PNG/JPEG, nullable values, malformed input and truthful provenance |
| Extraction queue/restart | 4 | [Results](queue-ui-results.json): persisted synthetic failure/lease injection, cancellation, retry and real process restart |
| Accounts/workspaces | 7 | [Results](account-ui-results.json): owner/operator controls, two-workspace isolation and already-open revoked circuits |
| Signed local delivery | 5 | [Results](delivery-ui-results.json): actual stopped receiver, retry, fixed payload, signature rejection and durable deduplication |
| Purchase orders/duplicates | 8 | [Results](purchasing-ui-results.json): explicit mapping, exceptions, immutable reports, roles and mobile controls |
| Restricted visitor profile | 8 | [Results](public-demo-ui-results.json): isolated visitors, source denial, sample-only entry, reset/expiry and end visit |

[PR #18's exact-head CI run](https://github.com/Hasnad/invoicedesk/actions/runs/47253620803) passed build/tests and both clean Docker Compose smoke/recreation jobs before merge. The restricted smoke additionally checked actual cgroup-v2 memory/CPU/PID limits; the normal stack verified signed n8n/PostgreSQL receipts and persistence. This update follows the same three-job CI gate, with its final result linked from [PR #19](https://github.com/Hasnad/invoicedesk/pull/19) and the parent tracker.

## Commands

```sh
dotnet tool restore
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
python3 tools/verify_dependencies.py
```

Startup, generated credentials and named volumes are documented in [local development](LOCAL_DEVELOPMENT.md); isolated no-account startup is documented in [restricted demo](PUBLIC_DEMO.md). Browser scripts need Playwright/Chromium and deliberately change synthetic test state. Some require a fresh four-invoice database; use their documented disposable instance rather than an active workspace.

```sh
# Against the corresponding already-running local profile:
python3 tools/verify_compose.py --recreate
python3 tools/verify_public_demo.py --recreate
python3 tools/verify_delivery_ui.py http://127.0.0.1:5080
python3 tools/verify_public_demo_ui.py http://127.0.0.1:3003
# Starts its own isolated app and exercises restart recovery:
python3 tools/verify_queue_ui.py
```

## Verification boundaries

- Sample extraction is deterministic hash matching. OpenAI behavior is tested with fake HTTP responses; paid account/model compatibility and extraction quality have not been measured.
- The local n8n workflow proves signed receipt storage and stable-key deduplication. External HTTPS receivers and downstream CRM/accounting actions have not been verified.
- Source bytes/access checks pass for PDFs, but headless Chromium PDF iframe rendering is visually limited. The new walkthrough uses a decoded JPEG so the actual source remains visible.
- The local Docker daemon is rootless without cgroups; kernel resource-cap enforcement is verified on the standard CI runner. Local container checks used Release publish output with the pinned runtime because the 32 GB VFS workspace cannot retain duplicated SDK/container layers comfortably. CI builds the checked-in multi-stage Dockerfile from clean checkout.
- One earlier proxied browser attempt disconnected; its complete repeat passed without application restart or page/console errors. The earlier cause was not captured. [Detailed #9 record](PUBLIC_DEMO.md).
- No load test, production throughput claim, independent security review, compliance certification or public deployment is included. A hosting destination has not been selected. Public-mode retention is logical cleanup, not forensic erasure.

The feature guides retain their historical milestone counts and boundaries; they are dated evidence rather than a claim that the original M1 still describes the current release. [Current architecture](ENGINEERING.md) and [roadmap](ROADMAP.md) provide the consolidated view. [License status](LICENSE_STATUS.md).
