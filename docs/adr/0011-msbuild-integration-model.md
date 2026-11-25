# ADR 0011: MSBuild integration model

Date: 2026-04-18
Status: Accepted

## Context
SignWeave ships both a `dotnet tool` CLI (`signweave generate`) and needs a build-integrated path so that downstream C#/TS/Vue/React client projects regenerate automatically when the backend changes. Three integration shapes were on the table:

- (a) A wrapper MSBuild package that shells out to the `dotnet signweave` tool.
- (b) A standalone MSBuild-Task DLL that references the generator libraries directly.
- (c) A Roslyn Source Generator.

## Decision
**Option (b):** ship `SignWeave.Build` as a NuGet package containing an MSBuild-Task DLL plus `build/*.props`/`build/*.targets`. The task references `SignWeave.Roslyn` and all four generator libraries directly and runs in-process.

## Consequences
- No double-install burden (a user doesn't need both the dotnet tool and the Build package).
- Task DLL must travel with its closure of generator DLLs inside `tasks/net10.0/` (`tasks/net8.0/` when this was written) — packaging is non-trivial but a well-trodden pattern (`Microsoft.CodeAnalysis.*` does it).
- A consumer csproj (`NoBuild=true` shim) must be created per target. One-time boilerplate.
- Source Generator (c) was rejected: SourceGenerators see a `Compilation`, not an `MSBuildWorkspace`, and the .NET target emits a separate csproj that SourceGenerators cannot build.

## Addendum: incremental generation (#75)

Date: 2026-11-25

`SignWeaveGenerate` ran on every build: a no-op build opened the backend with `MSBuildWorkspace` and compiled it, and Visual Studio's fast up-to-date check did not know the backend's files, so an edit of a DTO could leave the client stale.

- **A fingerprint as the one input.** The target's `Inputs` is `obj/<Project>.signweave.inputs`, its `Outputs` the stamp `obj/<Project>.signweave.stamp`, written after each successful run. Every build (and every design-time build that collects the up-to-date check's inputs) rewrites the fingerprint when, and only when, its text changes, as the SDK does with `CoreCompileInputs.cache`. Times alone were not enough: a deleted or renamed file, or one copied in with an old time (a branch switch, an archive), left the client stale.
  - It lists the input files with their SHA-256: the backend's project file and `Compile` items and those of the projects it references, transitively; the nearest `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props` above each of those projects and its `obj/project.assets.json` (a package bump, also with central package management, and a backend restored after the first generation); each `Config`; the task assembly and the targets.
  - It lists the `SignWeaveBackend` metadata and the task assembly's path, which names the package version.
  - It lists the files the last run generated (the stamp names them) with their SHA-256, `missing` for one that is gone, so a deleted or hand-edited generated file is generated again. After generating, the target rewrites the fingerprint with the new hashes and then the stamp, so the next build finds both unchanged.
  - The projects are those restore walks (`_GenerateRestoreProjectPathWalk`). Their frameworks come from `GetTargetFrameworks`, and their `Compile` items from the common target `GetCompile`, called once per framework, so a multi-targeted project counts with its links outside its folder and its conditions; all of it is evaluated, nothing is built.
  - Cost, measured: the hashes take about 5 ms on the sample backend and 55 ms on a backend of 500 files (2.7 MB); evaluating the projects takes about 0.8 s on the sample. A no-op build takes 1.5 s instead of 5.2 s.
  - Not seen: environment variables and global properties the backend is evaluated with, imports other than the nearest `Directory.Build.*`, and an assets file outside `obj/`. They need `--no-incremental`.
- **Warnings are replayed.** The task appends the generator's warnings to `obj/<Project>.signweave.warnings` instead of logging them, and `_SignWeaveReportWarnings`, which runs in every build after the incremental target, logs them with their codes (`ReportWarningsTask`). A skipped build reports the same warnings as the one that generated, and a warning made an error by any switch (`MSBuildWarningsAsErrors`, `-warnaserror`) fails every build until the backend changes.
- **Failure.** A run that fails with an error writes no stamp, so the next build runs again.
- **Clean** deletes the stamp, the fingerprint and the warnings, and nothing else. The generated files were never deleted by `Clean`, and they may be committed.
- **Design-time builds** do not generate. `SignWeaveCollectUpToDateCheckInput` and `SignWeaveCollectUpToDateCheckBuilt` run before Visual Studio's `CollectUpToDateCheckInputDesignTime` and `CollectUpToDateCheckBuiltDesignTime` and add the input files and the fingerprint as `UpToDateCheckInput` and the stamp (plus a missing generated file) as `UpToDateCheckBuilt`, with `Set="SignWeave"`, so they are compared with each other only.
- **Multi-targeting.** The package gains `buildMultiTargeting/`, which imports `build/`. An inner build calls `_SignWeaveGenerateAndReport` on the project without `TargetFramework`, which MSBuild builds once per build; so the client is generated, and its warnings logged, once, also for `dotnet build -f <framework>`.
- **Visual Studio's MSBuild** runs on .NET Framework and fell back to running the `net10.0` task out of process with a warning. The `UsingTask`s declare `Runtime="NET"`, which MSBuild 18.0 (.NET SDK 10, Visual Studio 2026) introduced and which runs them in a .NET task host. MSBuild 17.11 (.NET SDK 8) accepts the attribute as well and fails only when the task is loaded, as without it, since a `net10.0` task cannot run there; the attribute is therefore not conditioned. Visual Studio 2022's MSBuild was not available to try.
- **Consequences.** No-op builds are fast and report the same warnings as the build that generated. What the fingerprint does not see needs `--no-incremental`; a CI build of a fresh checkout always generates, and `signweave generate --check` stays the check for committed clients.

## Addendum: a template for the consumer project (#82)

Date: 2026-11-25

The consequence "a consumer csproj must be created per target, one-time boilerplate" turned out to be more than the item: a working project removes the SDK's default items (the `dotnet` target writes `.cs` files and a project, which the project would otherwise compile when they are under its folder), suppresses `CS2008`, opts out of central package management for its one reference, and needs the right metadata per target.

- **A new package, `SignWeave.Templates`** (`PackageType` `Template`, no assembly), with one project template, `dotnet new signweave-client`. It is versioned and released with the other packages; its `template.json` gets the package version at pack time as the default `SignWeave.Build` version, so a project created from it references the `SignWeave.Build` of the same release (`--signweave-version` overrides it).
- **Parameters:** `--backend` (required), `--target` (the four adapters, all of which the task supports), `--out` (`OutputDir`, `generated` by default), `--config` (an existing `signweave.yaml`; without it a starter file with one target named after the adapter), `--root-namespace` (`dotnet` only). `--out` and not `--output`, which is `dotnet new`'s own option for the project folder; it is also the CLI's name. Paths are relative to the new project's folder, as in its `Include`.
- **No app templates** (Blazor, Vite) and no item template for `signweave.yaml`: the generated folder and the starter config cover the setup; an app template would duplicate what each framework's own template does.
- **Tests** install the packed template into a hive of their own (`--debug:custom-hive`), create a project per target against `samples/SampleBackend` and build it with the packed `SignWeave.Build`.
