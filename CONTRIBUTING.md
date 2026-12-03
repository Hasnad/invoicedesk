# Development workflow

Work is tracked in [the roadmap](docs/ROADMAP.md). Each feature has one issue, a branch, and a pull request. Issues are assigned to the responsible maintainer; commits retain the configured contributor identity.

1. Start a branch from current `main`, named `feat/<issue>-<description>` or `chore/<issue>-<description>`.
2. Implement only that issue's scope, including migrations and meaningful failure-path tests.
3. Run locked restore, Release build/tests, migration drift, and fixture checks. Check the running UI or Compose stack when relevant.
4. Open a PR with `Closes #<issue>`, the behavior change, exact verification, and material limitations. Review the final diff.
5. Merge only after CI succeeds for the PR's current head. Use a squash merge with expected-head protection. Required checks and review rules configured by the repository owner take precedence; do not bypass them.
6. Confirm GitHub closed the issue, update the roadmap evidence, and start the next feature from merged `main`.

PR templates are a checklist, not evidence of execution. A blocked check stays documented and the feature remains open. Live provider testing needs explicitly configured local credentials; public hosting needs a separately chosen deployment target.

Repository branch protection is configured in GitHub settings by an account with administration access. The checked-in CI and PR process do not, by themselves, enforce branch protection.
