# ADR 0002: Nullability and optionality are two orthogonal flags

Date: 2026-04-18
Status: Accepted

Extended by ADR 0033: optionality is a statement about one direction, so a type has a request shape and a response shape.

## Context

Existing TypeScript code generators in the ASP.NET space conflate "nullable" (the value may be `null` on the wire) with "optional" (the property key may be absent from the wire). The [pitfall reference](../pitfall-reference.md#1-null-is-not-undefined) shows how this conflation silently breaks client code: a C# `string? Nickname` round-trips to a TypeScript `nickname?: string` (optional), but the wire actually sends `{"nickname": null}` (key present, value null). Runtime checks like `if (p.nickname === undefined)` then never fire, and `p.nickname !== undefined` is misleadingly truthy.

## Decision

Every `FieldShape` in the IR carries two independent boolean flags: `IsNullable` (the value may be `null`) and `IsRequired` (the property key must be present on the wire). Adapters honour both flags independently when emitting target-language types.

## Consequences

- Easier: TS adapters can emit `x?: T | null` faithfully; .NET adapters can distinguish a nullable property from a missing one; the four combinations of nullability × optionality are all expressible on the wire.
- Harder: every IR-walking visitor must handle four cases (nullable × required) instead of a single tristate. Adapter authors are more likely to make off-by-one mistakes when emitting type signatures.
- Risky: the extractor must derive both flags correctly from C# — `string?`, `[Required] string`, `string Foo { get; init; } = ""`, and `required string Foo { get; init; }` are all different. Most of that complexity lives in the `NullabilityAnalyzer` and is the most failure-prone part of the extraction pipeline.

## Addendum (2027-01-02): the result of a hub method (#474)

The two flags were on every field and parameter, and not on the result of a hub method: `HubMethod` had a `ReturnType` and no place for its nullability. `Task<Message?>` was `Promise<Message>` and `Task<Message>` in the clients, and an `int?` that was null failed in the .NET client, because `InvokeAsync<int>` cannot read a null.

**Decision:** `HubMethod.IsReturnNullable` (IR addition) says whether the result may be null, by the rule for a REST body (`NullabilityAnalyzer.MayBeNull`, #246): a `Nullable<T>`, a reference type with `?`, and a reference type of code without nullable annotations. Such code says nothing about null and returns it for "none" like any other. Inside `Task<T>` and `ValueTask<T>` it is the nullability of `T`. A result has no optionality: SignalR always answers an invocation.

**An argument of a `[HubSendEvent]`** is nullable where its type is a nullable value type (`typeof(int?)`), which ADR 0008 had as never. `connection.On<int>` drops an event whose argument is null.

**Breaking:** the promise and the task of such a method, and the handler of such an event, have the null in their type. That is what the server sends.

## Addendum (2027-01-02): type arguments and the constraint of a type parameter (#320)

Elements and map values had their nullability (`ListTypeRef.ElementNullable`, `MapTypeRef.ValueNullable`), type arguments had none. `Box<int?>` was `Box<int>` and `Box<number>` in the clients. A `where T : struct` was lost as well, and with it the meaning of `T?`: in a C# type with the constraint it is a `Nullable<T>`, without it `T` itself where `T` is a value type.

**Decision** (two IR additions):

- **`NamedTypeRef.NullableArguments`** lists the positions of the type arguments that may be null. TypeScript writes `Box<number | null>`, C# `Box<int?>`. Two bodies of one status that differ only there are one body, with the null of either (`ResponseMerger.Distinct`): `Page<string>` and `Page<string?>` are one type for the server, and the annotation of an action often has no `?` where its return type has one. Elements and map values still have to agree (ADR 0019).
- **`TypeParameter.IsValueType`** is set for `where T : struct` and `where T : unmanaged`. TypeScript has no use for it: its `T | null` is right for every `T`. The .NET record repeats the constraint, under two conditions:
  - **The record has a `T?`,** itself or in a record it passes `T` on to. Without one the constraint changes nothing for the client, and adding it could break code that is generic over the record.
  - **Every type argument is a value type in the client:** a primitive value type, an enum, or the parameter of another record that keeps its constraint. A struct of the backend is a record class in the client, which `where T : struct` refuses.
- **Where the second condition fails,** the record has no constraint, and its type arguments that are value types become nullable (`Window<DateOnly?>`), so that its `T?` can still hold the null. The price is that a bare `T` of that record is nullable as well, for these arguments only. What a query or a form sends of such an object is nullable with them, at every depth.
- **A parameter that is the key of a dictionary,** in the record or in one it is passed on to, never gets a nullable argument: System.Text.Json reads no `Dictionary<Guid?, int>`, so every filled dictionary would fail. There a null of the `T?` cannot be read, as before.

Other constraints (`class`, `notnull`, an interface, `new()`) are not carried over: none of them changes what a `T?` is on the wire.

**Breaking:** a nullable type argument has its null in the client's types, and the record of a type with `where T : struct` has the constraint.
