# Contributing to SignWeave

Thanks for your interest. SignWeave is in beta; useful contributions right now are bug reports, real-world pitfall cases against existing adapters, test fixtures that exercise edge cases, and incremental improvements to the generators.

Report a security problem privately, as [SECURITY.md](SECURITY.md) describes, not in an issue.

## Building locally

Requirements:

- The .NET SDK that [`global.json`](global.json) pins: 10.0.202, or a later feature band of 10.0 (`rollForward: latestFeature`). An SDK older than that is refused.
- Node.js 22.13 or later, or 24 as on CI (20.19 works too), for the tests that type-check and run generated TypeScript (see [Tests](#tests)) and for the sample frontends.

Run `dotnet` from the repository root:

```bash
dotnet build
dotnet test
```

The build enforces `TreatWarningsAsErrors=true` globally. Zero warnings must pass before a PR is ready.

## Design-first culture

Before sending implementation changes that touch any of:

- The intermediate representation (`src/SignWeave.Core/IR/**`)
- The CLI surface
- The attribute surface (`src/SignWeave.Attributes/**`)
- A target adapter's public output shape

…please open an issue to discuss it (the feature request form fits), or an ADR proposal in `docs/adr/`. See `docs/adr/README.md` for the format and when an ADR is warranted.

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
5. PRs are rebase-merged into `main`: every commit lands on `main` as it is, so each one should stand on its own, with a Conventional Commit title. The feature branch is deleted after the merge.
6. Never force-push `main`. Force-pushing your own feature branch before merge is fine if you rebased.

## Tests

The repo uses [xunit](https://xunit.net/). Conventions:

- Unit tests live under `tests/<Project>.Tests/` and should be fast (no process spawning, no network).
- End-to-end tests live under `tests/<Project>.Tests/EndToEnd/` and drive the real pipeline against the sample backends (`samples/SampleBackend`, `samples/SampleAuthBackend`). Tests under `Integration/` host a backend that is defined in the test project and send it what a generated client produces.
- A test runs the `dotnet` command only through `tests/Shared/DotNetProcess.cs`, which stops a command that hangs, shows its output, and keeps its builds apart from the other builds on the machine.
- Test fixtures live under `tests/<Project>.Tests/Fixtures/`.
- Every new feature ships with at least one test. Non-trivial bug fixes add a regression test.
- The whole generated output for the sample backends, and the model extracted from them, are kept as snapshot files under `tests/<Project>.Tests/Snapshots/` ([Verify](https://github.com/VerifyTests/Verify)). When a change alters the output on purpose, run the tests with the environment variable `SIGNWEAVE_UPDATE_SNAPSHOTS=1` and commit the changed `.verified.` files. Their diff is the review of the output change.
- Some tests type-check generated TypeScript with `tsc`. They need Node.js and one `npm ci` in `tests/TypeScriptCheck`. Without it they are skipped locally; on CI they fail.

Run a single test project during development:

```bash
dotnet test tests/SignWeave.Roslyn.Tests/SignWeave.Roslyn.Tests.csproj
```

## Documentation

The documentation is Markdown under [`docs/`](docs/README.md): a feature overview, getting started, guides, a reference and the ADRs. Every statement about behaviour has to be true of the code in the same commit, and a change to behaviour changes the page that describes it.

`DocsStructureTests` keeps the folder whole, because it is also published on its own. A relative link under `docs/` may not leave it: link a file outside with its address, `https://github.com/SignWeave/signweave/blob/main/…`, and a folder with `…/tree/main/…`; the file or folder has to exist. Every new ADR has a number of its own. A term in `docs/glossary.md` has the same definition as in `CONTEXT.md`.

### Code examples are snippets of tested code

A code example in a guide is not typed into the Markdown. It is a region of a file that is compiled and run, and a test keeps the two equal.

- **The source** is a file of the example backends and examples in `tests/SignWeave.Docs.Tests` (`Backend/`, `Examples/typescript/`, `Examples/dotnet/`), or of a sample under `samples/`. `DocsExamplesTests` generates the clients for the example backends, compiles the examples against them and runs every example against the hosted backends. The sample frontends are run in a browser by the `samples-e2e` workflow, which first type-checks the TypeScript samples against their generated clients (`npm run typecheck` in the sample). Prefer the test project for anything but a framework wrapper: its tests also check what each example does.
- **A region** is what stands between a line that contains `docs:begin <name>` and a line that contains `docs:end <name>`, in whatever comment syntax the file has:

  ```ts
  // docs:begin first-call
  const status = await client.get();
  // docs:end first-call
  ```

  A name consists of letters, digits, `-` and `_`. Regions may overlap or be nested; the marker lines themselves are never part of a region's text.
- **A snippet** is a fenced code block in a Markdown file with a reference in the line directly before it, as an HTML comment: `<!-- snippet: path/from/the/repository/root.ts#name -->`.
- **The test** `DocsSnippetTests` reads every Markdown file of the repository, and fails when a snippet differs from its region, when the file or the region does not exist, or when a reference has no code block. The comparison treats every run of whitespace as one space, so a snippet may be indented differently. The failure message contains the region's text, ready to paste.
- **In `docs/getting-started.md` and `docs/guides/`** every code block in TypeScript, C# or Razor has to be a snippet; the same test checks that. Shell commands and configuration files there are not snippets: check them by running them.
- **In `docs/reference/`, `docs/faq.md`, `docs/use-cases.md` and the root `README.md`** every TypeScript and C# block has to be a snippet too, or be marked as an illustration in the line before it: `<!-- illustration: what it shows -->`. An illustration is a block that cannot come from a region: backend source that shows a pattern SignWeave reads, an excerpt of generated types, a call of another library's API. Keep them few; nothing checks their content.

To add an example: write it in one of the example files so that `run-examples.ts` or `RunExamples.cs` calls it and checks what it does, mark the region, and reference it from the Markdown. To change one: change the source, then copy the region into the page.

## Code style

Enforced by `.editorconfig` and `<EnforceCodeStyleInBuild>` in `Directory.Build.props`. CI will fail on style violations. Run `dotnet format` locally before pushing if you're unsure.

Style highlights:

- C# 12, nullable reference types on, file-scoped namespaces.
- Records for DTOs and IR nodes; classes for services, visitors, orchestration.
- Prefer collection expressions (`[]`) and target-typed `new()` where readable.

## Release workflow

PRs are rebase-merged into `main`. Release tags follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html) with pre-release qualifiers (`v1.0.0-alpha.1`, `v1.0.0-beta.3`, `v1.0.0`).

`CHANGELOG.md` tracks releases in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format. Every merged PR either adds a line to the `[Unreleased]` block or explains why none is needed.

### Cutting a release

1. In a PR:
   - set the version in `Directory.Build.props`;
   - turn `[Unreleased]` into `## [x.y.z-…] - YYYY-MM-DD`, with a fresh empty `[Unreleased]` above it;
   - bump the version wherever the documentation names it as the current one (`git grep -n "1\.0\.0-beta\.3" -- "*.md" ":!CHANGELOG.md"` lists the places: the README, the readmes of the packages under `src/`, pages under `docs/` and this file). Leave a place that says since when something exists ("from 1.0.0-… on", as in the sample readmes) or as of when a note holds ("state of 1.0.0-…", in the ADRs). Then put the new version into the command here, which does not find itself;
   - bump the `SignWeave.Build` version in the sample shim projects (`samples/frontends/vanilla-ts/Client.csproj`, `samples/frontends/blazor/client-shim/Client.csproj`) and the tag in step 3 below;
   - for the first stable version, also remove what is said about pre-releases and the beta (`git grep -niE "pre-release|--prerelease|\bbeta\b" -- "*.md" ":!CHANGELOG.md" ":!docs/adr"`). What it finds about older versions, as in the migration guide, stays.

   Merge it once CI is green.
2. Optional dry run: start the *Release* workflow manually (`gh workflow run release.yml`). It builds, packs, writes the release notes, scans, downloads the packages as the publishing jobs do, and runs the tests, without publishing anything.
3. On an up-to-date `main`, tag the last commit of that PR and push the tag: `git tag -a v1.0.0-beta.3 -m "v1.0.0-beta.3" && git push origin v1.0.0-beta.3`.
4. [`.github/workflows/release.yml`](.github/workflows/release.yml) then runs against the tagged commit:
   - builds and packs it, and checks that every package and every SignWeave assembly inside carries the tag's version;
   - runs the privacy scan and stores the packages; the later jobs download them by the ID they were stored under, so no other job of the run can put packages of its own in their place;
   - runs the tests on Linux and Windows in jobs of their own, so no test can change the files that are packed;
   - publishes the packages to nuget.org once all of that is green;
   - then creates the GitHub release, with that version's CHANGELOG section as notes and the packages attached. GitHub accepts 125,000 characters there: of a longer section, the notes have the first paragraph or the first sentence of every entry and a link to the whole one ([`release-notes.py`](.github/scripts/release-notes.py)).

   A failed run can be re-run: the push uses `--skip-duplicate`, and an existing release gets its assets replaced.

Packages are never pushed from a local machine, and no key for a registry is stored anywhere.

- **nuget.org** is where the packages are installed from ([Getting the packages](docs/reference/cli-and-msbuild.md#getting-the-packages)). Pushing the tag publishes them, and a version there cannot be deleted. The job uses NuGet [Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing): it exchanges a GitHub OIDC token for a one-hour API key. Its setup:
  - On nuget.org, the account that owns the `SignWeave.*` packages has a Trusted Publishing policy for repository owner `SignWeave`, repository `signweave` and workflow file `release.yml`. Its scope has to allow new packages too, for a package that was never published there. nuget.org ties the policy to the IDs of the repository and its owner, not only to their names.
  - The repository secret `NUGET_USER` is that account's profile name.
- **What is a package:** `SignWeave.Cli`, `SignWeave.Build`, `SignWeave.Templates` and `SignWeave.Attributes`. The other projects under `src/` have `IsPackable` set to `false`: the CLI and the build task contain them, and as packages their API would be a promise. `verify-packages.py` fails a release with any other set.
- **Withdrawing a release:** a version on nuget.org cannot be deleted. Unlist it there, and mark it as deprecated with the version to use instead. Delete the GitHub release, which has the packages attached.
- **Repository secret `PRIVACY_DENYLIST`:** the maintainer-held list of strings that must never ship, one entry per line. [`.github/scripts/privacy-scan.py`](.github/scripts/privacy-scan.py) documents the format. The scan fails when the secret is missing, and it never prints entries.

## License

Contributions are licensed under MIT. By submitting a PR you agree that your contribution is licensed accordingly.
