# SignWeave — Project Context

## What this is

**SignWeave** is a source-driven, multi-target client-library generator for ASP.NET APIs (REST + SignalR). It reads C# source directly via Roslyn and emits typed client code for multiple languages and frameworks from a single intermediate representation (IR).

The project exists because a client for an ASP.NET API has to match what is on the wire for REST and SignalR alike — see `docs/pitfall-reference.md` for the pitfalls and how SignWeave handles each.

## Status

**Beta.** `1.0.0-beta.N` releases are published to nuget.org. The current version is in `Directory.Build.props`, the history in `CHANGELOG.md`. The API surface and the generated output may still change incompatibly before `1.0.0`.

All four v1 targets are implemented and tested end to end against the sample backends: TypeScript (base), Vue 3 composables, React 18+ hooks, and .NET (one csproj multi-targeted to netstandard2.0 + net8.0 + net10.0, ADR 0005).

**What's next** is not kept here: the roadmap is the GitHub milestones of `SignWeave/signweave` (`gh issue list --milestone <name>`).

## Architecture (the 60-second version)

```
C# source ──Roslyn──▶ SignWeave.Roslyn ──IR (SignWeave.Core)──▶ SignWeave.Generators.* ──▶ generated clients
```

The projects under `src/`. `.Cli`, `.Build`, `.Attributes` and `.Templates` are NuGet packages; the others are parts of the CLI and the build task:

- **`SignWeave.Attributes`** (netstandard2.0): `[ClientInclude]`/`[ClientExclude]`/`[ClientRename]`/`[ClientQuery]`/`[ClientMutation]`/`[HubReceiver]`/`[HubSendEvent]`. Referenced by the backend project.
- **`SignWeave.Core`** (net10.0): the IR (`IR/`: type graph, API graph, filter metadata) and the diagnostic catalog (`Diagnostics/`). No Roslyn dependency.
- **`SignWeave.Config`** (net10.0): loads and validates `signweave.yaml`.
- **`SignWeave.Roslyn`** (net10.0): the extractor. Produces a `SignWeave.Core.IR.Model` and its warnings from a compilation or a project.
- **`SignWeave.Generators.TypeScript`**, **`.Vue`**, **`.React`**, **`.DotNet`** (net10.0): the adapters. Each turns a `Model` into files, with Scriban templates and C# emitters. Vue and React add their wrappers to the TypeScript adapter's output.
- **`SignWeave.Cli`** (net10.0, dotnet tool): `signweave generate --project … --target … --out …`.
- **`SignWeave.Build`** (net10.0): the MSBuild task behind `SignWeaveBackend` items, for generation as part of a build.
- **`SignWeave.Templates`**: the `dotnet new signweave-client` template, a project with a `SignWeaveBackend` item (ADR 0011, addendum). No assembly.
- **`src/Shared/`**: source files linked into several projects instead of a shared assembly (`RouteTemplate.cs`, `JsonNaming.cs`, `GeneratedOutput.cs`, `ToolVersion.cs`). Code ported from another project is listed with its license in `THIRD-PARTY-NOTICES.md`, which is packed into every package.

`samples/` has two backends (`SampleBackend`, `SampleAuthBackend`) and one frontend per target under `samples/frontends/`.

## Key design invariants (important for any change)

1. **Nullability and optionality are two orthogonal flags** on every field/parameter. Never conflate them. See `IR/References.cs::FieldShape` for the canonical shape.
2. **Enum wire-format is preserved in the IR**, including naming policy (`StringEnumWireFormat(Naming)`). Adapters emit the wire-form names, not the C# names.
3. **Polymorphism is first-class** (`UnionType` with `DiscriminatorStrategy`). Adapters must emit discriminated unions where the target language supports them.
4. **Idempotent outputs:** same inputs → byte-identical outputs, on every operating system (LF line endings). Don't inject timestamps, random values, or PII into generated code.
5. **Filter decisions are traceable:** every IR node carries `FilterMetadata` explaining why it's included or excluded per target.

## Build and test

Requires the .NET SDK that `global.json` pins (10.0.202, or a later 10.0 feature band). Run `dotnet` from the repo root, where `global.json` and `SignWeave.slnx` are.

```bash
dotnet build
dotnet test
dotnet test tests/SignWeave.Roslyn.Tests    # one project
```

- **TypeScript checks:** some tests type-check or run generated TypeScript. They need Node.js and one `npm ci` in `tests/TypeScriptCheck`. Without it they are skipped locally; on CI they fail.
- **Snapshots:** the whole generated output for both sample backends, and the extracted model, are Verify snapshots under `tests/<Project>.Tests/Snapshots/`. After an intended output change, run the tests with `SIGNWEAVE_UPDATE_SNAPSHOTS=1` and review the diff of the `.verified.` files.
- **Shared test code** is in `tests/Shared/`, linked into the test projects.

CI: `ci.yml` builds and tests on ubuntu-latest, with the test projects spread over parallel jobs (a new test project is added to one of them, there and in `test-os.yml`; `CiShardsTests` fails otherwise). `samples-e2e.yml` runs Playwright against every sample frontend. `release.yml` tests on Linux and Windows (`test-os.yml`) and publishes a tagged commit; a manual run of `ci.yml` also includes Windows. macOS runs in both only while the repository is public, and does not gate a release yet.

## Conventions

- **Language:** C# 12 (`LangVersion` in `Directory.Build.props`), nullable reference types on, `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild`. An unused `using` fails the build.
- **Code style:** enforced by `.editorconfig`. `dotnet format` before pushing if unsure.
- **Records over classes for DTOs and IR nodes.** Classes are for services, visitors, orchestration.
- **Central package management:** package versions live in `Directory.Packages.props`, projects reference without a version.
- **NuGet source:** `NuGet.config` pins to nuget.org only. Don't add other sources without reason.
- **GitHub Actions:** every action is pinned to a commit SHA, with its version in a comment behind it. Dependabot raises both.
- **Commit messages:** Conventional Commits (`feat:`/`fix:`/`docs:`/…) with the issue number in the title, e.g. `fix: … (#123)`. Breaking changes: `feat!:`/`fix!:` and a `BREAKING CHANGE:` footer.
- **CHANGELOG:** every PR adds a line to `[Unreleased]` in `CHANGELOG.md`, or says why none is needed.
- **Pull requests** are rebase-merged into `main`, and the feature branch is deleted afterwards. Never force-push `main`.
- **Releases:** a PR prepares the version ("Cutting a release" in `CONTRIBUTING.md`). Pushing the tag `vX.Y.Z-…` makes `release.yml` publish to nuget.org; packages are never pushed from a local machine.

## Where things are written down

- **`CONTEXT.md`**: the glossary. Use its terms (target, adapter, response arm, path value, wire name, …) in code, docs and issues, and add a term when a concept gets a name.
- **`docs/adr/`**: the architecture decisions, indexed in `docs/adr/README.md`.
- **`docs/diagnostics.md`**: every warning code (`SWnnnn`). A new code goes into `DiagnosticCatalog` and into this file; a test checks that they agree.
- **`docs/`**: the user documentation, indexed in `docs/README.md`: `features.md` (what is supported per target), `getting-started.md`, `guides/` (one task each) and `reference/` (how a backend is mapped, configuration, CLI). A change to behaviour changes the page that describes it.
- **`tests/SignWeave.Docs.Tests`**: the code examples of the documentation. They are regions (`docs:begin name` … `docs:end name`) of source files; `DocsSnippetTests` fails when a snippet in the Markdown differs from its region ("Documentation" in `CONTRIBUTING.md`). The TypeScript and .NET examples and the example backends live in this project, and `DocsExamplesTests` compiles and runs them against generated clients. The Vue, React and Blazor regions are in `samples/frontends`, which `samples-e2e` runs in a browser; before that it type-checks the Vue and React samples (`npm run typecheck`, part of `pretest:e2e`).
- **`CONTRIBUTING.md`**: build, tests, pull requests and the release workflow.

## When to write an ADR

Changes that touch any of these need a discussion issue or an ADR proposal in `docs/adr/`, NOT a direct PR:
- `src/SignWeave.Core/IR/**` — the IR shape
- CLI surface (commands, flags)
- `SignWeave.Attributes` public API
- Any adapter's generated-output shape

Small fixes (bugs, tests, docs, refactors without behavior change) go straight to a PR.

## Working with Claude Code in this repo

- Start sessions in the repository root, where `global.json`, `NuGet.config` and `SignWeave.slnx` are.
- When a change affects the IR or any public API, mention the ADR requirement explicitly before starting implementation.
