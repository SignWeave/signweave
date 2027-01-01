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

### 1. Numbers as strings

What the serializer does (`NumberHandlingRoundTripTests.What_The_Serializer_Writes_And_Reads`, and the throwaway backend), the same on .NET 8 and 10:

| Declaration | Written | Read |
|---|---|---|
| `[JsonNumberHandling(WriteAsString)]` on a property | `"7"`; in a list `["1","2"]`, in a dictionary `{"k":"1"}`; a `double` NaN as `"NaN"` | a number. A string is refused, also under the web defaults: the attribute replaces the options for its property |
| `[JsonNumberHandling(AllowNamedFloatingPointLiterals)]` on a `double` | `"NaN"`, `"Infinity"`, `"-Infinity"`; any other value as a number | a number or a name; a number in a string is refused |
| `AllowReadingFromString`, the web default of MVC and of the HTTP JSON options | a number | a number or a string |
| `[JsonNumberHandling]` on a class | every number and list of numbers of the class, inherited members too; not a member with an attribute of its own (`Strict`), not the members of another type it holds | |
| a class derived from one with the attribute | plain numbers: the attribute is not inherited | |
| `NumberHandling = WriteAsString` in the options | every number, also `ProblemDetails.status` and an `int` body | a number; a string is refused (the web default is replaced) |
| the hubs | `Strict` by default; `AddJsonProtocol` options as above | |
| the attribute on an enum, a string or an object | the serializer refuses the type (`InvalidOperationException`) | |

The decision:

- **The model says how a number is written** (IR addition): `JsonContext.NumberFormat` and `FieldShape.NumberFormat`, of the flags enum `NumberWireFormat` (`String`, `NamedFloatingPointLiterals`). Only the flags that change what is written count. `AllowReadingFromString` changes nothing, so the web default changes no type. A field gets a format only where its type holds a number; named literals only where it holds a `float` or `double`. The order is the serializer's: the property's attribute, else the record's, else the options.
- **The options are read** for REST, the HTTP JSON options and the hubs: members of `JsonNumberHandling`, joined with `|`. Anything else is reported with `SW1004`, and numbers are then taken as plain numbers, the default.
- **The type-level attribute is not inherited.** A derived record repeats a base member whose numbers it writes differently. That is the same mechanism ADR 0033 uses for members it reads differently.
- **TypeScript:** where the client receives a number the server writes as a string, the type is `` `${number}` ``. A `float` or `double` with either flag also has `"NaN" | "Infinity" | "-Infinity"`. Where the client sends, the type stays `number`, which the server always reads. So a type with such a field that is sent and received has two shapes (`Reading`, `ReadingInput`). A response body, a hub result and an event parameter follow the options of their side.
- **.NET:** the client's options get `NumberHandling`: `AllowReadingFromString | AllowNamedFloatingPointLiterals` where the server writes strings, `AllowNamedFloatingPointLiterals` where it writes names. The REST options and the hub protocol each follow their own side. A record property whose numbers the options do not cover gets `[property: JsonNumberHandling(…)]` with every flag it needs, because the attribute replaces the options. The client still writes plain numbers.
- **REST and the hubs can differ.** `NumberFormat` is one of the facts ADR 0036 compares. In the TypeScript family a type has one form for both sides, so where its numbers differ, the hub member is left out with `SW3022`. The .NET client needs no warning: each side's options read what that side writes, and a member's own attribute is the same on both sides (`NumberHandlingRoundTripTests.A_Type_REST_And_The_Hubs_Write_Differently_Round_Trips_On_Both`).
- **`IResult` responses use the HTTP JSON options** (measured on .NET 8 and 10): `IResult`, `TypedResults`, `Results<…>` and `Results.Json` in a controller. `ActionResult<T>` uses the MVC options. `TypedResults.Problem` uses the MVC options when `AddProblemDetails` is registered, else the HTTP options. The client is typed with the MVC options, as for names and enums (ADR 0025), and `SW1002` names a difference in how numbers are written.
- **A class-level attribute and the runtime type.** MVC writes the runtime type of a value. A class derived from one with `[JsonNumberHandling]` does not inherit it, so it writes plain numbers, even where the action declares the base. The generator sees only the declared type and cannot know this.
- **`` `${number}` `` is text.** `Number(x)` turns it into a JavaScript number, which loses precision beyond 2^53 for a `long` or `ulong` and beyond about 15 digits for a `decimal`. Where that matters, use `BigInt(x)` or a decimal library.
- **Decided here: `` `${number}` ``, not `string`.** It says that the text is a number. It accepts every text the server writes for a number. Names are added for `WriteAsString` alone because the serializer writes `"NaN"` even without the named-literals flag (measured).
- **Not modelled:** a status with several bodies (ADR 0038) tests its forms with plain types. A field of a type parameter (`T Value`) in a class with the attribute stays plain.

### 2. Fields and `[JsonInclude]`

What the serializer does (`JsonFieldRoundTripTests.What_The_Serializer_Writes_And_Reads`, and the throwaway backend), the same on .NET 8 and 10:

| Member | Written | Read |
|---|---|---|
| a field with `[JsonInclude]`: public, private, internal or protected | yes | yes |
| a property with `[JsonInclude]` and a non-public getter or setter, or non-public itself | yes | yes |
| a `readonly` field with `[JsonInclude]` | yes | no; only through a parameter of the constructor |
| a public field without the attribute | only with `IncludeFields = true` | only with `IncludeFields = true` |
| a `readonly` public field, `IncludeFields = true` | yes | no |
| a `readonly` field, `IgnoreReadOnlyFields = true` | no, also with `[JsonInclude]` | no |
| a property without a setter the serializer may use, `IgnoreReadOnlyProperties = true` | no, unless it is a collection (a list, an array, a dictionary) | through the constructor, as without the setting |
| a static field with `[JsonInclude]` | no | no |
| `[JsonPropertyName]` on a private field | honoured | honoured |

A field of a base class and a field of a record behave the same way. The hub protocol's serializer does too. Model binding (a query, a form) sets public properties only, never a field or a non-public property.

The decision:

- **A field the serializer writes or reads is a field of the model,** with the same facts as a property: wire name, nullability, whether a payload needs its key, its constant initializer, whether the server writes and reads it. A `readonly` field is written and not read, so it is in the response shape only (ADR 0033).
- **A non-public property with `[JsonInclude]` is a field of the model** too. Before, every non-public property was skipped.
- **`IncludeFields` is read from the options** (IR addition: `JsonContext.IncludeFields`), for REST, the HTTP JSON options and the hubs. Only a constant `true` or `false` is read. Anything else is reported with `SW1004`, and public fields are then taken as left out, the default.
- **`IgnoreReadOnlyFields` and `IgnoreReadOnlyProperties` are read** the same way (IR addition: `JsonContext.IgnoreReadOnlyFields`; `JsonContext.IgnoreReadOnlyProperties` existed and is now set). Under them, a `readonly` field, or a property without a setter that is no collection, is not written. A backend that sets neither keeps what it had.
- **A query and a form have no fields.** Model binding never sets a field or a non-public property (measured, query and form: `JsonFieldRoundTripTests.Model_Binding_Sets_No_Field_And_No_Non_Public_Property`). So a record that is only bound has none of them in its request shape, as for `[BindNever]`. A form has a type of its own and was never affected.
- **A record that is a query object or a form object and a JSON body as well** has the fields in its request shape, because the body sends them. The query or form parameter still asks only for what model binding sets. So a call that compiled before the fields were on the wire still compiles. IR addition: `FieldShape.IsSerializerOnly`, true for a field and a non-public property. `TypeShapes.NotBound` lists such members of a record and its bases, and `TypeShapes.Field` finds a field by its C# name.
  - **TypeScript:** the parameter's type leaves them out: `query(both: Omit<Both, "publicField" | "hidden">)`. This holds at every depth: an object inside a query object or a form loses them too. Its parent becomes a mapped type that keeps every key as optional as before, and replaces only the object's type: `{ [K0 in keyof Outer]: K0 extends "in" ? (… Omit<V0, "f"> …) : Outer[K0] }`. The method, the URL helper and the TanStack factories use the same type. A collection of objects is never sent member by member (#294), so it needs no such shape.
  - **.NET:** the record's constructor takes the other members. Such a member is an init property that may be null: `new Both(1) { PublicField = 2 }`. A null one is not written, so the server keeps its own value. The bases of such a record have their fields as init properties too. A derived record inherits them and does not pass them to its base: `record DerivedQuery(int Page, int Extra) : BaseQuery(Page)`.
  - **A member the server demands** (`[JsonRequired]`, a C# `required` field) is an init property that may be null as well, not a `required` one. A `required` property would break the query or form call, which never sends the member: `new Demanding(1)` fails with CS9035 (measured on net8.0 and net10.0; netstandard2.0 would also need `SetsRequiredMembersAttribute`). So a body without the member still compiles, and the server answers 400, as it did before the field was on the wire. The property's doc says that a JSON body needs it.
- **The hubs and REST can differ.** A type both use keeps REST's form. Where the hubs' options put other members on the wire (`IncludeFields`, `IgnoreReadOnly…`), a hub member that reaches the type is left out with `SW3022`, as for an ignore condition (ADR 0036). This holds for the .NET client too: a record has one set of members, so a member only one side writes or reads would be lost on the other.
- **IResult responses** are written with the HTTP JSON options (measured: `Results<Ok<T>, …>`, `IResult` with `TypedResults`, `Results.Json(x)`; `ActionResult<T>` uses `AddJsonOptions`). They are typed with `AddJsonOptions`, as their wire names and enums are (ADR 0025), and `SW1002` names a difference in these settings.
- A field has no `[ClientRename]`: that attribute is for properties.

### 3. Classes derived from a collection

What the serializer does (`CollectionClassJsonRoundTripTests.What_The_Serializer_Writes_And_Reads`, and the throwaway backend):

| Class | Written | Read |
|---|---|---|
| `class Tags : List<string> { public int Extra … }` | `["a","b"]`; `Extra` is not written | from an array; an object fails |
| derived from `Collection<T>`, `HashSet<T>`; a custom `ICollection<T>`; `Page<T> : List<T>` | an array | from an array |
| derived from `ReadOnlyCollection<T>` | an array | `NotSupportedException` |
| implements only `IEnumerable<T>` | an array | `NotSupportedException`; a hosted POST answers 500 |
| `class Lookup : Dictionary<string, int> { public int Extra … }` | `{"x":1}`; `Extra` is not written | from an object; a key `"extra"` is a key, not the property |
| a custom `IReadOnlyDictionary<,>` | an object | `NotSupportedException` |
| derived from `ArrayList` | an array of anything | |

The decision:

- **A class or struct of the backend's that implements `IDictionary<TKey, TValue>` or `IReadOnlyDictionary<TKey, TValue>` is a map; one that implements `IEnumerable<T>` is a list.** That is the `MapTypeRef` or `ListTypeRef` the model has for the framework's collections. The class's own properties are not on the wire, so they are not in the model.
- **The shape follows the class:** a set where it implements `ISet<T>`, a read-only list where it derives from `ReadOnlyCollection<T>`, a list where it implements `IList<T>`, and a plain enumerable otherwise. On the wire they are all arrays; the shape only picks the .NET client's type.
- **Only types of the backend.** A type of the framework (`System.*`, `Microsoft.*`) stays as it was: those are #288. So does a class with a `[JsonConverter]` of its own, and one without a generic element type (`ArrayList`), which has no element to type.
- **Only where JSON carries the type:** a member, a body, a response and a hub payload. A query and a form are read by model binding, not by the serializer, and this decision does not change them. There, such a class is sent as its collection (#302, ADR 0033, addendum).
- **No record for the class.** The walker still visits it, and reaches the types it holds through its element types. A record nothing references is pruned, as before.
- **No warning for a class the server cannot read.** A `ReadOnlyCollection<T>` or a bare `IEnumerable<T>` in a request is refused by the server whatever the client sends. That is a backend bug, not a gap in the client.
- **A class that holds itself is the any-type** (`SW4002`): `class Tree : List<Tree>`, also through other collections or type arguments (`class Folder : Dictionary<string, List<Folder>>`), and a class derived from one. Newtonsoft's `JToken` is such a class, and `JObject` and `JArray` derive from it. Written out as a list or a map it has no end, and a record would be untrue, as the server writes an array or an object. A record of it is in the model only for another reason: as a variant of a union, as a base, for a route parameter, or with `[ClientInclude]`. A cycle through a class with members (`class Ring : List<Link>`, `Link.Next` of type `Ring`) has an end, because `Link` is a record. *(Addendum of 2027-01-01, #467: the decision had not covered the case, and the generator ended with a stack overflow.)*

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

- **Breaking, TypeScript:** a received number that the server writes as a string is `` `${number}` `` now, not `number`. A `double` the server may write as a name also has the names. Code that calculates with such a member converts it first (`Number(reading.count)`, or `BigInt` for a large `long`). A type with such a field that is sent and received gets an `Input` type. Where a type of the backend already has that name, the `Input` type gets a `_` behind it (`MoneyInput_`); before, generation failed (ADR 0033).
- **Breaking, TypeScript:** a hub method or event whose type REST and the hubs write with different numbers is left out with `SW3022`. Before, it was typed with REST's numbers. To get it back, configure both sides alike, or give the hub member a type of its own.
- **.NET:** the client could not read these strings before; it threw a `JsonException`. Now its options or a property attribute read them. Nothing that worked changes.
- `JsonContext.NumberFormat`, `FieldShape.NumberFormat`, `NumberWireFormat` and `NumberKinds` are new. `SW1004` also covers a `NumberHandling` that cannot be read, and `SW1002` a `NumberHandling` of the HTTP JSON options that differs.

- **Breaking, every target:** a type with a field that has `[JsonInclude]`, with public fields under `IncludeFields = true`, or with a non-public property that has `[JsonInclude]`, gains those members. A TypeScript object literal of the request type needs the new required members; a .NET record has more constructor parameters. A call with a query or form parameter that compiled before still compiles. In TypeScript the parameter's type leaves those members out, also in an object inside it. A .NET record that is also a query object or a form object gets them as init properties, and so do its bases.
- `JsonContext.IncludeFields` and `JsonContext.IgnoreReadOnlyFields` are new; `SW1004` also covers these settings and `IgnoreReadOnlyProperties` where they are no constant. `SW3022` also leaves out a hub member of the .NET client, where REST and the hubs put other members on the wire.
- An indexer (`this[int]`) was a member called `this[]`; the serializer never writes one, and it is gone.

- **Breaking, every target:** a member, body or response whose type is a class derived from a collection was a record with the class's own properties (often empty). It is an array or a map now, as on the wire. The record is gone.

- **Breaking, TypeScript:** a type with `[JsonDerivedType]` and no `[JsonPolymorphic]` was an interface; it is a union now. A variant with an integer discriminator, or none, was missing from a union; it is an arm now. Code that built a value with only the base's fields and no `$type` still compiles where the base is not abstract. A union with a variant without a discriminator gets an `Input` type, which does not have that variant.
- **Breaking, .NET:** such a base record gets `[JsonDerivedType]` attributes and loses `sealed`. A base whose variants include one without a discriminator is no longer `abstract`.
- **A base that lists itself** no longer stops the generator; an abstract one gets no arm for itself. A generic base with `[JsonPolymorphic]`, or a base with `[JsonPolymorphic]` that lists a generic derived type, generated code that did not compile; it is a plain record now, reported with `SW4008`.
- **`SW4007`** and **`SW4008`** are new; `SW1004` covers resolvers with modifiers.
