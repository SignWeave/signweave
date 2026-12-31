[Documentation](../README.md) › Guides

# Gate CI with a warnings baseline and `generate --check`

Two things can go wrong between a backend and its generated client without anyone noticing: the backend gets something SignWeave can only approximate, and the backend changes while the committed client stays as it was. Both can fail a build. This guide applies to every target: the checks are part of the CLI.

## Warnings

SignWeave reports everything that makes a client less complete or less exact than the server as a warning with a stable code, for example an action whose success response it cannot read (`SW2006`). By default the run succeeds anyway.

`--warnings-as-errors` makes any warning fail the run, and nothing is written:

```bash
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --warnings-as-errors
```

That works for a backend without warnings. A backend that has some it cannot or need not fix accepts exactly those in a **warnings baseline**, a text file with one `CODE subject` per line:

```text
# Accepted warnings for this backend.
SW2006 Reports.Export
SW9002 Shared.Contracts.csproj
```

Write the file from the current warnings once, and commit it:

```bash
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline --update-warnings-baseline
```

From then on, run with the baseline. A warning it lists is accepted and printed as one short line (`accepted SW2006 Reports.Export (baseline)`); any other warning is printed in full and fails the run:

```bash
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline
```

- The subject names what the warning is about (an operation, a type, a config key), so an accepted warning stays accepted in one place only.
- An entry that no longer occurs is reported and does not fail the run. Remove it, or write the file again.
- A baseline is strict by itself; `--warnings-as-errors` adds nothing to it.

## Is the committed client up to date?

If the generated files are committed, add `--check` to the same command. It generates as usual but writes nothing, compares the result with the output folder, and exits with 1 when a file differs:

```bash
dotnet build src/Backend/Backend.csproj
signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline --check
```

```text
changed web/src/generated/rest-client.ts
missing web/src/generated/schema.ts
stale web/src/generated/composables/useOrdersClient.ts
error: 3 generated file(s) out of date (1 changed, 1 missing, 1 stale); nothing was written. Run the same command without --check and commit the result.
```

Three things keep the check from failing for the wrong reason:

- **Restore the backend first.** `dotnet restore`, or the `dotnet build` above, which restores. The generator reads the backend and the projects it references from their source, in the `Debug` configuration, whatever configuration the job builds: it needs the restore's package assets, not compiled assemblies, so a `Release` build is enough, and code under `#if DEBUG` is part of the client ([what has to exist before a run](../reference/cli-and-msbuild.md#what-has-to-exist-before-a-run)). Without the restore, or when the backend does not compile, the run fails with an error (`SW9003`, `SW9004`, …) that says what is wrong, writes nothing and compares nothing, whatever flags are set; a client it cannot trust is never reported as up to date ([when a backend cannot be read](../diagnostics.md#when-a-backend-cannot-be-read)).
- **Use the same SignWeave version as locally.** A generated file names the version that wrote it. Pin the tool, for example as a local tool:

  ```bash
  dotnet new tool-manifest
  dotnet tool install SignWeave.Cli --version 1.0.0-beta.3
  dotnet tool restore        # in CI
  dotnet signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --check
  ```

- **Keep LF line endings.** Generated files have LF, and the check compares bytes. A `.gitattributes` line keeps git from converting them:

  ```text
  web/src/generated/** text eol=lf
  ```

The exit code says what to do: `0` the client is up to date, `1` regenerate and commit (or accept a warning; the output says which), `3` the backend is broken, not restored or does not compile, and nothing was compared ([exit codes](../reference/cli-and-msbuild.md#the-cli)). A step that only needs to tell the two apart checks for `3`.

If the generated files are not committed, there is nothing to compare: generate in CI before the frontend builds, with the warnings policy above.

## In a workflow

A job for GitHub Actions, for a repository that commits its client. The package source needs a token ([Getting the packages](../reference/cli-and-msbuild.md#getting-the-packages)):

```yaml
jobs:
  client:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x
      - run: dotnet tool restore
        env:
          SIGNWEAVE_PACKAGES_USER: ${{ secrets.SIGNWEAVE_PACKAGES_USER }}
          SIGNWEAVE_PACKAGES_TOKEN: ${{ secrets.SIGNWEAVE_PACKAGES_TOKEN }}
      - run: dotnet build src/Backend/Backend.csproj
      - run: dotnet signweave generate --project src/Backend/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline --check
```

## With `SignWeave.Build`

The MSBuild task logs the same warnings with their codes, so MSBuild's own switches apply: `MSBuildWarningsAsErrors` and `MSBuildWarningsAsMessages` with the codes ([diagnostics](../diagnostics.md#msbuild-signweavebuild)). The baseline file and `--check` are features of the CLI. The target is incremental, and every build logs the warnings of the last generation, so a warning made an error fails also a build that skips generating; a CI build of a fresh checkout always generates ([when the client is generated again](../reference/cli-and-msbuild.md#when-the-client-is-generated-again)).

## See also

- [Diagnostics](../diagnostics.md): every code, and the baseline's format.
- [`--check`](../reference/cli-and-msbuild.md#is-the-committed-client-up-to-date---check): every line it can print.
