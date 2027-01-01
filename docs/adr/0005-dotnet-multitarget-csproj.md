# ADR 0005: The .NET adapter emits a single multi-target csproj

Date: 2026-04-18
Status: Accepted

## Context

SignWeave's generated .NET client must run on both legacy targets (`netstandard2.0`, for projects still on .NET Framework or older .NET Core) and modern targets (`net8.0`/`net10.0` and later, where `DateOnly`, `TimeOnly`, `required` members, and modern nullable-attribute support exist).

Two implementations were viable: (a) emit two separate csprojs (`MyClient.NetStandard2.0` and `MyClient.Net8`) and let the consumer pick the right reference, or (b) emit a single csproj with multiple `<TargetFrameworks>` and use conditional compilation for differences.

## Decision

The .NET adapter emits a single csproj with `<TargetFrameworks>netstandard2.0;net8.0;net10.0</TargetFrameworks>`. Differences between target framework versions are handled with `#if NET8_0_OR_GREATER` blocks and per-framework polyfills (see ADR 0006).

**Amendment (2026-07-01):** `net10.0` was added as a third leg. The `net8.0` leg is retained so consumers that have not yet moved to .NET 10 can still reference the generated client without a TFM mismatch. The `#if NET8_0_OR_GREATER` guards already cover both `net8.0` and `net10.0`, so no new conditional blocks were required.

Note (state of 1.0.0-beta.3): the generated code has no `#if NET8_0_OR_GREATER`. It uses `#if NETSTANDARD2_0` (`Internal/Polyfills.cs`, `Internal/GlobalUsings.cs`) and, where an API came with an earlier version, `#if NET5_0_OR_GREATER` or `#if NET6_0_OR_GREATER`. All of them treat `net8.0` and `net10.0` alike.

## Consequences

- Easier: consumers reference one package; NuGet pack contains both flavours; users with mixed-target solutions automatically resolve the appropriate runtime per project; one publish pipeline.
- Harder: the generator must emit conditional code blocks correctly and predictably; the consumer's `dotnet build` does both compilations, slightly increasing build time.
- Risky: `#if`-laden generated code is harder to audit than a flat single-target file. Mitigated by keeping conditional sections short, scoped to specific helper files (e.g., `Polyfills.cs`), and never spreading them across the public API surface.

## Addendum (2026-11-25): the package versions of the generated project (#127)

The project referenced its packages as `8.0.*` (`9.0.*` for System.Text.Json 9, ADR 0023) and switched central package management off, so a consumer could not pin them. A host that merges a fixed set of assemblies, or a repository that audits its packages, needs to know which it gets. `PackageVersionsBuildTests` runs `dotnet build` on generated projects and reads `obj/project.assets.json`.

1. **The default versions keep floating** (`8.0.*`, `9.0.*`), and the generated project without the options below is byte for byte what it was. A floating version takes the patches of its line, security fixes among them, without a release of SignWeave; exact defaults were rejected for that reason, and because every patch of a package would then need one. The price is that two restores can differ; a build that must not says so with one of the ways below, or with a lock file (`RestorePackagesWithLockFile`), which the test shows working for the generated project like any other. The generator writes no version numbers of its own.
2. **`packageVersions` of the `dotnet` target** (config addition, ADR 0022) is a mapping of a package to the `Version` it gets, for the five packages the project references and no other; a package written in another case is the same package, as for NuGet. A version, a floating version or a range is taken (it goes into an XML attribute, so nothing else is); whether NuGet can restore it is NuGet's to say.
3. **`centralPackageManagement: true`** writes the `PackageReference`s without a version and sets `ManagePackageVersionsCentrally` to `true` in the project, since its own `Directory.Build.props` keeps the repository's from being imported; the repository's `Directory.Packages.props`, which MSBuild imports on its own, then has the versions (`8.0.26` in the test). Without it the project keeps working inside such a repository with its own versions, as before. Both options together are an error: the central versions would win, and a `VersionOverride` per package would be a third way to say the same.
4. **Rejected:** one `dependencyVersion` for all packages (they do not share patch numbers: `Microsoft.Extensions.Options` 8.0.2 goes with `Microsoft.AspNetCore.SignalR.Client` 8.0.34), and metadata on the `SignWeaveBackend` item (the CLI has none, and both write the same project).
