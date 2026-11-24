# ADR 0033: A type has a request shape and a response shape

Date: 2026-11-24
Status: Accepted

Extends ADR 0002.

## Context

One C# type means one thing when a client sends it and another when a client receives it. The IR had one `RecordType` per C# type and no notion of the direction, and the generated type answered both with what is a statement about requests:

- **A property the server never reads was a field a caller had to fill (#199).** `public int Offset => (Page - 1) * Size;` became a required `offset: number`. The serializer writes such a property and never reads one; model binding skips it as well.
- **A response field the server always writes was optional (#200).** `string? Note { get; set; }` became `note?: string | null`. Without an ignore condition the server writes `"note": null` every time, so `?` made every reader handle an `undefined` that cannot occur. `IsRequired` (ADR 0002) answers "does a payload need this key", which is a question about what the server reads.

ADR 0002 keeps nullability and optionality apart. It does not say whose optionality: the key a server may leave out and the key a client may leave out are two facts.

## Decision

### 1. The IR holds the facts, the adapters derive the shapes

- **Per field** (`FieldShape`), next to `IsNullable` and `IsRequired`, which stay orthogonal:
  - `IsReadByServer`: the server reads the field from a payload it receives.
  - `IsWrittenByServer`: the server writes the field into a payload it sends.
  - `IsRequired` keeps its meaning and is now named for what it is: the key must be present in a payload the server reads.
- **Per type** (`TypeDefinition.Directions`): `Sent`, `Received`, both, or `None` when no position names the type (section 6).
- **Two shapes** follow from these, and `TypeShapes` in `SignWeave.Core` derives them for every adapter:
  - the **request shape** has the fields the server reads, optional where `IsRequired` is false;
  - the **response shape** has the fields the server writes. When a field is optional there is section 5.
  - A type **has two shapes** when it is used in both directions and the two differ, in a field or in a type a field refers to.
- **The IR names no emitted type.** What an adapter makes of two shapes is its business (sections 3 and 4).
- A property the server neither reads nor writes is no field, as a `[JsonIgnore]` property was no field before.

### 2. What "the server reads" and "the server writes" mean is what the framework does

`JsonMemberPremiseTests` asks the real System.Text.Json, with the web defaults; `QueryObjectBindingTests` (ADR 0031) asks the real model binder. The extractor follows them (`JsonMemberAccess`):

| Property | Read | Written |
|---|---|---|
| public getter and public setter, `init`, `required` | yes | yes |
| getter only: a computed value, an auto-property without a setter | no | yes |
| getter only, and the constructor the serializer uses has a parameter of its name (a positional record, a class with one public constructor, `[JsonConstructor]`) | yes | yes |
| getter only, a collection or an object | no | yes |
| the same with `[JsonObjectCreationHandling(Populate)]` on the property or the type | yes | yes |
| non-public setter (`private set`, `internal set`, `protected set`) | no | yes |
| non-public setter with `[JsonInclude]` | yes | yes |
| non-public or no getter | yes | no |
| `[JsonIgnore]`, `[JsonIgnore(Condition = Always)]` | no | no |
| `[JsonIgnore(Condition = WhenReading)]` | no | yes |
| `[JsonIgnore(Condition = WhenWriting)]` | yes | no |
| `[JsonIgnore(Condition = Never / WhenWritingNull / WhenWritingDefault)]` | yes | yes |

- **The constructor the serializer uses:** the one with `[JsonConstructor]`, else a public one without parameters, else the only public one. A parameter is matched to a property by name without regard to case.
- **Whether a member is read is a fact about the member and the type that is deserialized.** The constructor is that type's, so a getter-only member a base declares is read for a derived type whose constructor binds it (`Product(Guid id, string name) : base(id)`), and not for the base alone; or the base reads it and a derived type does not.
  - A record's `Fields` hold its own members. Where the server reads or writes an inherited member otherwise for the record than for the base that holds the member's field, the record **redeclares** the field with its own facts, and an adapter lets a record's field win over a base's field of the same name (`TypeShapes.Merge`).
  - A base that is flattened into a record (a generic or an excluded base) has its members read for that record.
  - A variant of a polymorphic base is a derived type like any other.
- **Explicitly required:** the `required` modifier, `[Required]` and `[JsonRequired]` make `IsRequired` true. The server refuses a request without such a key (`RequestKeyPremiseTests`).
- **A query object is read by model binding, not by the serializer,** and the two differ in one case: model binding fills a collection or an object in a property without a setter in place. A field that is a query member (ADR 0031) is therefore read, whatever the serializer would do with it. A value needs its setter with both.
- **A form** (ADR 0026) has no type of its own; its members become form fields. A member model binding never reads is no form field: a value, a file and an array without a public setter.
- **Before this ADR every `[JsonIgnore]` removed the property,** whatever its condition. A property with `Never`, `WhenWritingNull` or `WhenWritingDefault` is on the wire and is now a field.

### 3. The TypeScript family emits a type with two shapes twice

- **The response shape keeps the type's name, the request shape gets the suffix `Input`:** `Customer` and `CustomerInput`. The request shape follows the response shape in `schema.ts`.
- **A type used in one direction only keeps its name** with that direction's shape. A type whose two shapes are the same is emitted once.
- **A position names the shape of its direction.** A request body, a path or query parameter, a form member and a parameter of an invoked hub method name the request shape; a response body, a hub method's result and a receiver event's parameter the response shape. The same holds inside a type: a field of `CustomerInput` whose type has two shapes refers to that type's `Input`, also as an element, a dictionary value, a type argument (`Page<CustomerInput>`) or a variant of a union (`FigureInput = … & CircleInput | …`).
- **A generic type** is emitted twice only for a difference of its own (`EnvelopeInput<T>`); otherwise it takes the `Input` type as its argument.
- **What was received can be sent back without a cast,** wherever that is sound: a value of the response shape is assignable to the request shape of the same type, because the request shape has no field the response shape lacks and requires no key the response shape may leave out. A type-check test holds this (`RequestResponseShapeTests`), for nested types, generic types and unions too. Where the server may leave out a key a request needs, the assignment is an error, and rightly so.
- **`[ClientRename]` renames both shapes:** the request shape is the renamed name with `Input`.
- **`<Name>Input` is an emitted identifier like any other.** When it is the name of another emitted type, generation fails with the name-collision error (#54), which names the type and says that its request shape is what clashes. `[ClientRename]` on either type resolves it. Nothing is renamed automatically.

### 4. The .NET client keeps one record per type

- **No second record.** A generated record is a positional record that the client serializes and deserializes itself, and nullability already says what a caller may leave empty. Two records per type would double every contract and make a caller convert between them by hand, where TypeScript's structural typing makes the conversion free. The .NET client has no `undefined` either: a missing key and a `null` both arrive as `null`.
- **A record used in one direction only leaves out what does not cross the wire in that direction:** a record that is only sent has no property the server never reads, and a record that is only received none the server never writes. A record used in both directions keeps every property, so a caller who builds one to send still passes a value for a property the server ignores.
- **A base record** has a record of its own, as before. Its fields cross the wire in every direction its derived records do, so it leaves out only what none of them has, and a derived record forwards exactly what its base has left.
- A field a derived record redeclares (section 2) is the base's property where the base has it.

### 5. Response shape: a field is optional only if the server can leave it out

Decided here, implemented with #200: a field of the response shape is optional only where the serializer's ignore condition, or a `[JsonIgnore(Condition = …)]` on the property, lets the server leave the key out. Until then the response shape keeps the optionality of the request shape.

### 6. Directions come from where a type is reachable

`TypeDirectionAnalysis` runs on the extracted operations and hub methods, after the types nothing references are removed (#176). So what a target leaves out gives no direction.

- **Sent:** a request body, a path or query parameter (a query object and its members included), a form member, a parameter of a hub method the client invokes.
- **Received:** a response body of every arm (handler, derived, global, well-known types), the result of a hub method, a parameter of a receiver event.
- **A type gives its directions to what it references:**
  - through a field: `Sent` only through a field the server reads, `Received` only through one it writes;
  - a polymorphic base to its variants.
- **A derived record does not make its base sent or received.** No position names the base, so it has no direction. Its fields are the record's, though, so the types they reference get the record's directions. Naming one variant does not make the base's other variants sent or received either.
- **A type nothing references** is in the model because it is included explicitly (`[ClientInclude]`, an `include` entry by name). Nothing says how the client uses it, so it is taken as used in both directions, and so are the types only it references. Such a type gets an `Input` type like any other when its two shapes differ.
- **No shape is emitted that nothing emitted references.** This continues #176:
  - A type that is left without a direction is referenced only through a field that does not cross the wire where its record is used (a computed member of a type that is only sent). It is removed from the model like an unreferenced type, with the warnings about it.
  - A field that crosses the wire in no direction its record is used in is removed with it: no shape has it.
  - A union nothing names goes, and with it the variants nothing else names. One variant that is named keeps its base.
  - **A record that is only a base** stays in the model, without a direction, for the records derived from it. The TypeScript family flattens it into their interfaces and emits no interface for it, so it takes no name there and cannot collide; the .NET client emits its record.
- **`None`** on a type that is no base is left for a model that was not extracted (a model built by hand). Adapters take it as both directions.
- **Hubs** take part with the same rules. The facts of a field are those of the REST serializer, which is the JSON context the type graph is built with today for hub payloads as well.

## Consequences

- **Easier:** a caller no longer makes up values the server ignores, and the generated types say what is on the wire in each direction.
- **Breaking** for the TypeScript family wherever a type that is sent and received has a property the server never reads: the parameter type becomes `…Input`. Code that passes a received value keeps compiling; code that names the parameter's type has to name the `Input` type, and an object literal must drop the properties that are gone.
- **Breaking** beyond the shapes: the TypeScript family no longer emits an interface for a base that no position names, and a polymorphic base of which only single variants are named loses its union and the other variants.
- **Harder:** an adapter that names a type has to know the direction of the position. In the TypeScript adapter `TypeNameResolver` and `TypeRenderer` take it; a position that forgets it names the response shape.
- **Not modelled:**
  - `JsonSerializerOptions.PreferredObjectCreationHandling` and `IgnoreReadOnlyProperties` are not detected; only the attributes on a property or a type are. With `IgnoreReadOnlyProperties` a getter-only value or object is not written, a getter-only collection still is.
  - A type used both as a JSON body and as a query object has one request shape: a getter-only collection that only model binding reads is part of it.
  - A member of a query object that model binding does not read although the serializer would (`[BindNever]`, a member with another binding source) stays in the type, as before (ADR 0031).
  - Public fields (`IncludeFields`, `[JsonInclude]` on a field) are no fields of the IR, as before.
- **Risky:** a type that is sent to one endpoint and received from another, by callers that never do both, now has two names where it had one. That is the price of saying what each direction has; a type with one shape is unaffected.
