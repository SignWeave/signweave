[Documentation](../README.md) › Reference

# CLI and MSBuild

SignWeave runs in two ways: as a command-line tool (`SignWeave.Cli`), and as a task inside a build (`SignWeave.Build`). Both read the same `signweave.yaml` ([configuration](configuration.md)) and write the same files.

## Getting the packages

While SignWeave is a pre-release, its packages are published to the GitHub Packages registry of the `SignWeave/signweave` repository, not to nuget.org. The packages are private: you need read access to the repository, and NuGet needs a token even to install.

1. Create a personal access token (classic) with the `read:packages` scope, for a GitHub account that has read access to the repository.
2. Add the source once per machine, from a directory **outside a SignWeave checkout**:

   ```bash
   dotnet nuget add source "https://nuget.pkg.github.com/SignWeave/index.json" --name signweave --username YOUR_GITHUB_USER --password YOUR_TOKEN
   ```

   On Linux and macOS add `--store-password-in-clear-text`: NuGet cannot encrypt the password there.

**Inside a SignWeave checkout** the repository's own `NuGet.config` replaces every other source with nuget.org. A `dotnet tool install` run there does not see the source you added, and `dotnet nuget add source` would write into that tracked file. Install the tool from another directory, or run the CLI from source with `dotnet run --project src/SignWeave.Cli -- generate …`.

For a repository that others build, put the source into its `NuGet.config` instead, with the credentials taken from the environment. Map the packages to their sources, so that NuGet asks GitHub Packages for SignWeave only and nuget.org for everything else; without the mapping it asks every source for every package, and a failed login to one of them fails the restore.

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="signweave" value="https://nuget.pkg.github.com/SignWeave/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
    <packageSource key="signweave">
      <package pattern="SignWeave.*" />
    </packageSource>
  </packageSourceMapping>
  <packageSourceCredentials>
    <signweave>
      <add key="Username" value="%SIGNWEAVE_PACKAGES_USER%" />
      <add key="ClearTextPassword" value="%SIGNWEAVE_PACKAGES_TOKEN%" />
    </signweave>
  </packageSourceCredentials>
</configuration>
```

- **Both variables have to be set** wherever such a repository is restored. An unset one is sent as its literal text, and the restore fails with 401.
- **GitHub Actions in another repository:** store a token as a secret and pass it in those two variables. Within the organization the workflow's own `GITHUB_TOKEN` works too, once that repository was given access in each package's settings ("Manage Actions access") and the job has `permissions: packages: read`.
- **What needs the registry:** the CLI, a project that references `SignWeave.Build`, and a backend that references `SignWeave.Attributes`, on every restore. A generated client references no SignWeave package, so a project that only has a checked-in client builds without access.
- **Versions up to 1.0.0-alpha.5** were published to nuget.org and are still there. Without the source, `dotnet tool install --prerelease` finds those and installs 1.0.0-alpha.5 without an error; name the version to get a later one.

## The CLI

Install the tool, from a directory outside a SignWeave checkout (see above):

```bash
dotnet tool install -g SignWeave.Cli --version 1.0.0-beta.3
```

```text
signweave generate --project <csproj> [--target <name>] [--out <dir>] [--config <path>]
                   [--warnings-as-errors] [--warnings-baseline <file> [--update-warnings-baseline]]
                   [--check]
signweave inspect --explain [<symbol>] --project <csproj> [--target <name>] [--config <path>] [--json]
signweave inspect --summary --project <csproj> [--target <name>] [--config <path>] [--json]
signweave --version
```

`generate` writes the clients; `inspect` only reports: [why something is in a client or not](#why-is-something-in-the-client-or-not-inspect---explain), or [how much a client has](#how-much-does-a-client-have-inspect---summary). Restore the backend before the first run ([what has to exist](#what-has-to-exist-before-a-run)).

| Option | Meaning |
|---|---|
| `--project <csproj>` | The backend project. Required. |
| `--target <name>` | A target from `--config`, or an adapter: `typescript`, `vue`, `react`, `dotnet`. Without it: every target in `--config`, and `typescript` when there is no config or it has no targets. |
| `--out <dir>` | The output directory. Without it: the target's `output` from the config, else `./generated`. It takes one target, so with several targets in the config it needs `--target`. |
| `--config <path>` | A `signweave.yaml`. Optional. |
| `--warnings-as-errors` | Any warning fails the run. Nothing is written. |
| `--warnings-baseline <file>` | The warnings listed in the file are accepted; any other warning fails the run. |
| `--update-warnings-baseline` | With `--warnings-baseline`: writes the current warnings into the file, then generates. |
| `--check` | Writes nothing. Compares the output directory with what the run would write. |
| `--version` | As the first argument, without a command: prints the version of the tool and exits with 0. It is the version the generated files name in their first line and the manifest in [`generatorVersion`](generated-output.md#stale-files-and-signweave-manifestjson), and nothing else is printed. No project is read, so it works in any directory. |
| `-h`, `--help` | Prints the usage. |

- **Exit codes** ([ADR 0021](../adr/0021-diagnostics-with-stable-codes.md#addendum-2026-12-01-a-backend-that-cannot-be-read-fails-with-exit-code-3-260)), for `generate`, `generate --check` and `inspect`:

  | Code | Meaning |
  |---|---|
  | `0` | The run succeeded; under `--check`, the output is up to date. |
  | `1` | The run failed: a difference under `--check`, a rejected warning, a configuration error, a name collision, a `--project` or `--config` file that does not exist. |
  | `2` | The command line cannot be read; the usage is printed. |
  | `3` | The backend cannot be read: it prints `error SW9xxx: …` lines (`SW9001`, `SW9003` to `SW9006`) and no file list, also under `--check`. |
- **Output:** one line `wrote <path>` per generated file and `deleted <path>` per stale file on stdout. Warnings and errors go to stderr.
- **Every file is written on every run.** The run has no cache; the same input gives byte-identical files.
- **A target is called a consumer in some messages** and in [ADR 0022](../adr/0022-config-consumers-and-key-validation.md). It is the same thing: one generated client with its adapter, its filters and its output.

```bash
# One adapter, no config:
signweave generate --project src/Backend/Backend.csproj --target typescript --out web/src/generated

# Every target of a config, each into its own `output`:
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml

# One target of a config:
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --target admin
```

Without an installed tool, inside a SignWeave checkout, the same arguments go to `dotnet run --project src/SignWeave.Cli -- generate …`.

### What has to exist before a run

The generator reads the backend's source, not its compiled assemblies. It loads the project, and every project it references, the way an IDE does (a design-time build through `MSBuildWorkspace`), with the project's default build configuration:

- **A restore is needed, a build is not.** `dotnet restore`, or any `dotnet build`, which restores first, writes the package assets the design-time build resolves package references from (`obj/project.assets.json`). The referenced projects are read from their source too, so none of them has to be compiled, except a generator project of the solution (a `ProjectReference` with `OutputItemType="Analyzer"`): its generator runs from its built assembly, so build the solution once, or at least that project. Until then the run cannot load it (warning `SW9008`) and does not have what it generates.
- **The configuration that is read is `Debug`,** the default; there is no option for another. A `Release` build is enough all the same: the assets of a restore are the same for every configuration. Code under `#if DEBUG` is read and code under `#if RELEASE` is not, and a project that chooses sources or references by configuration is read as in `Debug`.
- **A change to the source is read without a build.** The next run sees it, also where only an older `Release` build exists.
- **Without a restore the run fails.** The types of the backend's packages and of the projects behind its project references do not resolve then, and a client of it would be wrong without a sign (a DTO without its inherited members, a member typed `unknown`). The run reports error `SW9003` (compiler errors) or `SW9004` (a type the client reads that does not resolve: a base type, a member's type, an enum's converter), says to run `dotnet restore <project>`, writes nothing and exits with 3.
- **The backend has to compile.** A compiler error in the backend or a project it references (`SW9003`, with the first errors and their files and lines), a missing referenced C# project (`SW9001`), a project without sources, the backend or a referenced one (`SW9005`), and an SDK that MSBuild cannot find (`SW9006`) fail the run the same way. The `Debug` configuration is compiled, so a backend that compiles only in `Release` fails. Warnings, also those the backend makes errors with `TreatWarningsAsErrors`, do not. A source generator SignWeave cannot load (built for a newer compiler, such as the .NET 11 SDK's Razor generator, or a generator project that was not built) and a referenced F# or Visual Basic project are warnings (`SW9008`, `SW9009`): no compiler error of the projects concerned stops the run, because none can be told apart from the missing generated code; `dotnet build` is the judge. See [When a backend cannot be read](../diagnostics.md#when-a-backend-cannot-be-read).
- **`SignWeave.Build`** loads the backend with the same loader, so the same holds there, whatever configuration the client project is built in; an error is a build error with its code. Restoring the client project does not restore the backend: restore or build the backend first.

What was measured: a backend with a referenced class library, a package reference and an action under `#if DEBUG` and one under `#if RELEASE`, generated after a restore, after a `Release` build only (from clean `bin` and `obj` folders), and after a source change without a new build. Each run read the library from its source and the `Debug` action, never the `Release` one.

### Why is something in the client or not? (`inspect --explain`)

`signweave inspect --explain` extracts the backend as `generate` does and writes nothing. For each target it lists every type, controller, action, hub, hub method and event the extraction considered, with what became of it and the rule that decided it ([ADR 0004](../adr/0004-filter-precedence.md#addendum-explaining-the-decisions-83)):

```bash
# against the sample backend, with a config whose target web has exclude: ["SampleBackend.Ping.*"]
signweave inspect --explain PingController --project samples/SampleBackend/SampleBackend.csproj --config signweave.yaml
```

```text
Target 'web' (typescript): 1 symbol, 0 generated, 1 excluded, 0 left out

  excluded   controller  SampleBackend.Ping.PingController
             The pattern 'SampleBackend.Ping.*' of targets[web].exclude matches it.
```

| Option | Meaning |
|---|---|
| `--explain [<symbol>]` | This report. With a value, only the entries whose full name contains it (ignoring case), or that a pattern with `*` matches, as in `include` and `exclude`: `--explain OrdersController` lists the controller and its actions. |
| `--project`, `--target`, `--config` | As for `generate`: without `--target`, every target of the config, else `typescript`. |
| `--json` | The report as JSON: `{ "targets": [ { "target", "adapter", "symbols": [ … ] } ] }`. |

Each entry has a **status**, a **rule** and a sentence that says where the rule stands:

| Status | Meaning |
|---|---|
| `generated` | In the client. |
| `excluded` | A filter leaves it out: `[ClientExclude]` (with its file and line), a pattern of the target's `exclude`, an `include` list that does not match it. |
| `left out` | The filters keep it, and something after them does not: a warning (its code and message are listed, for example `SW3004` for a hub method SignalR refuses, `SW3002` for one that returns a stream, `SW3020` to `SW3022`), a type nothing generated references (#176), a controller or hub with nothing left. |

The rules are those of the filters (`Attribute:ClientExclude`, `Attribute:ClientInclude`, `Config:Exclude`, `Config:NotInIncludeSet`, `Config:Include`, `Config:IncludeByName`, `Default`), `Inherited` for an action, a hub method or an event that follows its controller or hub, and `Diagnostic`, `Unreferenced` or `Empty` for what is left out. A renamed symbol says its client name and where the name comes from (`[ClientRename]` with its file and line, or the target's `renames` entry). In the JSON, each symbol has `kind`, `symbol`, `status`, `rule`, `because` and `diagnostics`, and `pattern`, `location` (the file relative to the backend project, and the line), `project` (for a symbol of a referenced project, which the text output names too), `renamedTo` and `renameSource` where they apply; the keys are stable, the sentences may change. An action or a hub method of an excluded controller or hub is listed as excluded, with the rule that excludes its container.

An action that is an operation also says whether it is a **query or a mutation** and why ([Queries and mutations](configuration.md#queries-and-mutations-operations), ADR 0039), whether it is generated or not:

```text
  generated  action      SampleBackend.Orders.OrdersController.Place
             It follows its controller: no attribute and no entry of signweave.yaml decides, and a symbol is included by default.
             mutation (POST): POST is not a safe HTTP method, so the action is a mutation by default.
```

With a pattern in `operations.queries` the last line would read `query (POST): The pattern 'SampleBackend.Orders.OrdersController.Place' of operations.queries makes it a query (it is a mutation by its HTTP method, POST).`

The line names the kind, the HTTP method and the rule: the method's default, a safe method's action that answers only with a redirect, a challenge, a sign-in or a sign-out (a mutation, [Navigation results](responses.md#navigation-results)), `[ClientQuery]` or `[ClientMutation]` with its file and line, or the `operations` pattern. An action of a base class is classified once per controller that serves it, and the line names that controller (`query (GET under MyApp.Api.ItemsController): …`). In the JSON, such an action has `operations`, a list of `{ controller, method, kind, rule, because }` with `pattern` and `location` where they apply; `rule` is `Default`, `Navigation`, `Attribute:ClientQuery`, `Attribute:ClientMutation`, `Config:Queries` or `Config:Mutations`. `--explain` finds an action also by the name an `operations` pattern gives it, the controller that serves it and the method (`--explain ItemsController.Search` for a `Search` that `ItemsController` has from a base class).

What the report does not list is not read as one of these: a method without a route (conventional routing is not read) or that is not public, a class SignWeave does not read as a controller or a hub, a type no action or hub method reaches. The exit code is `0`, also when nothing matches, `1` for an error such as a missing project or a name collision, and `3` for a backend that cannot be read (`SW9xxx` errors, as for `generate`).

### How much does a client have? (`inspect --summary`)

A broad `include` pattern can put whole controllers into a client that never calls them. `signweave inspect --summary` extracts the backend as `generate` does, writes nothing, and says for each target how many operations and hubs its client has, with one line per controller ([ADR 0004](../adr/0004-filter-precedence.md#addendum-how-much-a-target-gets-409)):

```bash
# against the sample backend, with a config whose target web has exclude: ["SampleBackend.Ping.*"]
signweave inspect --summary --project samples/SampleBackend/SampleBackend.csproj --config signweave.yaml
```

```text
Target 'web' (typescript): 14 operations, 1 hub
     5  SampleBackend.Files.FilesController
     2  SampleBackend.Items.ItemsController
     5  SampleBackend.Orders.OrdersController
     2  SampleBackend.Restaurants.RestaurantsController

Target 'admin' (dotnet): 20 operations, 1 hub
     5  SampleBackend.Files.FilesController
     2  SampleBackend.Items.ItemsController
     5  SampleBackend.Orders.OrdersController
     6  SampleBackend.Ping.PingController
     2  SampleBackend.Restaurants.RestaurantsController
```

- **The numbers are those of the generated client.** They are counted in the model the client is generated from, after the filters and after everything that leaves an action out. An action that several controllers have from a base class counts once per controller. An action that streams its response counts too: its member has the URL only.
- **A controller is named by its full name,** as `include` and `exclude` match it, and sorted by it. A renamed one also says its name in the client (`MyApp.OrdersController as Purchases`). A controller without an operation in the client is not listed; `--explain` says why.
- **`--project`, `--target` and `--config`** are those of `--explain`, and so are the exit codes. Warnings are not reported.
- **Not with `--explain`:** each is a report of its own, and both at once are a command line that cannot be read (exit code 2).

With `--json`, the report is an object with one entry per target:

```json
{
  "targets": [
    {
      "target": "web",
      "adapter": "typescript",
      "operations": 14,
      "hubs": 1,
      "controllers": [
        { "controller": "SampleBackend.Files.FilesController", "operations": 5 }
      ]
    }
  ]
}
```

`operations` of a target is the sum over its `controllers`. A renamed controller also has `renamedTo`, its name in the client. The keys are stable.

## MSBuild (`SignWeave.Build`)

To generate as part of a build instead of with a tool, use the `SignWeave.Build` package. A project that references it and names a backend generates that backend's client whenever it is built.

### Creating the project with `dotnet new`

The package `SignWeave.Templates` has a template for such a project. Install it once, from a directory outside a SignWeave checkout, with the package source of [Getting the packages](#getting-the-packages):

```bash
dotnet new install SignWeave.Templates@1.0.0-beta.3
dotnet new signweave-client -o Backend.Client.Web --backend ../Backend/Backend.csproj --target vue
```

| Option | Default | Meaning |
|---|---|---|
| `--backend <csproj>` | — | The backend project, relative to the folder of the new project or absolute. Required. |
| `--target <adapter>` | `typescript` | `typescript`, `vue`, `react` or `dotnet`. |
| `--out <dir>` | `generated` | Where the client is generated, relative to the folder of the new project or absolute: the item's `OutputDir`. |
| `--config <path>` | (empty) | An existing `signweave.yaml`, relative to the folder of the new project or absolute. Without it, the project gets a starter `signweave.yaml` with one target named after the adapter. If your file names the target otherwise (`name: web`), write that name into `GeneratorTarget` of the created project: with the adapter's name there, the filters and options of the target are not used. |
| `--root-namespace <ns>` | (empty) | `dotnet` only: the `RootNamespace` metadata. |
| `--signweave-version <v>` | the template package's version | The version of `SignWeave.Build` the project references. |

`-o` is the folder of the new project and `-n` its name (by default the folder's name). The template creates the project file, the starter `signweave.yaml` and a `README.md`. The project is the one described below, with what it needs besides the item: it removes the SDK's default items, so that generated files under its folder are not compiled into it; it names the `SignWeave.Build` version also where the repository uses central package management (`ManagePackageVersionsCentrally=false`); and it has no source of its own (`CS2008` is suppressed). Build the backend once, then build the new project.

### Writing the project by hand

Create a new csproj next to your backend — call it whatever you like (e.g. `Backend.Client.Ts.csproj`):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <IsPackable>false</IsPackable>
    <NoWarn>$(NoWarn);CS2008</NoWarn>  <!-- the project has no source files -->
  </PropertyGroup>

  <ItemGroup>
    <Compile Remove="**/*.cs" />       <!-- the dotnet target writes .cs files below this folder -->
  </ItemGroup>

  <ItemGroup>
    <PackageReference Include="SignWeave.Build" Version="1.0.0-beta.3" />
  </ItemGroup>

  <ItemGroup>
    <SignWeaveBackend Include="..\Backend\Backend.csproj">
      <GeneratorTarget>typescript</GeneratorTarget>
      <OutputDir>$(MSBuildProjectDirectory)\generated-ts</OutputDir>
    </SignWeaveBackend>
  </ItemGroup>
</Project>
```

Then build normally:

```bash
dotnet build Backend.Client.Ts.csproj
```

The `SignWeaveGenerate` target runs before `CoreCompile`, reads the backend with Roslyn, and writes the output files under `generated-ts/`. A later build extracts again only when something it reads has changed ([When the client is generated again](#when-the-client-is-generated-again)).

You can list multiple `<SignWeaveBackend>` items — one client csproj can emit clients for several backends, one per target, as long as `OutputDir` is distinct.

### `SignWeaveBackend` metadata

| Metadata | Default | Meaning |
|---|---|---|
| `Identity` (the `Include=` path) | — | Path to the backend csproj. Required. |
| `GeneratorTarget` | `typescript` | An adapter (`typescript`, `dotnet`, `vue`, `react`), or the `name` of a target in `Config` (see [Targets](configuration.md#targets-name-adapter-output)). |
| `OutputDir` | (empty) | Absolute or relative output folder. Will be created. Empty: the target's `output` from `Config`, else `$(MSBuildProjectDirectory)\generated`. |
| `Config` | (empty) | Optional path to a [`signweave.yaml`](configuration.md). |
| `RootNamespace` | `<BackendName>.Client` | Only used by the `dotnet` adapter. Overrides the [`rootNamespace` target option](configuration.md#dotnet). |
| `ClientName` | `<BackendName>` | Only used by the `dotnet` adapter. Overrides the [`clientName` target option](configuration.md#dotnet). |

- The task writes a file only when its content changed, so tools that watch the output are not triggered by a build that changes nothing.
- `--check` and the warnings baseline are CLI features. In a build, use MSBuild's own switches for the warnings ([diagnostics](../diagnostics.md#msbuild-signweavebuild)).

### When the client is generated again

`SignWeaveGenerate` is incremental ([ADR 0011](../adr/0011-msbuild-integration-model.md#addendum-incremental-generation-75)). Every build writes a fingerprint of what generation reads, `obj/<Project>.signweave.inputs`, and rewrites it only when its text changes. The target runs when the fingerprint is newer than the stamp of the last successful run, `obj/<Project>.signweave.stamp`, or when there is no stamp; otherwise nothing is extracted and nothing is written.

| In the fingerprint | Read how |
|---|---|
| The backend's project file and its `Compile` items, with the SHA-256 of each file | The common target `GetCompile`, evaluated, not built; for each framework of a multi-targeted project, so linked files and conditions count. |
| The same for every project the backend references, transitively | The projects restore walks. |
| The `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props` each of those projects finds above its folder, and its `obj/project.assets.json` | The nearest of each name; the assets file covers a changed package version, also with central package management. |
| Each `Config` file, and `SignWeave.Build` itself | Its task assembly and targets; another package version is another path. |
| Every `SignWeaveBackend` item's metadata | |
| Every file the last run generated, with its SHA-256 | The stamp lists them. |

- **Content, not times:** a file that is added, deleted, renamed, or changed (also one with an old time, from a branch switch or an archive) changes the fingerprint; a file only touched does not. A generated file that was deleted or edited by hand is generated again. Hashing costs little: about 5 ms for the sample backend, 55 ms for a backend of 500 files (2.7 MB); listing the projects' items takes longer, under a second for the sample.
- **Still needs `--no-incremental`** (or `-t:Rebuild`): a change the fingerprint does not see, which are environment variables and global properties the backend is evaluated with, a file imported other than the nearest `Directory.Build.*` (an explicit `<Import>` of a parent's, a `.props` elsewhere), and an assets file outside `obj/`.
- **Warnings:** the generator's warnings are kept in `obj/<Project>.signweave.warnings`, and every build logs them, also one that skips generating. So a warning is reported until the backend changes, and a warning made an error (`MSBuildWarningsAsErrors`, `-warnaserror`) fails every build, not only the one that generated.
- **A failed run** (an error, such as a backend that is not restored, `SW9003`/`SW9004`) writes no stamp and no generated file, so the next build runs again and fails again until the backend is fixed.
- **`dotnet clean`** deletes the stamp, the fingerprint and the warnings, never the generated files. The next build generates.
- **Design-time builds** (Visual Studio, Rider) do not generate. Visual Studio's fast up-to-date check gets the inputs and the fingerprint as `UpToDateCheckInput` and the stamp as `UpToDateCheckBuilt`, in their own set `SignWeave`: an edit of a backend file makes it build the project.
- **Visual Studio's MSBuild** runs on .NET Framework; the tasks are declared with `Runtime="NET"` (MSBuild 18), so they run in a .NET task host there.
- **A multi-targeted project** generates once per build, not once per framework.
- **CI:** a fresh checkout has no stamp and always generates. Whether a committed client is up to date is `signweave generate --check` ([below](#is-the-committed-client-up-to-date---check)); with the build alone, build with `--no-incremental` and compare with git.

## Warnings

Every warning has a stable code and names what it is about, for example `warning SW2006: Items.GetImage: …`. By default the run still succeeds. All codes, the baseline's file format and the MSBuild switches are in [diagnostics.md](../diagnostics.md); the guide [Gate CI](../guides/ci.md) shows the flags in use.

- `--warnings-as-errors`: any warning fails the run, and nothing is written.
- `--warnings-baseline <file>`: the warnings listed in the file (`CODE subject` per line) are accepted, and any other warning fails. `--update-warnings-baseline` writes the current warnings into it.
  - This is how to accept a warning in one place and keep it an error everywhere else: the subject is the operation, the type or the config key, so `SW2004 Orders.Cancel` accepts the two bodies of that one operation.
  - A baseline is strict by itself. `--warnings-as-errors` adds nothing to it.
  - An entry that no longer occurs is reported and does not fail the run.
  - A warning the baseline accepts is one short line, `accepted SW2004 Kiosk.Upload (baseline)`; a warning it does not accept is printed in full, after them ([the output](../diagnostics.md#failing-ci-on-warnings)). For the full text of an accepted one, run without `--warnings-baseline`. The baseline accepts by code and subject, so a warning whose subject stays while its content grows (`SW2038 responses.problemDiscriminator`, `SW2052 services`) shows no change in its short line.

## Is the committed client up to date? (`--check`)

If the generated files are committed, CI can fail when the backend changed and nobody regenerated. Add `--check` to the command that generates:

```
dotnet build path/to/Backend.csproj
signweave generate --project path/to/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline --check
```

`--check` extracts and generates as usual, but writes nothing: no generated file, no manifest, and it deletes nothing. It compares what the run would write with the output folder, and exits with 1 when a file differs, with 3 when the backend cannot be read. Each differing file is one line on stdout, with its full path (shortened here):

```
changed path/to/generated/rest-client.ts
missing path/to/generated/schema.ts
stale path/to/generated/composables/useOrdersClient.ts
error: 3 generated file(s) out of date (1 changed, 1 missing, 1 stale); nothing was written. Run the same command without --check and commit the result.
```

- **`changed`**: the file is there with other content. **`missing`**: the run would write it, and it is not there. **`stale`**: `.signweave-manifest.json` lists it, and the run no longer generates it.
- When nothing differs, the run prints `up to date: <folder> (<n> files)` and exits with 0.
- The manifest is checked like a generated file. A folder without one, or no folder at all, is a difference, not an error.
- With several targets in `signweave.yaml`, each is checked against its own `output`, and one difference anywhere fails the run.
- The warnings policy applies as in a normal run and fails first. `--check` can't be combined with `--update-warnings-baseline`, because a check writes nothing.
- **Restore first.** The generator reads the backend and its referenced projects from their source, and their packages from the restore's assets ([what has to exist before a run](#what-has-to-exist-before-a-run)). A backend that is not restored or does not compile fails the check with its `SW9xxx` errors, before anything is compared: neither `up to date` nor a list of files.
- **The same tool version as locally.** A generated file names the version that wrote it in its first line, and the manifest in `generatorVersion`, so another version is a difference. Pin it, for example as a local tool in `.config/dotnet-tools.json`. When every differing file differs only in that line, the files are marked `(only the line that names the tool version)` and the run says so. A manifest without `generatorVersion`, from a version that did not write it yet, counts as such a file.
- **Line endings.** Generated files have LF, and the check compares the bytes. A file that git checked out with CRLF (`core.autocrlf`) is a difference, marked `(only line endings: CRLF on disk, LF generated)`. A `.gitattributes` line such as `path/to/generated/** text eol=lf` keeps the files as written.
- **Both at once,** for example after an upgrade on Windows: a file that differs in its line endings and in the version is marked `(only the line that names the tool version, and line endings: CRLF on disk, LF generated)`, and the run gives both hints.
- `--check` is a CLI flag. `SignWeave.Build` has no counterpart.
- **Cache** the NuGet packages (`~/.nuget/packages`) as for any .NET build. The generator has no cache of its own.
