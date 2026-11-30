# Repository guidance

Use [CONTRIBUTING.md](CONTRIBUTING.md) for the development workflow.
Use Conventional Commits for commit messages and pull request titles.
Issue titles should describe the issue in plain language.

Keep dedicated worktrees under `.worktrees/` at the repository root. Exclude
that directory in the local `.git/info/exclude`.

Run focused tests first and report the validation performed. Use the
[.NET CI and release skill](.github/skills/dotnet-ci-release/SKILL.md) when
creating or revising the build, packaging, or release workflow.
