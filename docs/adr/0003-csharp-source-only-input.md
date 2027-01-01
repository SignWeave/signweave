# ADR 0003: C# source is the only input format for v1

Date: 2026-04-18
Status: Accepted

## Context

There are two viable input-source designs for a tool in this space: (a) parse the OpenAPI spec emitted by ASP.NET, then layer SignalR contracts in via attributes; (b) read C# source directly via the .NET Compiler Platform (Roslyn). OpenAPI is universal but lossy — concrete losses are documented in the pitfall reference: [`DateOnly` and `TimeOnly`](../pitfall-reference.md#8-dateonly-and-timeonly), [the naming policy of enum values](../pitfall-reference.md#2-enum-values-are-written-with-the-converters-naming-policy), [`null` against `undefined`](../pitfall-reference.md#1-null-is-not-undefined) and [types that only a hub uses](../pitfall-reference.md#5-types-that-only-a-hub-uses). Roslyn keeps the full type, attribute, and nullability graph at source fidelity.

## Decision

SignWeave v1 reads C# source directly via Roslyn. OpenAPI input is explicitly out of scope for v1 and may be revisited in v2 (where it would coexist with the Roslyn path, not replace it).

## Consequences

- Easier: full nullability, polymorphism, and JSON-attribute fidelity available to the IR; the type graph isn't double-translated through OpenAPI's schema model; `DateOnly`, `[JsonPolymorphic]`, `JsonStringEnumConverter` policies are all reachable.
- Harder: SignWeave is .NET-only on the input side. Backends written in other languages cannot use it without an OpenAPI shim.
- Risky: the implementation is tightly coupled to specific Roslyn APIs and to ASP.NET source patterns. `MSBuildWorkspace` has its own onboarding cost (project-loading edge cases, MSBuild SDK alignment). Mitigated by also supporting a pre-built `CSharpCompilation` input mode for unit tests, which avoids `MSBuildWorkspace` entirely.
