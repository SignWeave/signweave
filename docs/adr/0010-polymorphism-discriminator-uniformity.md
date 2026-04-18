# ADR 0010: Polymorphic types with non-uniform discriminator property names are a validator error

Date: 2026-04-18
Status: Accepted

## Context

`[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]` declares the discriminator property name on the abstract base type. In well-formed code, every concrete variant declared via `[JsonDerivedType(typeof(T), "...")]` exposes that same property as the discriminator on the wire. The discriminated union can then be narrowed safely in target languages: `switch (payload.$type)` in TypeScript, `is X x` in C#, etc.

A pathological case exists where users override the discriminator name on individual variants (technically possible by combining different polymorphic configurations). The resulting wire shapes have no shared discriminator key — clients cannot perform exhaustive narrowing on a single property, and any generated discriminated union would be unsound.

## Decision

The `PolymorphismAnalyzer` rejects polymorphic type families whose discriminator property name diverges across variants. The validator emits a hard error during IR construction; SignWeave refuses to generate output until the user fixes the source.

## Consequences

- Easier: generated discriminated unions in target languages are guaranteed to share a single discriminator key; clients can rely on exhaustive narrowing patterns (`switch (payload.$type)`, `match payload`) being type-safe; consumers of generated code never encounter "this union has no usable discriminator" surprises at runtime.
- Harder: rare interop cases (e.g., wrapping an external schema family that uses different discriminator keys per variant) cannot be expressed directly — users hitting this must wrap with translator types on the C# side.
- Risky: the rule is strict and may prove too restrictive if a real interop case emerges post-v1. In that event, this ADR can be superseded by a follow-up ADR that allows per-variant discriminator overrides under an explicit opt-in attribute.
