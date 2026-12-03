# Local Compose verification

Verified on 4 December 2026 (Asia/Dhaka), feature issue [#3](https://github.com/Hasnad/invoicedesk/issues/3).

## Executed checks

- Compose schema/interpolation validation passed without printing expanded secrets.
- Generated `.env.local` was mode `0600`, ignored by Git, and excluded from the Docker context.
- Built and published the .NET application in a multi-stage image; application runs as non-root.
- InvoiceDesk, n8n 3.4.3, and PostgreSQL 17.12 all reached their configured healthy state.
- `/health/live`, `/health/ready`, the invoice inbox, sample PDF, and n8n readiness endpoints returned successful responses.
- The local setup endpoint initialized a generated n8n owner account. Subsequent bootstrap runs preserved it; browser sign-in with the generated credentials succeeded.
- Recreated all three containers without removing named volumes. Invoice identities and the n8n owner account survived.
- All 30 application tests passed; all five synthetic fixture hashes passed.
- All 15 browser workflow groups passed against the containerized application, including approval/export, stale edits, unknown-document manual entry, pagination, and mobile layouts.

## Environment-specific build handling

The Cloud HTTPS proxy's CA was absent from the stock SDK image. A temporary copy of the Dockerfile mounted the existing host CA bundle as a BuildKit secret for package restore through `SSL_CERT_FILE`. The certificate was not committed or copied into an image layer. The checked-in Dockerfile retains ordinary TLS verification and is exercised without that adaptation by the PR's GitHub-hosted Compose job.

This machine uses Docker's VFS storage driver and has a 32 GB disk. Unused build cache created during this feature was removed after the first n8n container creation exhausted disk space. The subsequent stack startup and recreation checks passed. Source files and named volumes were preserved.

## CI

The feature PR includes a second CI job that builds the unmodified Dockerfile, starts the stack through `tools/local_setup.py --start`, verifies readiness and non-root operation, and recreates containers to check persistence. Its actual run result is linked on the pull request; this document does not substitute local results for a green remote check.

## Scope

This verifies a local n8n development environment, not an invoice webhook integration. Signed delivery, deduplication, and a receiver workflow remain [issue #7](https://github.com/Hasnad/invoicedesk/issues/7). No provider request, external delivery, or public deployment was performed.
