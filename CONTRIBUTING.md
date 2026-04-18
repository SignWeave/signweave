# Contributing to SignWeave

Thanks for your interest. SignWeave is alpha-ready; useful contributions right now are bug reports, real-world pitfall cases against existing adapters, test fixtures that exercise edge cases, and incremental improvements to the generators.

## Building locally

Requirements:

- .NET 9 SDK (or later) — needed for `.slnx` solution format

```bash
dotnet restore
dotnet build SignWeave.slnx
dotnet test SignWeave.slnx
```

The build enforces `TreatWarningsAsErrors=true` globally. Zero warnings must pass before a PR is ready.

## Design-first culture

Before sending implementation changes that touch any of:

- The intermediate representation (`src/SignWeave.Core/IR/**`)
- The CLI surface
- The attribute surface (`src/SignWeave.Attributes/**`)
- A target adapter's public output shape

…please open a discussion issue, or an ADR proposal in `docs/adr/`. See `docs/adr/README.md` for the format and when an ADR is warranted.

Smaller fixes (bugfixes, tests, docs, refactors without behavior change) don't need an ADR — go straight to a PR.

## Commit messages

[Conventional Commits](https://www.conventionalcommits.org/). Common prefixes:

- `feat:` — new user-visible capability
- `fix:` — bug fix
- `refactor:` — internal change without behavior difference
- `docs:` — docs-only change
- `test:` — test-only change
- `build:` / `ci:` — tooling
- `chore:` — housekeeping

Breaking changes: `feat!:` / `fix!:` prefix or a `BREAKING CHANGE:` footer.

## Pull requests

1. Fork + feature branch off `main`. Use `feat/<slug>`, `fix/<slug>`, or `docs/<slug>` prefixes.
2. Keep changes focused — one PR, one logical change. Prefer multiple small PRs over one sprawling one.
3. Add or update tests where behavior changes.
4. Link to the issue or ADR when relevant.
5. PRs merge to `main` via `--no-ff` so phase and feature boundaries remain visible in the history.
6. Never force-push `main`. Force-pushing your own feature branch before merge is fine if you rebased.

## Tests

The repo uses [xunit](https://xunit.net/). Conventions:

- Unit tests live under `tests/<Project>.Tests/` and should be fast (no process spawning, no network).
- End-to-end tests live under `tests/<Project>.Tests/EndToEnd/` and drive the real pipeline against `samples/SampleBackend`.
- Test fixtures live under `tests/<Project>.Tests/Fixtures/`.
- Every new feature ships with at least one test. Non-trivial bug fixes add a regression test.

Run a single test project during development:

```bash
dotnet test tests/SignWeave.Roslyn.Tests/SignWeave.Roslyn.Tests.csproj
```

## Code style

Enforced by `.editorconfig` and `<EnforceCodeStyleInBuild>` in `Directory.Build.props`. CI will fail on style violations. Run `dotnet format` locally before pushing if you're unsure.

Style highlights:

- C# 12, nullable reference types on, file-scoped namespaces.
- Records for DTOs and IR nodes; classes for services, visitors, orchestration.
- Prefer collection expressions (`[]`) and target-typed `new()` where readable.

## Release workflow

Phases land as `--no-ff` merges to `main`. Release tags follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html) with pre-release qualifiers (`v1.0.0-alpha.1`, `v1.0.0-beta.1`, `v1.0.0`).

`CHANGELOG.md` tracks releases in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format. Every merged PR either adds a line to the `[Unreleased]` block or explains why none is needed.

## License

Contributions are licensed under MIT. By submitting a PR you agree that your contribution is licensed accordingly.
