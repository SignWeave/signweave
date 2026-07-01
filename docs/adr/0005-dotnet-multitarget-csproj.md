# ADR 0005: The .NET adapter emits a single multi-target csproj

Date: 2026-04-18
Status: Accepted

## Context

SignWeave's generated .NET client must run on both legacy targets (`netstandard2.0`, for projects still on .NET Framework or older .NET Core) and modern targets (`net8.0`/`net10.0` and later, where `DateOnly`, `TimeOnly`, `required` members, and modern nullable-attribute support exist).

Two implementations were viable: (a) emit two separate csprojs (`MyClient.NetStandard2.0` and `MyClient.Net8`) and let the consumer pick the right reference, or (b) emit a single csproj with multiple `<TargetFrameworks>` and use conditional compilation for differences.

## Decision

The .NET adapter emits a single csproj with `<TargetFrameworks>netstandard2.0;net8.0;net10.0</TargetFrameworks>`. Differences between target framework versions are handled with `#if NET8_0_OR_GREATER` blocks and per-framework polyfills (see ADR 0006).

**Amendment (2026-07-01):** `net10.0` was added as a third leg. The `net8.0` leg is retained so consumers that have not yet moved to .NET 10 can still reference the generated client without a TFM mismatch. The `#if NET8_0_OR_GREATER` guards already cover both `net8.0` and `net10.0`, so no new conditional blocks were required.

## Consequences

- Easier: consumers reference one package; NuGet pack contains both flavours; users with mixed-target solutions automatically resolve the appropriate runtime per project; one publish pipeline.
- Harder: the generator must emit conditional code blocks correctly and predictably; the consumer's `dotnet build` does both compilations, slightly increasing build time.
- Risky: `#if`-laden generated code is harder to audit than a flat single-target file. Mitigated by keeping conditional sections short, scoped to specific helper files (e.g., `Polyfills.cs`), and never spreading them across the public API surface.
