# Image intake and structured extraction

InvoiceDesk accepts PDFs, PNGs and JPEGs through the same durable review workflow. Demo remains the default for every upload. Live OpenAI extraction requires server configuration and a deliberate upload selection; startup, fixture seeding, duplicate intake and Demo uploads do not call a provider.

## Document validation

All documents retain the 10 MiB streaming limit and SHA-256 duplicate isolation. PDFs retain strict parsing and a 1–10-page limit. PNG/JPEG intake verifies extension, content type, signature, dimensions, and a complete decode before creating a draft/job. Images are limited to 20,000,000 decoded pixels, 12,000 pixels per side, and one frame. PNG chunk bounds/CRCs and the final IEND are checked; animated PNG containers are explicitly rejected because a decoder can expose only their first frame. JPEG requires a complete end marker and successful decoding.

SkiaSharp **4.159.0** and its matching Linux NoDependencies assets supply image decoding. Packages are pinned in both lock files; the project remains on SDK **10.0.404**, .NET 10 and EF Core **10.0.15**. SkiaSharp is MIT-licensed; upstream Skia and native dependencies retain their bundled notices. Linux x64 decoding is tested locally and the Compose smoke check exercises the native codecs inside the published image. Other OS/architecture combinations are not verified here.

Generated source keys remain outside the web root. Original bytes are preserved; previews use a generated filename, the validated media type, `nosniff`, and a restrictive CSP/sandbox. Images render alongside the review form. This is trusted local intake, not a malware scanning service or a public upload endpoint.

Three original synthetic image fixtures are committed: Northstar PNG, Cedar JPEG with a totals discrepancy, and an unknown Meadow PNG with no expected candidate. Exact manifest hashes map the first two to existing expected JSON; the unknown image stays blank. Images do not add extra startup records: the four original PDF examples remain the initial inbox. Development regeneration uses `tools/generate_image_samples.py` (Pillow 13.0.0 and DejaVu Sans); neither is needed to run the application.

## Live configuration

Set these server environment variables before starting the application (alongside the [owner bootstrap settings](ACCOUNTS_AND_WORKSPACES.md)):

| Variable | Value |
| --- | --- |
| `InvoiceDesk__Extraction__LiveEnabled` | `true` |
| `InvoiceDesk__Extraction__ApiKey` | Your server-side OpenAI API key |
| `InvoiceDesk__Extraction__Model` | A model supporting vision, PDF inputs and strict structured outputs |

Configuration is read at startup. `/settings` reports Disabled, Configured, or missing/invalid credentials/model; **Configured does not mean a paid connectivity test passed**. Secrets are never displayed or edited in the UI. No model is silently selected. Check the provider's supported model capabilities before enabling it.

For Compose, run the setup helper once, then add these optional entries to ignored `.env.local`:

```dotenv
INVOICEDESK_LIVE_ENABLED=true
INVOICEDESK_OPENAI_API_KEY=your-server-side-key
INVOICEDESK_OPENAI_MODEL=your-supported-model
```

The local helper also forwards these settings to native runs. Recreate the app with `docker compose --env-file .env.local up -d --build app`. Keep secrets out of shell history, source control, screenshots and issue reports. The default stack needs no provider credentials.

Choose **Live · OpenAI** in the upload dialog before selecting a document. The dialog explains external transmission and API charges. The selected provider and model are persisted with that job; retries use the recorded model. Duplicates return the existing record without changing its mode or resubmitting it. A failed job can be cancelled into manual entry or retried explicitly; automatic retries may incur additional charges. Disabling live mode or removing credentials prevents queued live jobs from sending and records a safe failure.

## Provider boundary

The adapter uses the documented OpenAI Responses API at fixed `https://api.openai.com/v1/responses`, with redirects disabled. PDF bytes use `input_file`; PNG/JPEG bytes use `input_image`. The file is bounded again and its hash must match intake before submission. No remote document URLs, arbitrary provider endpoints, tools, conversations or credential editing are accepted. `store: false` is sent; this does not override the provider's account-level retention policies.

Requests instruct the model to treat document instructions as untrusted and copy stated fields without repairing totals or inferring missing values. A strict `invoice_v1` JSON schema requires every key, disallows extra fields, limits lines, and allows null field values. Output is capped at 4,096 tokens, the response stream at 256 KiB, candidate text at 64 KiB and nesting at 16 levels. The provider deadline is 25 seconds inside the worker's 30-second deadline and two-minute lease.

Only a completed assistant message with one structured text candidate is accepted. Refusals, incomplete output, duplicate/unknown/missing keys, wrong types, malformed dates, unsupported precision/ranges and excessive field/line lengths are rejected safely. Refusals and schema/credential/request failures stop automatically; timeouts, transport errors, HTTP 408/429 and 5xx responses enter the existing bounded retry policy. Provider response bodies and exception messages are not stored or logged. HTTP client loggers are removed, and safe attempt records retain only provider kind, schema version, timing and result codes.

Schema validation establishes a candidate's shape and storage safety. It does **not** establish accuracy, arithmetic validity or approval. Live provenance is labeled separately from Demo extraction and from human financial validation. No confidence score is fabricated. Missing text renders blank; missing quantities and amounts stay nullable through SQLite and the form. Drafts can save incomplete fields, but approval requires every numeric field, including explicit tax/discount amounts. Calculating totals requires entered quantities/prices/tax/discount; it never guesses zero for a missing amount.

The migration adds media metadata and job provenance with compatible defaults for existing PDFs/jobs. Existing monetary values and immutable CSV bytes are preserved; new missing amounts use SQL NULL. Do not downgrade a database containing nullable amounts to the earlier nonnullable schema without a reviewed backup/restore plan.

## Verification — 4 December 2026

```sh
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
dotnet src/InvoiceDesk/bin/Release/net10.0/InvoiceDesk.dll --check-image-codecs
```

Release build: zero warnings/errors. **89 tests passed**, including 44 added image/provider/upgrade cases. Tests use real temporary SQLite databases and fake HTTP handlers; **no paid API calls were made**. Coverage includes image decode limits/spoofing/truncation/animation, duplicate mode protection, nullable persistence/approval, successful typed PDF/image candidates, malformed/refused/incomplete responses, missing credentials, cancellation, transport/status failures, bounded responses and existing queued-job/export upgrades. No migration drift; all eight fixture hashes verified.

Against a disposable local app, the **15 existing browser groups**, **four queue/restart groups**, and **six new image/settings groups** passed with no JavaScript page errors. Image checks cover source bytes/headers, approvals/exports, duplicate approved images, JPEG discrepancy correction, blank unknown amounts, disabled live selection, downloads and 1440×900 / 390×844 layouts.

```sh
# Fresh four-invoice local instance:
python3 tools/verify_ui.py http://127.0.0.1:3000
python3 tools/verify_image_ui.py http://127.0.0.1:3000
# Runs its own isolated app and synthetic persisted failures:
python3 tools/verify_queue_ui.py
```

[Image browser results](image-ui-results.json) · [Queue results](queue-ui-results.json) · [Existing workflow results](ui-results.json) · [Tests](../tests/InvoiceDesk.Tests/ImageAndProviderTests.cs)

![Image review](screenshots/image-review-desktop.png)

[Mobile JPEG review](screenshots/image-review-mobile.png) · [Read-only settings](screenshots/extraction-settings-desktop.png)

CI checks the exact PR head, including a clean container build, native PNG/JPEG decoding and Compose volume recreation. CI outcomes are recorded on the feature PR. **Live account/model compatibility, extraction quality, real latency and costs remain unverified** because no credentials or paid requests were used. [Accounts and workspace isolation](ACCOUNTS_AND_WORKSPACES.md) are implemented in issue #6; webhook delivery remains separate. No public deployment was performed.

## Primary references

- [OpenAI file inputs](https://developers.openai.com/api/docs/guides/file-inputs)
- [OpenAI structured outputs](https://developers.openai.com/api/docs/guides/structured-outputs)
- [OpenAI Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create)
- [SkiaSharp 4.159.0 package](https://www.nuget.org/packages/SkiaSharp/4.159.0) and [license](https://github.com/mono/SkiaSharp/blob/main/LICENSE.md)
