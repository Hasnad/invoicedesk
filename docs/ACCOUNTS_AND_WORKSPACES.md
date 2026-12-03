# Accounts, roles and workspace isolation

InvoiceDesk uses ASP.NET Core Identity **10.0.15** with cookie authentication and a real SQLite migration. Each account belongs to one workspace and has an Owner or Operator role. There is no public registration. Existing local invoices, revisions, jobs and CSV snapshots are assigned to the default workspace during upgrade; they are accessible only after its initial owner is bootstrapped. Back up before upgrading; downgrading a populated multi-workspace database is not supported by this workflow.

## Start and sign in

```sh
# Native app: .NET SDK 10.0.404 (or global.json-compatible patch) and Python 3
python3 tools/local_setup.py
dotnet tool restore
dotnet restore --locked-mode
python3 tools/run_local.py

# Or the complete local stack, without a host SDK:
python3 tools/local_setup.py --start
```

The native helper opens a loopback listener at `http://127.0.0.1:3000`; Compose uses `http://localhost:5080/invoices`. Open ignored `.env.local` locally and sign in with `INVOICEDESK_OWNER_EMAIL` / `INVOICEDESK_OWNER_PASSWORD`. Setup generates a strong password and never prints it. Upgrading an existing environment file appends missing InvoiceDesk owner settings without replacing n8n or other credentials. A fresh server without bootstrap settings fails closed.

The helpers map those values to `InvoiceDesk__Bootstrap__OwnerEmail` and `InvoiceDesk__Bootstrap__OwnerPassword`. `InvoiceDesk__Bootstrap__WorkspaceName` optionally names the initial workspace. Direct `dotnet run` also works when these server environment settings are supplied. Bootstrap runs only when needed: restarting, rebuilding, changing the environment password or reusing an existing owner never resets its database password, role or workspace.

Keep `.env.local`, database/documents and Data Protection keys with their persistent volumes/backups. Changing a password in the application does not rewrite `.env.local`; use the chosen new password afterward. Verification helpers support `INVOICEDESK_TEST_EMAIL` / `INVOICEDESK_TEST_PASSWORD` overrides if the initial credentials have changed.

## Permissions

| Action | Owner | Operator |
| --- | --- | --- |
| Read workspace inbox, overview, revisions, source files, activity and approved exports | Yes | Yes |
| Demo upload, edit, validate, approve, reopen, CSV download | Yes | Yes |
| Cancel extraction into manual entry; retry a Demo failure | Yes | Yes |
| Submit or retry paid live extraction | Yes, with configured provider and explicit upload selection | No |
| View extraction configuration and workspace members | Yes | No |
| Add, disable or re-enable operators in the same workspace | Yes | No |
| Change own password and sign out | Yes | Yes |
| Read or mutate another workspace's records or membership | No | No |

Owners provision operators through **Members**, sharing initial credentials privately. Password changes require the current password, confirmation and the configured policy (12–128 characters, uppercase/lowercase, number and symbol). Password changes refresh the current browser's ticket and revoke other sessions. Disabling/re-enabling an operator changes its security stamp: old sessions remain invalid after re-enable, and a fresh sign-in is required. Owner accounts cannot be disabled or changed through the operator controls.

There is no account/workspace selector, email-based recovery, MFA, public signup or self-service workspace creation. Email addresses are unique across this local installation. Server administrators can explicitly provision another workspace using separate bootstrap email/password/name environment settings and:

```sh
dotnet run --project src/InvoiceDesk --no-launch-profile -- --create-workspace
```

The command creates a new workspace/owner and seeds its own synthetic examples, then exits without starting a listener. An existing owner is rejected for this command; normal restarts do not silently create extra accounts. Do not put real passwords into command arguments or source-controlled files.

## Enforcement

- Authentication is required by default for pages, the interactive connection, sample downloads, source documents, exports and account mutations. Only static application assets, sign-in and minimal live/ready probes allow anonymous access. Probes expose status only, with no invoice identifiers, counts, account data or exception bodies.
- `IWorkspaceAccess` resolves the signed-in account against the database on each operation, verifies enabled state/security stamp, and reads roles and workspace from server data. Client route IDs and form values cannot select a different workspace.
- Invoice queries explicitly scope the root record. Revisions, lines, activity, snapshots and attempts are read only through an authorized invoice; export and job-control commands apply the same check. Membership queries/mutations scope their target to the owner's workspace. A foreign file/export returns 404; a foreign review shows the same not-found state as a nonexistent invoice.
- The file-hash unique index is now `(WorkspaceId, FileHash)`. Identical bytes in different workspaces create independent invoice IDs, storage keys and review histories. Duplicates inside a workspace still return the original record without extraction or reset.
- Interactive commands use contexts per operation. Identity managers are confined to short HTTP/startup scopes. The worker has trusted internal access across workspaces; user-facing retry/cancel logic lives in a separate scoped service. Startup sample seeding uses an internal workspace context that is never registered as request authorization.
- New invoice activity records identify the actual signed-in actor. Earlier activity remains unchanged; worker and sample-seeder events keep their system actor labels.

## Sessions and forms

Cookies are nonpersistent, HttpOnly, SameSite=Strict and Secure by default, with an eight-hour ticket lifetime and sliding expiration disabled. Cookie security stamps are validated on HTTP requests. Interactive authentication revalidates every 30 seconds, and each service command independently checks current enabled state/stamp so a previously open circuit cannot submit new changes after revocation.

Sign-in, sign-out, membership changes and password changes are normal HTTP POST forms with explicit antiforgery validation. Identity failures use a generic sign-in message; five failed passwords lock the account for 15 minutes. Sign-in/password-change requests are additionally limited to 20 per source IP per minute. Return URLs must be local. Protected responses send `no-store`; framing is restricted to the same origin and documents retain their restrictive preview CSP.

`InvoiceDesk__AllowLocalHttp=true` is an explicit development exception used by loopback-only helpers and Compose. It allows same-request cookie transport for local HTTP; the default remains Secure-only. The native helper rejects non-loopback URLs. HTTPS hosting, trusted-proxy configuration, key protection/backup and broader deployment hardening must be configured for a real deployment. No public deployment was performed.

## Verification — 4 December 2026

Release build: zero warnings/errors. **98 tests passed**, including nine real Identity/HTTP integration cases with temporary SQLite, real password hashes, cookies, antiforgery tokens and two workspace principals. They cover anonymous denial, secure cookie attributes, local redirects, lockout, CSRF rejection, logout/password-change revocation, owner/operator permissions, paid-job controls, idempotent bootstrap, membership disable/enable and cross-workspace records/mutations. Existing upgrade, money, concurrency, job and immutable-export tests still pass. No migration drift; eight fixture hashes verified.

**32 browser groups passed** with no JavaScript page errors: 15 existing invoice workflows, six image/settings groups, four queue/restart groups, and seven account/isolation groups. The account script starts a disposable app, provisions a second workspace through the actual CLI, creates an operator through the UI, changes its password, verifies role denial and foreign document/review denial, rejects edits from a disabled open circuit, re-enables with fresh sign-in, and checks mobile sign-out. Screens are captured from the running application with generated synthetic accounts.

```sh
dotnet restore --locked-mode
dotnet build --no-restore -c Release
dotnet test --no-build -c Release
dotnet ef migrations has-pending-model-changes --project src/InvoiceDesk --configuration Release --no-build
python3 tools/verify_fixtures.py
# Against a fresh, signed-in local demo (helpers read ignored local/test credentials):
python3 tools/verify_ui.py http://127.0.0.1:3000
python3 tools/verify_image_ui.py http://127.0.0.1:3000
# Each starts its own isolated app:
python3 tools/verify_queue_ui.py
python3 tools/verify_account_ui.py
```

[Account test suite](../tests/InvoiceDesk.Tests/AccountTests.cs) · [Account browser results](account-ui-results.json) · [Workflow results](ui-results.json) · [Image results](image-ui-results.json) · [Queue results](queue-ui-results.json)

![Authenticated workspace](screenshots/workspace-owner-desktop.png)

[Sign-in](screenshots/sign-in-desktop.png) · [Workspace members](screenshots/members-desktop.png) · [Mobile members](screenshots/members-mobile.png) · [Mobile sign-in](screenshots/sign-in-mobile.png)

CI runs the complete suite, migration/fixture checks and a clean Compose build. The Compose verifier now signs in before checking records/files, exercises native image codecs, and confirms invoice identities and n8n ownership survive recreation. The exact-head CI result is recorded on the linked feature PR. Provider verification still uses fake HTTP without paid calls. Webhook delivery, restricted public-demo behavior and deployment are separate roadmap items.
