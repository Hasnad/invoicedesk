# Local development stack

The Compose workspace runs InvoiceDesk, n8n, and PostgreSQL for n8n. InvoiceDesk uses its own SQLite database. All published ports bind to loopback; PostgreSQL has no host port.

## Start

Requirements: Docker Engine/Desktop with Compose v2 and Python 3. No .NET SDK, provider account, or API key is required on the host.

```sh
python3 tools/local_setup.py --start
```

The helper creates `.env.local` with generated development secrets, builds the application, waits for all service health checks, and initializes the local n8n owner. Running it again preserves credentials and existing accounts.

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

The optional `python3 tools/verify_compose.py --recreate` stops and recreates this Compose project, then compares invoice identities and confirms the n8n owner persisted. It preserves named volumes.

## Storage and settings

| Volume | Contents |
| --- | --- |
| `app_data` | InvoiceDesk SQLite database, source documents, and ASP.NET Data Protection keys |
| `postgres_data` | n8n workflows, users, credentials metadata, and execution data |
| `n8n_data` | n8n local settings and instance files |

`.env.local` is ignored by Git and Docker build context. Keep it together with the volumes: n8n's encryption key is required to read saved credentials, and PostgreSQL retains its initialized password. `.env.example` contains placeholders only. The helper creates the file with owner-only permissions on POSIX systems.

Ports and timezone can be changed in `.env.local`. Images are pinned by version and digest; the app runs as a non-root user with a read-only root filesystem and writable `/data` volume. `/health/live` reports process availability; `/health/ready` verifies the database is queryable.

A full reset removes local records, workflows, and accounts. With the stack stopped, `docker compose --env-file .env.local down --volumes` removes this project's named volumes. Deleting `.env.local` afterward makes the next initialization generate new credentials. Normal restarts and image rebuilds preserve data.

## Integration status

This feature supplies a running n8n development environment. Invoice webhook delivery and a receiver workflow are tracked separately in [issue #7](https://github.com/Hasnad/invoicedesk/issues/7); starting n8n does not claim that integration is implemented. The app now requires Identity sign-in and workspace-scoped access. Restricted public-demo behavior and deployment remain separate roadmap items.


## Optional extraction provider

Demo uploads stay local and require no API key. To enable per-upload OpenAI selection, set `INVOICEDESK_LIVE_ENABLED=true`, `INVOICEDESK_OPENAI_API_KEY`, and `INVOICEDESK_OPENAI_MODEL` in ignored `.env.local`, then rebuild/recreate the app. Do not commit credentials or publish this unauthenticated workspace. [Provider configuration, request limits, tests and limitations](IMAGE_AND_LIVE_EXTRACTION.md).
