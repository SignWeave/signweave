# SignWeave — Project Context

## What this is

**SignWeave** is a source-driven, multi-target client-library generator for ASP.NET APIs (REST + SignalR). It reads C# source directly via Roslyn and emits typed client code for multiple languages and frameworks from a single intermediate representation (IR).

The project exists because every existing tool in this space solves only part of the problem — see `docs/pitfall-reference.md` for the empirical audit that motivates the design.

## Status

**Pre-alpha.** Phase 0 (scaffold + IR skeleton) is done. Phase 1 (Roslyn extractor + TypeScript adapter) is the next active build surface.

v1 targets: TypeScript (base), Vue 3 composables, React 18+ hooks, .NET (multi-targeted netstandard2.0 + net8.0 + net10.0).

## Architecture (the 60-second version)

```
C# Source ──Roslyn──▶ SignWeave.Roslyn ──IR──▶ SignWeave.Core ──▶ Adapters ──▶ Generated clients
```

- **`SignWeave.Attributes`** (netstandard2.0, NuGet): `[ClientInclude]`/`[ClientExclude]`/`[ClientRename]`/`[HubReceiver]`/`[HubSendEvent]`. Referenced by the backend project.
- **`SignWeave.Core`** (net10.0, NuGet): the IR — type graph, API graph, filter metadata. No Roslyn dependency.
- **`SignWeave.Roslyn`** (net10.0): produces `SignWeave.Core.IR.Model` from a C# project. _Not yet created._
- **`SignWeave.Generators.*`** (net10.0): consume the IR and emit target-specific code. _Not yet created._
- **`SignWeave.Cli`** (net10.0, dotnet tool): end-user entrypoint. _Not yet created._

## Key design invariants (important for any change)

1. **Nullability and optionality are two orthogonal flags** on every field/parameter. Never conflate them. See `IR/References.cs::FieldShape` for the canonical shape.
2. **Enum wire-format is preserved in the IR**, including naming policy (`StringEnumWireFormat(Naming)`). Adapters emit the wire-form names, not the C# names.
3. **Polymorphism is first-class** (`UnionType` with `DiscriminatorStrategy`). Adapters must emit discriminated unions where the target language supports them.
4. **Idempotent outputs:** same inputs → byte-identical outputs. Don't inject timestamps, random values, or PII into generated code.
5. **Filter decisions are traceable:** every IR node carries `FilterMetadata` explaining why it's included or excluded per target.

## Build

Requires .NET 9 SDK or later (for `.slnx` support).

```bash
dotnet restore
dotnet build
dotnet test        # once tests exist (Phase 1+)
```

CI (`.github/workflows/ci.yml`) runs on ubuntu-latest + windows-latest with .NET 10.0.x.

## Conventions

- **Language:** C# 12, nullable reference types on, `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild`.
- **Code style:** enforced by `.editorconfig`. `dotnet format` before pushing if unsure.
- **Commit messages:** Conventional Commits (`feat:`/`fix:`/`docs:`/…). Breaking changes: `feat!:` or `BREAKING CHANGE:` footer.
- **Central package management:** package versions live in `Directory.Packages.props`, projects reference without a version.
- **NuGet source:** `NuGet.config` pins to nuget.org only. Don't add other sources without reason.
- **Records over classes for DTOs and IR nodes.** Classes are for services, visitors, orchestration.

## When to write an ADR

Changes that touch any of these need a discussion issue or an ADR proposal in `docs/adr/`, NOT a direct PR:
- `src/SignWeave.Core/IR/**` — the IR shape
- CLI surface (commands, flags)
- `SignWeave.Attributes` public API
- Any adapter's generated-output shape

Small fixes (bugs, tests, docs, refactors without behavior change) go straight to a PR.

## What's next

Phase 1 work, in order:

1. `SignWeave.Roslyn` — `SymbolExtractor` that walks controllers + hubs + types and produces a `Model`.
2. `NullabilityAnalyzer` + `PolymorphismAnalyzer` + `JsonOptionsDetector` — the three pieces most failure-prone in existing tools.
3. `SignWeave.Generators.TypeScript` — emits `schema.ts` + `rest-client.ts` + `hub-client.ts` from the IR.
4. Sample backend under `samples/SampleBackend` exercising every pitfall-category in `docs/pitfall-reference.md`.
5. Snapshot tests (Verify.NET) against that sample backend.

## Working with Claude Code in this repo

- When a change affects the IR or any public API, mention the ADR requirement explicitly before starting implementation.
