# ADR 0014: Emit types from referenced source projects

Date: 2026-06-29
Status: Proposed

## Context

`TypeGraphWalker.IsInSourceCompilation` decides which types become `TypeDefinition`s by checking `type.ContainingAssembly == compilation.Assembly` — the single entry project. Real backends frequently keep DTOs (and SignalR receiver-event payloads) in a separate, referenced project (the first real consumer does). Those types are then dropped, leaving dangling `NamedTypeRef`s in both REST and SignalR output. This concerns which types enter the IR, so it is ADR-worthy (extends ADR-0003, "C# source-only input").

`MSBuildWorkspace.OpenProjectAsync` already loads referenced **projects** into `workspace.CurrentSolution` as source-backed Roslyn projects — their symbols are fully resolved and carry `DeclaringSyntaxReferences`. They are simply in a different `IAssemblySymbol`. Framework/NuGet references arrive as metadata only and are *not* workspace projects.

## Decision

Broaden the "owned source" boundary from *the entry assembly* to *the set of all project assemblies in the loaded workspace solution*. `SymbolExtractor` builds that set (iterating `workspace.CurrentSolution.Projects` → `GetCompilationAsync().Assembly`) and threads it via `ExtractionOptions`; `TypeGraphWalker` treats a type as in-source iff its `ContainingAssembly` is in the set (falling back to the single-assembly check when the set is empty, for `ExtractFromCompilation`/tests). Only the type-graph walk is broadened — **`Discovery` (controller/hub discovery) stays scoped to the entry project**. Framework/NuGet types remain excluded because they are not workspace projects.

`TypeDefinition.Source` (already present, currently `null`) may optionally be populated to mark root-vs-referenced provenance for traceability; no structural IR change either way.

## Consequences

- Referenced-project DTOs and hub payloads are emitted correctly; no dangling refs. Works for both REST and SignalR.
- No new CLI flag or solution-mode needed — single-project load already pulls referenced project sources.
- Cost: N extra `GetCompilationAsync` calls (one per referenced project), normally cheap (Roslyn caches).
- Endpoints/hubs are still discovered only from the entry project — referenced projects contribute *types*, not API surface.
- Testing needs a cross-assembly fixture (two compilations with a project reference); the existing single-assembly multi-tree fixture cannot reproduce the boundary.
