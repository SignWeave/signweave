# ADR 0042: Four gaps in the JSON model

Date: 2026-12-03
Status: Accepted

Builds on ADR 0010 (polymorphism), ADR 0033 (request and response shapes) and ADR 0036 (hub JSON options). Applies to every target.

## Context

Issue #293 lists four things System.Text.Json does that the model did not know. In each case a generated client typed the JSON differently from what the server writes or reads:

1. **Numbers as strings.** `[JsonNumberHandling]` and the options' `NumberHandling` can make the server write numbers as strings, and `NaN` or `Infinity` as named strings.
2. **Fields and `[JsonInclude]`.** A field with `[JsonInclude]`, every public field under `IncludeFields = true`, and a non-public property with `[JsonInclude]` are on the wire. The model had none of them.
3. **Classes derived from a collection.** `class Tags : List<string>` is a JSON array. The model made it an empty record.
4. **`[JsonDerivedType]` without `[JsonPolymorphic]`.** The serializer treats such a type as polymorphic. The model did not, and it dropped integer discriminators and derived types listed without a discriminator.

The rule for all four: **match what is on the wire.** Warn where the generator cannot know. Nothing that works today changes without a reason, and no fix needs a change to the backend.

The behaviour below was measured with a throwaway ASP.NET Core backend on .NET 8 and .NET 10 (System.Text.Json 8 and 10). Both agree, except where noted. The tests named in each section pin it.

## Decision

### 4. `[JsonDerivedType]` without `[JsonPolymorphic]`, integer discriminators, no discriminator

What the serializer does (`DerivedTypeRoundTripTests.What_The_Serializer_Writes_And_Reads`):

| Declaration | Written | Read |
|---|---|---|
| `[JsonDerivedType(typeof(Cat), "cat")]`, no `[JsonPolymorphic]` | `{"$type":"cat",…}` | polymorphic, by `$type` |
| `[JsonDerivedType(typeof(Dog), 2)]` | `{"$type":2,…}`, a number | by the number; the string `"2"` fails |
| `[JsonDerivedType(typeof(Car))]` (no discriminator) | the derived type's fields, no `$type`, also as a property of another type | always as the base; the derived fields are dropped, and a `$type` in the JSON is ignored |
| a runtime type the base does not list | `NotSupportedException` | |
| an abstract base, read without a discriminator | fails | |
| string, integer and no discriminators mixed on one base | allowed | |
| an interface with `[JsonDerivedType]` | polymorphic, like a class | |
| a TypeInfoResolver modifier that adds polymorphism | polymorphic at run time | |

On .NET 8 a hub writes a result by its runtime type (ADR 0010, addendum); that is unchanged.

The decision:

- **One `[JsonDerivedType]` makes a type a union**, with `[JsonPolymorphic]` or without it. Without it, the discriminator property is `$type`, and the type has the defaults of `[JsonPolymorphic]`.
- **A variant's discriminator has a kind** (IR addition): `UnionVariant.DiscriminatorKind` is `String`, `Integer` or `None`. `Discriminator` holds the text: the string, or the digits of the number. A variant without a discriminator is not in `DiscriminatorStrategy.Mapping`. The default is `String`, so a model written before this record means what it meant.
- **The duplicate check follows the serializer.** `"1"` and `1` are different discriminators. Two variants without one are no duplicates.
- **TypeScript:** an integer is an arm with a number, `({ $type: 2 } & Dog)`. A variant without a discriminator is an arm whose discriminator is missing, `({ $type?: undefined } & Car)`. That is the arm a base that is not abstract already has. A `switch` on `$type` narrows the other arms; such a variant is in the `default` branch.
- **Such an arm is in the response shape only.** The server reads a value without a discriminator as the base. It drops the derived fields, and it answers 500 when the base is abstract. So the request shape (`AnimalInput`) has the variants with a discriminator, plus the base if it is not abstract. A union with such a variant therefore has two shapes.
- **No `SW4007` for the TypeScript family.** A TypeScript client loses nothing it receives. What it cannot send, its request type leaves out, so the compiler already tells the developer. A warning would only ask for a backend change the client does not need.
- **A base that lists itself** (`[JsonDerivedType(typeof(Node), "node")]` on `Node`) is accepted, with or without `[JsonPolymorphic]`. The serializer accepts it too: it writes a `Node` as `{"$type":"node",…}` and reads it back as a `Node`. The base is then a variant of its own union with its own discriminator. It gets no arm without a discriminator, because the server never writes one.
- **A generic base is not a union** (`SW4008`). With `[JsonDerivedType(typeof(IntBox), "int")]` on `Box<T>` and `IntBox : Box<int>`, the derived type derives from one version of the base (`Box<int>`). The model keeps no type arguments for a base; a generic base is merged into the records below it. Without them, the TypeScript union would lack its type parameter, and the .NET variant would derive from `Box` with an unknown `T`; neither compiles. So the generic type stays a plain record, as it was before this ADR, and `SW4008` says the derived types are missing. Modelling them would need type arguments for a record's base, which is a larger change.
- **A generic derived type is no variant either** (`SW4008`). With `[JsonDerivedType(typeof(Wrap<int>), "w")]` on a non-generic `Thing` and `Wrap<T> : Thing`, the variant is one version of `Wrap<T>`. A union's variant in the model is a type without type arguments, so the TypeScript arm would name `Wrap` without its type argument, and the .NET attribute `typeof(Wrap<T>)` with an unknown `T`; neither compiles. So `Thing` stays a plain record, as it was before this ADR, with `SW4008`. Modelling it would need type arguments for a variant, in the variants and in the discriminator mapping, and the .NET record of a generic type with an optional member of its type parameter would need a fix of its own. That is more than this ADR takes on.
- **An abstract base that lists itself has no arm.** The serializer cannot create an abstract type, so with `[JsonDerivedType(typeof(Abs), "abs")]` on `abstract class Abs` it refuses every value of the type. The union has only the derived types; without any, `Abs` stays a plain record.
- **.NET:** the record lists the variant as the server does: `[JsonDerivedType(typeof(Dog), 2)]`, `[JsonDerivedType(typeof(Car))]`. The client's serializer then reads and writes exactly what the server's does. That includes reading a `Car` as the base, so the base record is **not abstract** when a variant has no discriminator, even where the server's base is. An abstract one could not be read at all. The new warning **`SW4007`** says that the .NET client loses the derived fields, as the server does. It is reported for the `dotnet` target only: the TypeScript arm keeps every field.
- **An interface** stays as it was: no type of the clients (`SW4002`).
- **A resolver with modifiers** in the JSON options (`new DefaultJsonTypeInfoResolver { Modifiers = { … } }`, `….WithAddedModifier(…)`) can make any type polymorphic, or rename and drop members, at run time. What it does is not read. It is reported with `SW1004`, whose meaning grows to cover it.

## Consequences

- **Breaking, TypeScript:** a type with `[JsonDerivedType]` and no `[JsonPolymorphic]` was an interface; it is a union now. A variant with an integer discriminator, or none, was missing from a union; it is an arm now. Code that built a value with only the base's fields and no `$type` still compiles where the base is not abstract. A union with a variant without a discriminator gets an `Input` type, which does not have that variant.
- **Breaking, .NET:** such a base record gets `[JsonDerivedType]` attributes and loses `sealed`. A base whose variants include one without a discriminator is no longer `abstract`.
- **A base that lists itself** no longer stops the generator; an abstract one gets no arm for itself. A generic base with `[JsonPolymorphic]`, or a base with `[JsonPolymorphic]` that lists a generic derived type, generated code that did not compile; it is a plain record now, reported with `SW4008`.
- **`SW4007`** and **`SW4008`** are new; `SW1004` covers resolvers with modifiers.
