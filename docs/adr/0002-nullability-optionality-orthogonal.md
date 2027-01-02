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

## Addendum (2027-01-02): a `T?` that stands for a value type (#477)

Roslyn marks the type of `T? From` in `Range<DateOnly>` as annotated, although it is a plain `DateOnly`: without `where T : struct` the `?` says nothing about a value type. SignWeave took the annotation for the answer, and the .NET client compared a `DateOnly` with null.

**Decision:** `NullabilityAnalyzer.IsNullable` is the one rule, for a member, a parameter, an element, a map value and a type argument: a `Nullable<T>`, or an annotated type that is not a value type. A type parameter itself (`T?` in the declaration of `Range<T>`) stays nullable, since it may stand for a reference.

- **In the .NET client a `Range<DateOnly>`** in a query object or inside a form sends both members always. The server cannot tell a missing key from the default of the type. Where a constructor of the backend's type sets another default, leaving the member out no longer gives it, as for any plain value member. A form record of its own, and the TypeScript clients, leave out a member that is not set.
- **A member inherited from a generic base** (`class IntRange : Range<int>`) is an `int` in the clients and no longer an `int?`. The server refuses a null there. A request may leave it out where it may leave out a member of the type itself: what model binding says about a member belongs to the record that has its field, which for a generic base, and for an excluded one, is the record of the derived type.
- **The TypeScript type `Range<T>`** still has `T | null` for every `T`. What a client reads is right, and a null it sends in a JSON body for a value type is refused by the server. The .NET client has the same gap for a struct of the backend, which is a record class there.
- **A `T?` with `[BindRequired]` or `[Required]`** in a query object or a form has no null of its own, as another member with the attribute: the client would leave the key out. The null of a type argument stays: `T Value` of a `Filter<int?>` is an `int?` in the client, which leaves the key out where the caller gives it a null.

## Addendum (2027-01-02): a member without nullable annotations (#354)

A body (#246) and the result of a hub method (#474) of code without nullable annotations may be null. A member of such code was not: `public string Text { get; set; }` was `string Text` in the .NET record and `text: string` in TypeScript, while the server wrote `"text":null` for every object nobody gave a text, and left the key out under `WhenWritingNull`. The compiler of the client then vouched for a value that was not there.

**Decision:** `FieldShape.IsNullable` is true for a member of a reference type without annotations (`NullabilityAnalyzer.MayBeNull`), the rule for a body. An argument of a hub event of a receiver interface follows it as well, since the server sends it; the `typeof(string)` of a `[HubSendEvent]` carries no annotation, and stays as it is. What the server demands does not change:

- **`IsRequired` stays as it is.** A request still asks for the member (ADR 0033): it costs a caller an argument and never a refused request. The caller may give a null, which the server accepts.
- **A member with `[Required]`**, or with an attribute derived from it, is not nullable. In a positional record the attribute of the parameter counts: the framework refuses to run with one on the property. The server refuses a request with a null for it, and it is how such code says that a member always has a value.
- **A member whose type is a type parameter** (`T Value`) is what its argument is, and one that a class inherits from a base closed over a reference (`Note : Base<string>`) is a `string` of this code. Elements, map values and type arguments stay as they are: code without annotations writes `List<string>` for a list of texts, and a null in every element would be asked about everywhere for a case that is rare.
- **A parameter** of an action or a hub method stays as it is: it is only sent.
- **Evidence for telling bodies apart** (ADR 0038) keeps counting such a member. The client looks for its key, which the server writes for a null as well.

**The alternative,** the `?` in the .NET client only: TypeScript would have gone on to say `string` for a null that arrives, and the two clients would have disagreed about one member. A hint in the configuration to keep the old types was left out: a backend that means "never null" can say so with annotations or `[Required]`.

**Breaking** for the clients of a backend without annotations, for every member of a reference type it sends. A backend with annotations gets the same client as before.

## Addendum (2027-01-02): a body the server does not need (#337)

`RestBody` had a type and a content type, and nothing that said whether the request needs it. `Poke([FromBody] LanternDraft? wish)` was `poke(body: LanternDraft)` and `PokeAsync(LanternDraft body)`, so the action's "no wish" could not be sent. Measured with ASP.NET Core 10 (`OptionalBodyBindingTests`), what a parameter gets from a request without a body, which has no content type either:

| The body parameter | Without a body | JSON `null` |
|---|---|---|
| `T?`: a class, a struct, an enum, `int?`, `string?`, a list, `JsonElement?`, with or without `= null` | `null` | `null` |
| `T`, annotated as never null, or in code without nullable annotations | 415 | 400 |
| `int count = 5` | 5 | 400 |
| `T wish = null!` | `null` | `null` |
| `[Required] T?`, also on the parameter an override overrides | 400 | 400 |
| `[BindRequired] T?` | `null` | `null` |
| `EmptyBodyBehavior.Disallow` on a `T?` | 415 | 400 |
| `EmptyBodyBehavior.Allow` on an `int`, on a reference in code without annotations | 0, `null` | 400, `null` |
| `EmptyBodyBehavior.Allow` on a reference that is never null | 400 | 400 |

Without `[ApiController]` and with `SuppressModelStateInvalidFilter` nothing that is accepted is refused; some refused requests run the action with an invalid model state instead. `EmptyBodyBehavior` of an overridden parameter does not count, its `[Required]` does. A `Content-Type` without a body gives an `int count = 5` a 0 and not its 5. Of two actions on one route that `[Consumes]` tells apart, a request without a content type is an `AmbiguousMatchException` where both have the attribute, and reaches the one without it otherwise, with a 200. Before .NET 7 the framework did not look at the `?` or the default (read in its source, not measured).

**Decision** (IR addition):

- **`RestBody.IsOptional`** is set where a request without a body reaches the action with a valid model state (`NullabilityAnalyzer.IsOptionalBody`). Where the source leaves it in doubt the body stays required, as it was: a reference in code without nullable annotations, an attribute derived from `[FromBody]`, which may set the behavior in its constructor, and `MvcOptions.AllowEmptyInputInBodyModelBinding`, which is not read.
- **Where another action answers the same method and route the body is required too** (`SharedRoutes`), whichever controller has it and also where the target leaves it out. Without a body the request could run that action, and the caller would get its 200.
- **One flag and not two.** A body has no key that is there or not. What a client can leave out is the body, and a JSON `null` says nothing else to a parameter that takes both. So a caller's `null` and a body left out are one request, without a body and without a content type. It is the one form every optional body accepts.
- **The body keeps its place** (ADR 0044): `body?: T | null`, and `T? body = null`. Where a required parameter follows, neither language allows a default there. The body is then `T | null | undefined`, or `T?` without a default, and the caller passes the null.

**Dropped:**

- **An optional body behind the required parameters.** It would change places with `params`, or with a header parameter in .NET. A call written before could then compile and send something else: a `string? body` and a `string key` are both a text.
- **A JSON `null` for `null`.** An `int count = 5` and an `int` with `EmptyBodyBehavior.Allow` refuse it, and to every other optional body it is the same as none.
- **Reading `AllowEmptyInputInBodyModelBinding`.** It opens every body of the backend at once, and the client has never lacked a body that such a backend asks for.

**Consequences:** a call that passes a body compiles as before, and its request is the same to the byte. The Variables type of a mutation has `body?: T | null | undefined`, and a class that implements the interface of a .NET client needs the `?`. In the TypeScript family an operation with an optional body on `GET` or `HEAD` is still left out (`SW2013`).
