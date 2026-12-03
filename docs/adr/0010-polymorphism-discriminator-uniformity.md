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

## Addendum (2026-11-25): the premise was wrong; nested hierarchies are modelled (#67)

The decision above refused a variant that declares its own `[JsonPolymorphic]` with another property name, on the premise that the wire then has no shared discriminator. System.Text.Json has no such wire: the discriminator belongs to the declared type, and every union is uniform by itself. A nested hierarchy with the same name passed the check and gave unsound output: the outer arm of a variant that is a union itself was `{ kind: "mid" } & ({ sub: "leaf" } & Leaf)`, which nothing inhabits; `Leaf` lost the fields of `Mid`; the .NET `Leaf` derived from the outer base, which STJ refuses, and a concrete `Mid` was abstract.

`NestedPolymorphismPremiseTests` asks the real serializer, and a hosted hub and controller, for `Base(kind)` listing `Mid` and `Leaf`, `Mid(sub)` listing `Leaf`:

| | Written | Read |
|---|---|---|
| `Base` ← `Mid` | `{"kind":"mid","m":2,"a":1}`: the outer discriminator only | `{"kind":"mid"}` is a `Mid`, also with `"sub":"leaf"` beside it |
| `Base` ← `Leaf` | `{"kind":"leaf",…}` | `{"kind":"leaf"}` is a `Leaf` |
| `Mid` ← `Leaf` | `{"sub":"leaf",…}` | `{"sub":"leaf"}` is a `Leaf`; `{"kind":"leaf"}` is a `Mid` |
| `Mid` ← `Mid` (not abstract, not in its own list) | `{"m":2,"a":1}`: no discriminator | `{}` is a `Mid` |
| `Base` ← a type it does not list | `NotSupportedException`; with `FallBackToNearestAncestor` the nearest listed ancestor (or the base) without the type's own fields | an unknown discriminator: `JsonException`; with `IgnoreUnrecognizedTypeDiscriminators` the base |
| the same name `$type` at both levels, `Base2` listing only `Mid2` | `Base2` ← `Leaf2`: `NotSupportedException` | `{"$type":"leaf"}` for `Base2`: `JsonException` |
| an interface as the base (`IAnimal` listing `Dog`) | `{"type":"dog",…}` | a `Dog` |
| a discriminator named like a property (`"a"` for `A`) | `InvalidOperationException` | |
| a member of a payload (`Holder(Base Item, Mid Middle)`), a controller's result | the declared type, as above | the declared type |
| a hub's result and an event's argument | **the runtime type:** the nearest polymorphic type at or above it decides; `Base` ← `Leaf` is `{"sub":"leaf",…}`, `Base` ← `Mid` is `{"m":2,"a":1}` | a hub reads its parameters with the declared type |

1. **The cross-level check is gone.** A variant's own `[JsonPolymorphic]` is no conflict, whatever its property name.
2. **A union's arm is the shape its discriminator stands for:** a variant's interface, or, for a variant that is a union itself, that variant's own record shape inline (`({ kind: "mid" } & { a: number; m: number })`); never the variant's union, whose discriminators the outer base never writes. A record's interface has the fields of its whole base chain (`Leaf`: `a`, `m`, `l`), following `RecordType.BaseType`, not the union a variant is listed in.
3. **A base that can be a value of its own is an arm without the discriminator,** `({ sub?: undefined } & { a: number; m: number })`, so a union still narrows on the property: a base that is not abstract (`RecordType.IsAbstract`, IR addition), or one that falls back to itself or an ancestor for a type it does not list (`DiscriminatorStrategy.UnknownDerivedTypes`, IR addition). A base that lists itself has that arm already.
4. **.NET:** a record derives from its own base (`Leaf : Mid`), a polymorphic base is abstract only where the backend's is, each level has its own `[JsonPolymorphic]` and `[JsonDerivedType]`s, and `UnknownDerivedTypeHandling` and `IgnoreUnrecognizedTypeDiscriminators` are mirrored (`DiscriminatorStrategy.IgnoresUnrecognizedDiscriminators`, IR addition). Other bases are unchanged.
5. **What the serializer refuses fails generation,** with the type and the reason: a listed type that does not derive from the base, a type or a discriminator listed twice, a discriminator that is the wire name of a property of the base or of a variant.
6. **A hub result or event that SignalR writes with another discriminator is left out, with `SW3020`:** its declared type is a union with a variant whose nearest polymorphic type is another one (a variant that is a union itself, or one below it). The .NET client of SignalR 8, which the generated project references, writes the arguments of an invocation with their runtime type (`GetType()`), so a variant passed for a polymorphic parameter arrived without its discriminator, also in a flat hierarchy, and the hub refused the call. The generated .NET hub client passes such an argument in an internal `DeclaredArgument<T>` whose converter writes the value as its declared `T`, with the base's discriminator; a parameter is therefore never left out. (The client of version 10 writes an argument as an object, with the discriminator of its nearest polymorphic type.) The TypeScript client sends the JSON it is given. Wrapping the value in a property of a payload type makes it a declared type.
7. **Not modelled:** an interface as the base stays no type of the clients (`unknown`/`object`, `SW4002`), as interfaces are; integer discriminators, as before. *(Note: [ADR 0042](0042-json-model-gaps.md) models integer discriminators, variants without a discriminator, and `[JsonDerivedType]` without `[JsonPolymorphic]`.)*

For single-level hierarchies with an abstract base nothing changes in the output.
