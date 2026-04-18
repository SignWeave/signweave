# ADR 0011 — MSBuild Integration Model

## Status
Accepted.

## Context
SignWeave ships both a `dotnet tool` CLI (`signweave generate`) and needs a build-integrated path so that downstream C#/TS/Vue/React client projects regenerate automatically when the backend changes. Three integration shapes were on the table:

- (a) A wrapper MSBuild package that shells out to the `dotnet signweave` tool.
- (b) A standalone MSBuild-Task DLL that references the generator libraries directly.
- (c) A Roslyn Source Generator.

## Decision
**Option (b):** ship `SignWeave.Build` as a NuGet package containing an MSBuild-Task DLL plus `build/*.props`/`build/*.targets`. The task references `SignWeave.Roslyn` and all four generator libraries directly and runs in-process.

## Consequences
- No double-install burden (a user doesn't need both the dotnet tool and the Build package).
- Task DLL must travel with its closure of generator DLLs inside `tasks/net8.0/` — packaging is non-trivial but a well-trodden pattern (`Microsoft.CodeAnalysis.*` does it).
- A consumer csproj (`NoBuild=true` shim) must be created per target. One-time boilerplate.
- Source Generator (c) was rejected: SourceGenerators see a `Compilation`, not an `MSBuildWorkspace`, and the .NET target emits a separate csproj that SourceGenerators cannot build.

## Links
- Spec: `docs/superpowers/specs/2026-04-18-signweave-msbuild-and-docs-design.md` §3, §6.
