# Local development stack

The Compose workspace runs InvoiceDesk, a private HMAC verification receiver, n8n, and PostgreSQL. InvoiceDesk uses its own SQLite database. All published ports bind to loopback; PostgreSQL and the receiver have no host ports.

## Start

Requirements: Docker Engine/Desktop with Compose v2 and Python 3. No .NET SDK, provider account, or API key is required on the host.

```sh
python3 tools/local_setup.py --start
```

The helper creates `.env.local` with generated development secrets, builds the application, waits for all service health checks, initializes the local n8n owner, and publishes the managed synthetic receipt workflow. Running it again preserves credentials and existing accounts.

- InvoiceDesk: **http://localhost:5080/invoices**; sign in with generated `INVOICEDESK_OWNER_EMAIL` / `INVOICEDESK_OWNER_PASSWORD` from `.env.local`.
- n8n: **http://localhost:5678/**
- n8n login: `N8N_OWNER_EMAIL` and `N8N_OWNER_PASSWORD` in your local `.env.local`.

Native startup without Docker: `python3 tools/run_local.py` loads the same ignored bootstrap settings and starts a loopback-only application. [Account guide](ACCOUNTS_AND_WORKSPACES.md).

The equivalent individual commands are:

```sh
python3 tools/local_setup.py
docker compose --env-file .env.local up --build -d --wait
python3 tools/local_setup.py --bootstrap
```

The n8n owner initialization uses its local setup endpoint only while no owner is configured. Subsequent runs leave that account unchanged. Changing the password in the environment file does not reset an existing n8n account.

## Check and stop

```sh
python3 tools/verify_compose.py
docker compose --env-file .env.local ps
docker compose --env-file .env.local logs --tail=50 app n8n
docker compose --env-file .env.local down
```

The smoke check also decodes PNG/JPEG samples inside the published application container to verify its native image dependencies.

The verifier signs into InvoiceDesk with its generated owner settings before checking protected records and documents.

The optional `python3 tools/verify_compose.py --recreate` stops and recreates this Compose project, then compares invoice identities and confirms the n8n owner and deduplication receipts persisted. It preserves named volumes.

## Storage and settings

| Volume | Contents |
| --- | --- |
| `app_data` | InvoiceDesk SQLite database, source documents, and ASP.NET Data Protection keys |
| `postgres_data` | n8n workflows, users, encrypted credentials, and the synthetic receipt table |
| `n8n_data` | n8n local settings and instance files |

`.env.local` is ignored by Git and Docker build context. Keep it together with the volumes: n8n's encryption key is required to read saved credentials, and PostgreSQL retains its initialized password. `.env.example` contains placeholders only. The helper creates the file with owner-only permissions on POSIX systems.

Ports and timezone can be changed in `.env.local`. Images are pinned by version and digest; the app runs as a non-root user with a read-only root filesystem and writable `/data` volume. `/health/live` reports process availability; `/health/ready` verifies the database is queryable.

A full reset removes local records, workflows, and accounts. With the stack stopped, `docker compose --env-file .env.local down --volumes` removes this project's named volumes. Deleting `.env.local` afterward makes the next initialization generate new credentials. Normal restarts and image rebuilds preserve data.

## Integration status

The managed workflow stores a synthetic approved-invoice receipt before acknowledging delivery. Add the destination in InvoiceDesk Settings: name `Local n8n receiver`, URL `http://receiver:8090/invoices`, key alias `localn8n`. From an approved review page, choose **Queue webhook** and inspect the delivery history or download its immutable JSON. CSV download and approval alone do not send webhooks.

Compose explicitly uses Development mode for the exact private receiver exception; all other destinations require configured HTTPS hosts and public DNS. Only documents whose source hash matches a packaged synthetic fixture can use this local destination. Native startup does not enable that exception. [Delivery protocol, security boundaries and verification](WEBHOOK_DELIVERY.md).

Setup creates only the named `InvoiceDesk Synthetic Receiver v1` workflow and two named credentials, preserving existing workflows and user edits. If a managed workflow is unpublished, review and publish it in local n8n before retrying setup. Signing/header/database keys are generated in ignored `.env.local`; changing them is not an automatic credential rotation. Preserve that file with the volumes. The separate [restricted demo profile](PUBLIC_DEMO.md) accepts only packaged samples and disables integrations; hosting still requires a chosen destination.


## Optional extraction provider

Demo uploads stay local and require no API key. To enable per-upload OpenAI selection, set `INVOICEDESK_LIVE_ENABLED=true`, `INVOICEDESK_OPENAI_API_KEY`, and `INVOICEDESK_OPENAI_MODEL` in ignored `.env.local`, then rebuild/recreate the app. Do not commit credentials or publish this development workspace. [Provider configuration, request limits, tests and limitations](IMAGE_AND_LIVE_EXTRACTION.md).
