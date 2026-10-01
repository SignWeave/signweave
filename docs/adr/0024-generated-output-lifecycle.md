# ADR 0024: Generated output contains only what has content, and stale files are removed

Date: 2026-10-01
Status: Accepted

## Context

Three problems shared one cause: the generators wrote a fixed set of files and classes regardless of what the model contained, and nothing ever removed what a previous run had written.

- **Empty clients (#118).** When every action of a controller, or every method of a hub, was filtered out or skipped for a target, the class itself stayed in the model. Every generator then emitted an empty client for it. The excluded resource leaked into the public surface, and the .NET façade opened a hub connection that nothing could use. The skips of ADR 0021 (file responses, form-bound actions) make this happen without anyone excluding anything.
- **Hub files without hubs (#71).** The TypeScript output always contained `hub-client.ts`, which imports `@microsoft/signalr`. A REST-only consumer that never installs that package failed to type-check the generated folder (TS2307).
- **Stale files (#125).** A run wrote its files and never deleted anything. When a controller, hub or type disappeared from the surface, its previously generated file stayed in the output folder and kept compiling into the consumer, as a client that no longer matched the server. Consumers worked around it by emptying the folder before each run, which is unsafe when generated code is vendored next to hand-written files.

## Decision

1. **No empty clients.** A controller with no operation left for a target, and a hub with neither server nor receiver methods, are dropped from the model. A hub that only receives events keeps its client.
2. **Hub infrastructure only with hubs.** The hub client file and the hub wrappers are emitted only when the model contains at least one hub. For TypeScript that is `hub-client.ts`; for Vue and React it is the hub composables and hooks. REST-only output then has no `@microsoft/signalr` import.
   - The .NET client keeps its hub infrastructure without hubs: `Hubs/HubClients.cs`, the façade's `Hubs` group, `ConfigureAllHubs`, and the `Microsoft.AspNetCore.SignalR.Client` package reference. NuGet restores the package with the project, so nothing fails to build. Dropping those members would break code that configures them generically, for no gain.
3. **A manifest removes stale files.**
   - Every run writes `.signweave-manifest.json` into the output folder, listing the files it generated (relative paths, sorted).
   - On the next run, files that are in the previous manifest but are no longer generated are deleted. So are directories that become empty through such a deletion.
   - Files that are not in the manifest are never touched, so hand-written files next to generated ones are safe.
   - The first run without a manifest deletes nothing.
   - CLI and MSBuild behave the same.
   - There is no `--clean` flag: the manifest makes it unnecessary, and a blanket delete is the unsafe variant.

## Consequences

- **The generated surface matches the server for the target.** Nothing excluded or skipped leaves a shell behind, and renamed or removed clients disappear from disk on the next run.
- **Breaking for code that referenced an empty client** (a façade property, an empty interface, a hub composable without methods). Such code could call nothing; it now fails to compile instead of compiling against an empty shell.
- **REST-only TypeScript consumers no longer need `@microsoft/signalr`.**
- **The manifest is part of the output.** It belongs next to the generated files, in version control if those are committed.
