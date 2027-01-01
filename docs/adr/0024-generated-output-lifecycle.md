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
   - Files that are not in the manifest are never touched, so hand-written files next to generated ones are safe. *(Note: never deleted. A file with the name of a generated one is overwritten, whether or not the manifest lists it: [Stale files](../reference/generated-output.md#stale-files-and-signweave-manifestjson).)*
   - The first run without a manifest deletes nothing.
   - CLI and MSBuild behave the same.
   - There is no `--clean` flag: the manifest makes it unnecessary, and a blanket delete is the unsafe variant.

**Amendment (2026-11-24):** the CLI gains `generate --check`, which tells whether the output folder is what a run would write (#198).

- It extracts and generates as usual and writes nothing: no generated file, no manifest, no deletion. It exits with 1 and lists the differing files when there is a difference, with 0 otherwise.
- A difference is a file with other content (`changed`), a file that is not there (`missing`), or a file the manifest lists that is no longer generated (`stale`). The manifest is compared like a generated file, so a folder without one, or no folder, is a difference and not an error.
- The comparison is on the exact bytes a run writes. Line endings on disk are not normalised: a file with CRLF is a difference, and the output says that only the line endings differ.
- Another tool version is a difference, because the banner in a file's first line names it. That is intended, since the output of another version can differ. When every differing file differs only in that line, the output says so. The banner of versions before #295 also named an IR version, `(IR 0.1.0)`; such a file counts as differing only in that line ([ADR 0039](0039-queries-and-mutations.md), addendum "no IR version").
- The warnings policy of ADR 0021 applies as in a normal run and fails first. `--check` with `--update-warnings-baseline` is refused, because a check must not write.
- With several consumers (ADR 0022), each is checked against its own output, and the result is the sum.
- CLI only. The comparison is next to the code that writes (`GeneratedOutput`, linked into the MSBuild task as well), so `SignWeave.Build` can get a check later.
- It replaces generating in CI and comparing with git, which writes into the working tree and depends on git's line-ending settings.

**Amendment (#224): REST files only with a REST client.** Decision 2 covered the hub files and left their counterpart: a target without any REST client (a backend with hubs only, or a consumer that excludes every controller) still got `rest-client.ts`, a file of imports and helpers without a client, which did not even type-check under `noUnusedLocals`, and the two runtime files only it uses.

- **TypeScript, Vue, React:** `rest-client.ts`, `runtime/http-adapter.ts` and `runtime/http-client.ts` are emitted only when the model has at least one REST client. The runtime files are the HTTP adapter of the REST clients; the hub client imports none of them. `schema.ts` is always emitted.
- **.NET:** `Rest/RestClients.cs` is emitted only with a REST client: without one it was a namespace declaration and nothing else. The façade then has no `using` for that namespace. Its `Rest` group stays, empty, for the reason decision 2 gives for the `Hubs` group.
- **A later run removes them** through the manifest (decision 3), like any file that is no longer generated.

**Amendment (2026-12-31): `signweave --version` (#407).** The generated files name the version that wrote them, but the tool itself could not be asked for its own.

- **`signweave --version` prints the version and nothing else** on stdout, and exits with 0. It is the text of the banner: the package version with its pre-release part, without the build metadata (`+<commit>`). A script can compare the two as they are.
- **Only as the first argument.** It is no option of `generate` or `inspect`, so nothing is loaded and it works in any directory. Other arguments behind it are ignored, except `-h` and `--help`, which print the usage at any position.
- **One place says the version** (`ToolVersion`, linked into the CLI and the MSBuild task), so the option and the banner cannot differ.
- **No warning compares the version of `SignWeave.Attributes` with the tool's.** The attributes are read by their full name, so an older package works, and a difference alone is no fault.

**Amendment (2026-12-31): the manifest names the tool version (#408), and `--check` looks past line endings for it (#332).** The banner names the version for a reader. A program had no place to read it from, and some files of the .NET client (the project file, `Directory.Build.props`, `NuGet.config`, `Internal/GlobalUsings.cs`) do not have it at all.

- **A key `generatorVersion` in `.signweave-manifest.json`,** between `comment` and `files`, for every adapter, from the CLI and the MSBuild task: the text `signweave --version` prints. The same input and the same version still give the same bytes. Nothing reads the key back: what a later run deletes depends on `files` only.
- **It counts as the line that names the tool version** in `generate --check`. Two manifests that differ in the value alone, or of which the one on disk has no such line (an earlier version wrote it), differ only in the version. Without this rule every check of another version would lose its hint, the first one after the upgrade included. A value that is no version is a hand edit, a change like any other.
- **Next to stale entries** the manifest is listed when it differs in more than those, as before, and now for what is left: the version, the line endings or another change.
- **Line endings do not hide the version.** The comparison stays on the exact bytes, so a file with CRLF is a difference. To say what kind of difference it is, the line endings are left aside: a file that differs in them and in the version is reported as that, and gets both hints. Before, it was plainly `changed`, which is what an upgrade in a checkout with `core.autocrlf=true` gave for every file.
- **The hint about the version** is given when nothing but the version and line endings differs, in any file. The files that name no version differ in their line endings alone there and do not suppress it.

## Consequences

- **The generated surface matches the server for the target.** Nothing excluded or skipped leaves a shell behind, and renamed or removed clients disappear from disk on the next run.
- **Breaking for code that referenced an empty client** (a façade property, an empty interface, a hub composable without methods). Such code could call nothing; it now fails to compile instead of compiling against an empty shell.
- **REST-only TypeScript consumers no longer need `@microsoft/signalr`.**
- **The manifest is part of the output.** It belongs next to the generated files, in version control if those are committed.
