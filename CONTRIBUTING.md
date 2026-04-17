# Contributing to SignWeave

Thanks for your interest. SignWeave is in pre-alpha; the most valuable contributions right now are high-quality issues, design feedback, and real-world pitfall reports against the current IR proposal.

## Building locally

Requirements:

- .NET 9 SDK (or later) — needed for `.slnx` solution format

```bash
dotnet restore
dotnet build
dotnet test
```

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

1. Fork + feature branch off `main`.
2. Keep changes focused — one PR, one logical change.
3. Add or update tests where behavior changes.
4. Link to the issue or ADR when relevant.
5. The PR template has a checklist; please use it.

## Code style

Enforced by `.editorconfig` and `<EnforceCodeStyleInBuild>` in `Directory.Build.props`. CI will fail on style violations. Run `dotnet format` locally before pushing if you're unsure.

## Code of Conduct

By participating you agree to uphold the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

Contributions are licensed under MIT. By submitting a PR you agree that your contribution is licensed accordingly.
