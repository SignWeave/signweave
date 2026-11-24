# ADR 0002: Nullability and optionality are two orthogonal flags

Date: 2026-04-18
Status: Accepted

Extended by ADR 0033: optionality is a statement about one direction, so a type has a request shape and a response shape.

## Context

Existing TypeScript code generators in the ASP.NET space conflate "nullable" (the value may be `null` on the wire) with "optional" (the property key may be absent from the wire). Spike findings recorded in `docs/pitfall-reference.md` (#5, #6, #7) show concrete cases where this conflation silently breaks client code: a C# `string? Nickname` round-trips to a TypeScript `nickname?: string` (optional), but the wire actually sends `{"nickname": null}` (key present, value null). Runtime checks like `if (p.nickname === undefined)` then never fire, and `p.nickname !== undefined` is misleadingly truthy.

## Decision

Every `FieldShape` in the IR carries two independent boolean flags: `IsNullable` (the value may be `null`) and `IsRequired` (the property key must be present on the wire). Adapters honour both flags independently when emitting target-language types.

## Consequences

- Easier: TS adapters can emit `x?: T | null` faithfully; .NET adapters can distinguish a nullable property from a missing one; the four combinations of nullability × optionality are all expressible on the wire.
- Harder: every IR-walking visitor must handle four cases (nullable × required) instead of a single tristate. Adapter authors are more likely to make off-by-one mistakes when emitting type signatures.
- Risky: the extractor must derive both flags correctly from C# — `string?`, `[Required] string`, `string Foo { get; init; } = ""`, and `required string Foo { get; init; }` are all different. Most of that complexity lives in the `NullabilityAnalyzer` and is the most failure-prone part of the extraction pipeline.
