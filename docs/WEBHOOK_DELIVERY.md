# Signed webhook delivery

InvoiceDesk exports an approved revision as immutable JSON through a durable SQLite outbox. Operators explicitly queue delivery; approval and CSV downloads have no outbound side effect. Owners configure destinations. The local n8n workflow records synthetic receipts in Postgres and acknowledges only after its statement commits.

## Try the local workflow

```sh
python3 tools/local_setup.py --start
python3 tools/verify_compose.py --recreate
```

Sign in at `http://localhost:5080/invoices` using the generated InvoiceDesk owner values in ignored `.env.local`. In **Settings**, add `Local n8n receiver`, URL `http://receiver:8090/invoices`, key alias `localn8n`. Review the approved Harbor Services sample and choose **Queue webhook**. The panel shows attempts, next retry time, safe failure codes, delivered status and a JSON download. Failed deliveries can be retried when the destination is enabled.

The setup helper publishes [the original receiver workflow](../integrations/n8n/approved-invoice-receiver.json), creates its encrypted n8n credentials, and initializes [the receipt table](../integrations/n8n/receipts.sql). The separate `invoicedesk_receiver` database role can select/insert receipts and update only their duplicate counter. It cannot modify stored payloads. Setup preserves existing named workflows instead of replacing user edits. The private receiver runs the same application image with `--receiver`; it has no application accounts, invoice UI or database volume.

![Delivered approved revision](screenshots/webhook-delivered-desktop.png)

[Owner settings](screenshots/webhook-settings-desktop.png) · [Failed delivery](screenshots/webhook-failed-desktop.png) · [Mobile](screenshots/webhook-delivered-mobile.png)

## Outbox and failure handling

A transaction stores one delivery per `(approved revision, destination)` together with an activity event. The snapshot includes schema version, stable delivery/workspace/invoice/revision IDs, approval time and decimal invoice fields; it excludes document bytes. SQLite triggers prevent changes to snapshot identity, body, hash and destination URL/key alias. Destination identity is also immutable: create a new destination when changing the URL or key alias. Owners may enable or disable it using a concurrency token.

Workers claim due rows conditionally with two-minute leases. Every attempt has a fresh lease token; expired attempts are recorded and stale completion is rejected. Shutdown leaves recoverable work. Each cycle permits four sends, with 5/30/120-second delays and ±10% jitter; receiver `Retry-After` values are bounded to 1–300 seconds. HTTP requests have a 20-second deadline, including DNS and bounded acknowledgement reads. Timeouts, transport failures, HTTP 408/429/5xx and invalid acknowledgements retry; other HTTP failures and forbidden destinations stop. Disabling prevents new attempts, while an in-flight request may finish.

Manual retry starts another bounded cycle with the **same delivery ID and exact JSON bytes**. Attempt rows and activity remain visible. An already delivered revision/destination cannot be queued as a new delivery. Reopening and approving creates a different revision and therefore a new export identity.

Delivery is **at least once**. A worker or network can fail after the receiver commits but before its acknowledgement arrives. Repeated delivery must have one durable receiver effect, not one HTTP request. The sample Postgres statement atomically inserts the first receipt, increments a duplicate counter for the same ID/hash, and refuses an ID with a different hash. Receipts and counters survive container recreation. A receipt proves storage by the sample workflow, not execution of a CRM or accounting action. Additional downstream actions need their own transactional/idempotent design.

## Signed protocol

Headers:

| Header | Value |
| --- | --- |
| `Idempotency-Key` / `X-InvoiceDesk-Delivery` | The same stable UUID in `D` format |
| `X-InvoiceDesk-Key-Id` | Configured key alias |
| `X-InvoiceDesk-Timestamp` | Canonical Unix seconds, regenerated per send |
| `X-InvoiceDesk-Signature` | `v1=` followed by lowercase HMAC-SHA256 hex |

The signed UTF-8 text is exactly:

```text
v1\n{keyAlias}\n{unixSeconds}\n{deliveryId:D}\n{lowercase SHA256 of exact UTF-8 JSON body}
```

The receiver uses constant-time signature comparison and a five-minute clock window. Servers must keep clocks synchronized. Replay protection combines that window with durable delivery-ID/hash deduplication. The body is limited to 512 KiB and validated for schema, approval metadata and arithmetic. A successful acknowledgement is JSON containing `accepted: true`, the matching `deliveryId`, and matching `payloadHash`. A status code alone never marks delivery complete. Acknowledgement bodies are limited to 16 KiB.

The local gateway validates HMAC before forwarding to a fixed n8n webhook URL with a separate private header credential. n8n's header-authenticated webhook runs a parameterized Postgres upsert and returns its committed result. Secrets never appear in the tracked workflow, payload, browser, command arguments or application delivery history.

## Destination policy

Default delivery is off: no keys, no allowlisted hosts, no destination. Server settings for a real receiver are `InvoiceDesk__Webhooks__SigningKeys__<alias>` (32–256 characters) and indexed `InvoiceDesk__Webhooks__AllowedHosts__0`, etc. These remain server settings; an owner cannot expand the allowlist or read keys through the UI.

All ordinary destinations require HTTPS port 443, an exact allowlisted DNS hostname, no embedded credentials, query or fragment, and public addresses only. Literal IPs, private, loopback, link-local, multicast and reserved IPv4/IPv6 ranges are rejected, including mixed DNS answers. The policy resolves both before each request and at connection time, then connects to the validated address directly with normal TLS hostname verification. Redirects, environment proxies and cookies are disabled.

The only local exception requires **both** Development environment and `InvoiceDesk__Webhooks__AllowComposeReceiver=true`, and matches exactly `http://receiver:8090/invoices`. Compose sets these explicitly. It accepts only packaged synthetic source hashes. The receiver and database expose no host ports; app/n8n ports bind to loopback. This is a local development profile, not a public deployment configuration. External HTTPS receiver compatibility and real provider/CRM behavior have not been tested.

## Verification

```sh
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
python3 tools/verify_receiver.py
python3 tools/verify_delivery_ui.py http://127.0.0.1:5080
```

The UI script requires Python Playwright and Chromium and operates only on the disposable synthetic Compose stack. It deliberately stops/restarts the local receiver to exercise recovery. It creates a new approved sample revision on repeat runs. It never uploads private documents or calls paid APIs.

The automated suite covers real SQLite migrations, immutable snapshots, competing claims, stale leases, bounded retries, shutdown recovery, lost-acknowledgement deduplication, owner/workspace restrictions, unsafe destinations and DNS rebinding, signature tampering/replay, and bounded matching acknowledgements. The Compose smoke check exercises actual HMAC → n8n → Postgres receipt storage, duplicate/conflict handling and persistence. Desktop/mobile screenshots are captured from the running application.

### Recorded results — 4 December 2026

- Locked restore succeeded; Release build reported zero warnings/errors; **144 tests passed**.
- Migration drift check reported no pending model changes; all eight synthetic fixture hashes passed.
- Existing browser regressions passed: 15 invoice workflow, six image/settings, four extraction/restart and seven account/isolation groups. The open revoked-operator-circuit check also covers the new delivery panel.
- Five delivery browser groups passed with no page errors: owner setup, real unavailable receiver, disable/re-enable/manual recovery with immutable payload, replay/signature checks, and 390px layout/keyboard focus. [Machine-readable results](delivery-ui-results.json).
- Actual local HMAC → n8n 3.4.3 → PostgreSQL 17.12 delivery, bad signatures, duplicate counting, hash conflicts and named-volume persistence passed. All four services reached healthy status; native image decoding and non-root execution passed.

The local Docker host was nearly full during verification. Disposable build cache and superseded test images were removed while retaining all volumes. Local images used the pinned runtime with host-published Release output to avoid duplicating the SDK layer. The checked-in multi-stage Dockerfile remains the clean CI build path. Exact-head CI results are recorded on the feature PR. No external HTTPS receiver, paid extraction, independent review or public deployment is claimed.
