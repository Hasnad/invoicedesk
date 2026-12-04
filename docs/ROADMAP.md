# Feature delivery roadmap

Owner: [Syed Hasnad Jami / @Hasnad](https://github.com/Hasnad). Parent tracker: [#1](https://github.com/Hasnad/invoicedesk/issues/1).

The initial M1 review workflow was committed as [7b19150](https://github.com/Hasnad/invoicedesk/commit/7b19150), before the PR workflow existed; no historical pull request is inferred. Subsequent features are delivered sequentially through issue-linked pull requests. Existing invoice review, monetary rules, draft concurrency, and immutable CSV exports remain regression requirements.

| Order | Issue | Feature | Depends on | Status / evidence |
| --- | --- | --- | --- | --- |
| 1 | [#2](https://github.com/Hasnad/invoicedesk/issues/2) | PR workflow and CI | Existing application | Merged: [PR #11](https://github.com/Hasnad/invoicedesk/pull/11), CI passed |
| 2 | [#3](https://github.com/Hasnad/invoicedesk/issues/3) | Local Docker Compose: app, n8n, PostgreSQL | #2 | [PR #12](https://github.com/Hasnad/invoicedesk/pull/12) · local stack and persistence verified |
| 3 | [#4](https://github.com/Hasnad/invoicedesk/issues/4) | Durable extraction jobs and recovery | #2 | [PR #13](https://github.com/Hasnad/invoicedesk/pull/13) · 45 tests + 19 browser groups passed · [evidence](EXTRACTION_JOBS.md) |
| 4 | [#5](https://github.com/Hasnad/invoicedesk/issues/5) | Image intake and optional structured extraction | #4 | [PR #14](https://github.com/Hasnad/invoicedesk/pull/14) · 89 tests + 25 browser groups · [evidence](IMAGE_AND_LIVE_EXTRACTION.md) |
| 5 | [#6](https://github.com/Hasnad/invoicedesk/issues/6) | Identity, roles, and workspace isolation | #4, #5 | [PR #15](https://github.com/Hasnad/invoicedesk/pull/15) · 98 tests + 32 browser groups · [evidence](ACCOUNTS_AND_WORKSPACES.md) |
| 6 | [#7](https://github.com/Hasnad/invoicedesk/issues/7) | Signed outbox and local n8n delivery | #3, #6 | [PR #16](https://github.com/Hasnad/invoicedesk/pull/16) · 144 tests + 37 browser groups · [evidence](WEBHOOK_DELIVERY.md) |
| 7 | [#8](https://github.com/Hasnad/invoicedesk/issues/8) | Purchase-order matching and business duplicates | #6 | [PR #17](https://github.com/Hasnad/invoicedesk/pull/17) · 169 tests + 45 browser groups · [evidence](PURCHASE_ORDER_MATCHING.md) |
| 8 | [#9](https://github.com/Hasnad/invoicedesk/issues/9) | Restricted public-demo mode and release checks | #5, #6, #7 | [PR #18](https://github.com/Hasnad/invoicedesk/pull/18) · 191 tests + 53 browser groups; container checks passed · [evidence](PUBLIC_DEMO.md) |
| 9 | [#10](https://github.com/Hasnad/invoicedesk/issues/10) | Portfolio evidence and walkthrough | Verified features | [PR #19](https://github.com/Hasnad/invoicedesk/pull/19) · 69-second walkthrough, four captures and CV summary · [evidence](PORTFOLIO.md) |

## Delivery gates

- Acceptance criteria and tests are recorded in each issue and PR.
- CI must pass for the exact PR head before a squash merge closes the issue.
- Local Compose includes only generated development secrets, synthetic examples, and persistent local storage. The managed receiver workflow and durable deduplication are verified separately from service health.
- Provider-backed extraction is optional and requires deliberate configuration. No paid request is needed for automated verification.
- Public-demo restrictions can be implemented locally; publishing to a public host is a separate action requiring a specified destination.

## Original milestones

[TASKS.md](../TASKS.md) retains the original M1–M4 acceptance checklist. This roadmap splits that work into smaller feature branches and adds purchase-order matching. Current user-authorized scope includes the features above, CI, Docker Compose, and local n8n setup.
