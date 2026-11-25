# ADR 0014: Emit types from referenced source projects

Date: 2026-06-29
Status: Accepted

## Context

`TypeGraphWalker.IsInSourceCompilation` decides which types become `TypeDefinition`s by checking `type.ContainingAssembly == compilation.Assembly` — the single entry project. Real backends frequently keep DTOs (and SignalR receiver-event payloads) in a separate, referenced project. Those types are then dropped, leaving dangling `NamedTypeRef`s in both REST and SignalR output. This concerns which types enter the IR, so it is ADR-worthy (extends ADR-0003, "C# source-only input").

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

## Addendum (2026-11-25): a mapped hub of a referenced project (#254)

The decision kept `Discovery` to the entry project, so a hub declared in a referenced project and mapped by the backend with `MapHub<T>` got no client, while ASP.NET Core serves it as any other. For hubs, unlike controllers (application parts), the `MapHub<T>` call says unambiguously that a hub is served. `ReferencedHubRoundTripTests` hosts such a backend and has the generated façade call the hub and receive its events.

1. **A hub that a `MapHub<T>` call in the code that runs at startup maps is discovered wherever it is declared** (`HubRouteDetector` already read the calls, in the backend and in its referenced projects, ADR 0008); the backend's own hubs stay as they are, and come first, so a backend whose hubs are all its own gets the same output. A hub of a referenced project that nothing maps stays out, as before.
2. **Its source is what makes it a hub of the client.** The workspace makes a project reference a compilation reference (the CLI's workspace does, which a probe of `SampleBackend` and `SampleBackend.Models` showed), so its symbols have source, and its receiver interface, its `[HubSendEvent]`s and its payload types are read as the backend's are; the payload types are owned as this ADR decided. `ExtractFromCompilation` now owns the assemblies of the compilations it references as well, as the workspace path did, so a test reads what the CLI reads.
3. **A mapped hub without source (a package, a DLL) is warning `SW3010`,** which names the hub and its assembly, for every target. Metadata would give the methods, but not the docs, nor a receiver interface's source; a client of half a hub is worse than none and a word.
4. **Controllers are unchanged, which is an asymmetry:** ASP.NET Core serves the controllers of referenced projects through its default application parts, and they are still left out of the client without a word; that is tracked separately.
5. **A mapped hub of a package that the package maps itself** (an extension method in the DLL that calls `MapHub`) is not found: no `MapHub` call of it is in the source that is read, so `SW3010` cannot name it either.
6. **A name collision is the price of the types:** a payload type of the referenced project with the name of one of the backend's is a type name collision, which stops generation as any other (`ReferencedProjectHubTests`).

## Addendum (2026-11-25): controllers of referenced projects (#259)

Point 4 of the addendum above left the controllers of referenced projects out of the client, while ASP.NET Core serves them. `ReferencedControllersTests` (CLI tests) hosts a backend of `tests/Fixtures/ReferencedControllers` from its build output: with `AddControllers()` and nothing else, the controller of a class library on the shared framework answers, and the application parts are the entry assembly and the referenced assemblies that reference MVC; a part that `ConfigureApplicationPartManager` takes out is not served.

1. **The public controllers of a referenced project are discovered**, after the backend's own, when its assembly references MVC (which it does when it declares a controller) and its source is at hand, as for hubs (point 2 above). They are generated as the backend's are: their types are owned, the filters, renames and collision checks apply. A backend whose controllers are all its own gets the same output.
2. **A controller that only metadata declares** (a package, a DLL that references MVC) is served by default and cannot be read: warning `SW2032` names it, for every target. Assemblies of the shared framework are not looked at.
3. **`ConfigureApplicationPartManager` is not read.** What a lambda does with the parts (remove one, clear them, add others) is the application's code; guessing it would be wrong in both directions. Where the backend calls it, warning `SW2033` names each referenced project whose controllers a target generates, once, with the way out: the target's `exclude` with their common namespace (`"Lib.**"`), or `[ClientExclude]`. `AddApplicationPart` adds an assembly the backend need not reference; it is not read either.
4. **This is breaking for multi-project backends:** operations and types appear in the clients, a name of a referenced project's controller or type can collide with one of the backend's (the existing collision error, with its hint to `[ClientRename]` and `renames`), and the new warnings can fail a run with `--warnings-as-errors` or a baseline.
5. **Which classes are controllers** follows MVC's `ControllerFeatureProvider`, for the backend's own and the referenced ones alike (`ControllerDiscoveryTests` hosts the cases): public, not nested, not abstract, not generic, a name ending with `Controller` or `[Controller]` (from `ControllerBase` or `[ApiController]`), and no `[NonController]`, also not on a base class. The extractor had read `[ApiController]` or `ControllerBase` only: it generated `[NonController]` classes, non-public and nested ones, which the server answers with 404, and left out a class named `…Controller` without either.
6. **A collision with a source of a referenced project** names the `exclude` that leaves it out, with its exact pattern, before the renames.
