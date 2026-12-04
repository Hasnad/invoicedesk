# Restricted demo and release verification

InvoiceDesk has two separate operating profiles. The normal local workspace supports owner accounts, uploads and optional integrations. The restricted profile offers temporary, isolated visitor workspaces containing only packaged synthetic documents. It requires no password, provider account or API key. No public host has been provisioned.

## Run locally

After the locked restore described in the README:

```sh
python3 tools/run_demo.py
```

Open **http://127.0.0.1:3000/demo** and select **Start private demo**. The helper runs Production with an explicit loopback HTTP exception, does not load `.env.local`, and stores demo data separately in `src/InvoiceDesk/App_Data/public-demo`. Use `--data-dir /path/to/empty-directory` or `--url http://127.0.0.1:3003` when needed. Inherited incompatible provider/bootstrap/webhook configuration causes startup to fail.

The standalone container profile needs Docker Compose v2:

```sh
docker compose -f compose.demo.yaml up --build -d --wait --wait-timeout 180
python3 tools/verify_public_demo.py --recreate
```

Open **http://localhost:5081/demo**. This profile does not load the development `.env.local`, run n8n, or reuse the account workspace's volume. A pinned non-root nginx ingress publishes the loopback port; the non-root application joins only an internal network and has no published port. The proxy supports Blazor WebSockets, strips incoming forwarded headers and disables request access logs. Local visitors share the proxy's application rate-limit bucket. The two-container arrangement also supports rootless Docker, where publishing the internal application's port directly is unavailable.

```sh
docker compose -f compose.demo.yaml ps
docker compose -f compose.demo.yaml down
```

Ordinary shutdown preserves the dedicated `invoicedesk-demo_demo_data` volume and Data Protection keys. The service resumes cleanup at startup. To deliberately discard only this disposable demo's database, source copies and keys, stop it and use `docker compose -f compose.demo.yaml down --volumes`. Keep the normal account workspace's volumes separate.

## Visitor workflow

Each new visit gets four invoices and the Northstar purchase order with fresh database identities. Visitors can edit drafts, correct arithmetic, match the seeded order, approve, reopen, download immutable CSV revisions and inspect activity. The sample picker can add only the eight filenames in the packaged hash manifest. An unknown sample still requires manual entry; it never gets invented extracted fields.

Reset replaces only the visitor's workspace and invalidates its earlier cookie/workspace pair. It does not extend the absolute expiry. End visit deletes that workspace and signs the browser out. Tabs holding old state cannot read files or commit changes after reset, expiry or ending the visit. A new visit creates another temporary workspace; limits apply per visit and IP rather than establishing a persistent visitor identity.

![Restricted workspace](screenshots/public-demo-inbox-desktop.png)

[Landing page](screenshots/public-demo-landing.png) · [Sample picker](screenshots/public-demo-sample-picker.png) · [Mobile review](screenshots/public-demo-review-mobile.png)

## Enforced boundaries

| Boundary | Enforcement |
| --- | --- |
| Source documents | No client file upload; service rejects before reading its stream. Only exact manifest filenames are read from server-owned samples. Traversal, file parts and extra/live fields are rejected. |
| Isolation | Encrypted, HttpOnly, SameSite Strict, nonpersistent cookie binds a session and workspace. Every service resolves a current, ready, unexpired database session. It never grants owner access. |
| Accounts | Account endpoints are absent; owner settings/member controls are denied. No Identity user is created for visitors. |
| Integrations | Startup refuses live keys, enabled live mode, webhook settings, receiver secrets and account bootstrap. Extraction/sender/destination services also reject directly; the delivery worker is disabled. |
| Session limits | Default 30-minute absolute lifetime, 30 concurrent sessions; configurable within 5–60 minutes and 1–100 sessions. Capacity is reserved inside a SQLite write transaction. |
| Stored changes | Eight documents, six revisions per document, 20 lines per draft, bounded text fields, 120 successful persisted changes/download events per workspace; three resets per visit. Reset restores the change allowance without extending expiry. |
| HTTP | 120 requests/minute per IP excluding framework/CSS/JS assets; three start requests/minute; 20 reset/end/sample requests/minute. No queued requests. Forms require antiforgery. |
| Interactive traffic | Three live connections per session, 30 hub calls/second per session, 32 KiB incoming messages, one parallel invocation per connection. Each invocation rechecks the session. |
| Process | 32 KiB request bodies, 96 Kestrel connections, 64 upgraded connections, 10-second header timeout; bounded disconnected circuits. Compose requests caps for app at 512 MiB/1 CPU/128 PIDs, ingress at 64 MiB/0.25 CPU/32 PIDs. |
| Expiry/cleanup | Access stops at expiry. Cleanup runs every 30 seconds and at startup/start; database rows are removed transactionally before source files. Unreferenced files older than two minutes are retried by reconciliation. |
| Existing data | Public mode requires a new empty directory or its own marker. It refuses existing account databases/files. Normal mode refuses the public marker. |

Use fictional text when editing. File provenance is enforced; free-text fields are not a personal-data classifier. Deletion is logical application cleanup, not forensic erasure of SQLite free pages, disks, backups or infrastructure logs. Closing a browser does not send a guaranteed end request. While stopped, cleanup resumes on the next startup. Failing cleanup makes readiness unavailable after two minutes; operators must investigate storage failures.

## Configuration and deployment preparation

The loopback Compose file is a local verification profile. For a chosen hosting destination, prepare a separate configuration with a TLS ingress and an isolated writable demo volume. Use one application replica with SQLite and its local source directory. Keep account data, credentials and development receiver services out of this deployment.

| Setting | Hosted restricted profile |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `AllowedHosts` | Exact chosen hostname(s), separated by `;`; no wildcard |
| `InvoiceDesk__Demo__Enabled` | `true` |
| `InvoiceDesk__DataDirectory` | Dedicated empty persistent directory mounted writable by the image's `app` user |
| `InvoiceDesk__AllowLocalHttp` | `false` for hosting; secure cookies are then mandatory |
| `InvoiceDesk__Demo__SessionMinutes` | Optional, default `30` |
| `InvoiceDesk__Demo__MaxSessions` | Optional, default `30` |
| `InvoiceDesk__TrustedProxies__0` | Optional explicit IP of the immediate trusted TLS proxy; additional numbered keys for other trusted IPs |

The reverse proxy must preserve the original Host and WebSocket Upgrade/Connection headers. Configure it to **replace** forwarded headers with the observed client IP and scheme. The app processes `X-Forwarded-For` and `X-Forwarded-Proto` only from explicitly trusted proxy IPs, one hop, with matching header counts. With no trusted IPs it ignores those headers. Do not trust an arbitrary client or an entire public network. The checked-in local nginx deliberately strips forwarded headers; a hosted TLS ingress needs its own reviewed configuration and an explicitly trusted address.

Terminate HTTPS at that ingress, route only the chosen hostname, enforce edge request/connection limits, and deny application egress. Do not expose the app port directly. Preserve the volume and Data Protection keys across routine restarts; loss of keys invalidates cookies. Monitor disk usage, restarts, `/health/ready` and cleanup failures. `/health/live` reports process availability; `/health/ready` performs a database query and checks cleanup freshness. Neither response reveals document counts, paths or credentials. Trusted-proxy behavior and HTTPS cookie configuration need verification on the selected host before publication.

Application request diagnostics are suppressed; EF sensitive/detailed data logging and HTTP client loggers are disabled. Cleanup failures use a static message without exception/document bodies. nginx request access logs are off and its error threshold is critical. Configure host/proxy log retention separately and avoid logging query strings, cookies, authorization values or document content. These checks do not establish a compliance certification or resistance to distributed denial of service.

## Recorded verification — 2026-12-04

- Locked restore and Release build completed with zero warnings/errors. **191 automated tests passed**, using real temporary SQLite and HTTP cookies/antiforgery. The public cases cover workspace/file/CSV isolation, expiry, complete dependent cleanup, orphan reconciliation, reset replay, simultaneous capacity reservations, storage limits, integration denial before HTTP, invalid configuration, existing-data protection, rate limits, foreign hub origins, readiness and log markers.
- A fresh local clone of `8e69998` reproduced locked restore, a zero-warning Release build and native restricted startup without `.env.local`, then passed the two-visitor direct-request workflow.
- No pending EF model changes; eight packaged document hashes/candidate files verified. NuGet's advisory audit reported no vulnerable direct or transitive packages at execution time.
- **Eight restricted-profile browser groups** passed, alongside the 45 existing invoice/image/queue/account/delivery/purchasing groups. Real Chromium contexts cover independent edits, source denial, sample extraction, matching, arithmetic, CSV, reset, end visit, keyboard actions and 390px layouts. [Public results](public-demo-ui-results.json).
- Direct-request container smoke checks verify isolation, CSRF, owner/account denial, traversal/live-field denial, reset replay and end-visit cleanup. Container recreation preserves the dedicated volume; non-root execution and PNG/JPEG decoding are checked. Normal Compose additionally verifies n8n/Postgres receipts and named-volume persistence.
- CI runs locked restore, Release build/tests, migration drift, fixture hashes and dependency advisories before separate normal-stack and restricted-profile clean Docker builds/smoke/recreation jobs. The PR carries the exact-head remote results.

The local environment has a 32 GB disk and Docker's VFS storage driver. Local container verification uses the Release `dotnet publish` output in a temporary runtime-only Dockerfile with the same pinned runtime, non-root user and entrypoint; disposable builder cache was removed, and the two profiles were checked sequentially while preserving normal volumes. The local daemon reports rootless mode without cgroups: declared memory/CPU/PID settings were inspected, but kernel enforcement could not be verified here. The smoke script verifies actual memory.max, cpu.max and pids.max values when cgroup v2 is available, and fails release CI when enforcement cannot be checked. CI builds the checked-in multi-stage Dockerfile from a clean checkout. One earlier proxied browser attempt disconnected during review; the complete repeat passed all eight groups with no page/console errors and no application restart. The earlier connection cause was not captured. PDF bytes/source endpoints are verified; Chromium's headless PDF iframe remains visually blank in captures. No paid provider call, external delivery, public deployment, load test or independent security assessment was performed.

Reproduction commands:

```sh
dotnet tool restore
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
python3 tools/verify_dependencies.py
# With the corresponding profile already running:
python3 tools/verify_public_demo.py --recreate
python3 tools/verify_public_demo_ui.py http://127.0.0.1:5081
python3 tools/verify_compose.py --recreate
```

Browser scripts require Python Playwright and Chromium (`INVOICEDESK_CHROMIUM` overrides `/usr/bin/chromium`). The public start limiter permits three starts per minute per IP: separate repeated smoke/browser runs by a minute or recreate the disposable process. Existing normal browser scripts use isolated/fresh test data where documented; they deliberately mutate synthetic records.
