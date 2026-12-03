# Hand this project to Codex Cloud

## What you have

InvoiceDesk M1 has now been implemented locally. Read `README.md`, `TASKS.md`, and `docs/VERIFICATION.md` for actual run commands and evidence. GitHub repository creation/push was blocked by HTTP 401 credentials; the source archive is ready to place in a repository root. Suggested repository name: `invoicedesk`. This name is a working title, not a verified unique brand.

## Set up the repository

1. Create an empty GitHub repository under your account.
2. Extract this archive and upload the files INSIDE `InvoiceDesk_Starter_Pack` into the repository root. `AGENTS.md` must be at the root, not inside an extra nested directory.
3. Open Codex Cloud and select an environment with access to that repository. It needs a compatible .NET SDK, Git, and package restore access. Browser tooling is useful for UI verification.
4. Paste the first-task prompt below.

Do not add real API credentials, client invoices, or workflow exports. M1 needs no provider account.

## Original M1 scope prompt (already implemented)

```text
Build milestone M1 of InvoiceDesk in this repository.

First read AGENTS.md, SPEC.md, DESIGN.md, DATA_AND_PROCESSING.md,
DEMO_AND_VALIDATION.md, and TASKS.md. Inspect the environment and confirm
the compatible SDK/package versions before scaffolding.

Implement the complete local demo flow: synthetic PDF fixtures, inbox,
fixture-based extraction, side-by-side review, editable drafts, arithmetic
validation, approval, CSV export, and activity history. Follow the specified
visual design. Use one .NET application project organized into folders,
with one separate test project. No Clean Architecture layers.

M1 must work without API keys. Unknown PDFs must require manual entry;
never fake successful extraction. Do not implement later milestones,
external integrations, authentication, or deployment in this task.

Run meaningful tests, verify the sample workflow and responsive UI when
tooling permits, and update README.md and TASKS.md to reflect actual results.
Prepare reviewable changes and report checks, limitations, run commands,
and any blocked verification. Stop after M1.
```

## Follow-up after reviewing M1

Share screenshots, the diff, and Codex's verification report for review. Resolve material M1 defects before requesting M2. For a later milestone use: “Read the repository instructions and implement M2 only. Preserve the verified demo flow, run the relevant tests, and record evidence and limitations.”

## Review checklist for the owner

- Can I run this from the README without guessing configuration?
- Does the demo show exactly what is simulated?
- Can I explain the arithmetic, concurrency, and export decisions in an interview?
- Does each visible button work?
- Do screenshots represent the running application?
- Does the repository accurately distinguish completed work from plans?
