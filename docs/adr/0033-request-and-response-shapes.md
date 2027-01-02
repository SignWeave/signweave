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
  - `MayBeOmittedByServer`: the server may leave the field's key out of a payload it sends.
  - `IsRequired` keeps its meaning and is now named for what it is: the key must be present in a payload the server reads.
  - `IsExplicitlyRequired`: the backend says so itself (`required`, `[Required]`, `[JsonRequired]`), and the server refuses a payload without the key. Where `IsRequired` is true without it, nothing says otherwise and the member has no default; the server reads such a member as its default when the key is missing.
- **Per type** (`TypeDefinition.Directions`): `Sent`, `Received`, both, or `None` when no position names the type (section 6).
- **Two shapes** follow from these, and `TypeShapes` in `SignWeave.Core` derives them for every adapter:
  - the **request shape** has the fields the server reads, optional where `IsRequired` is false;
  - the **response shape** has the fields the server writes, optional where `MayBeOmittedByServer` is true (section 5).
  - A type **has two shapes** when it is used in both directions and the two differ, in a field or in a type a field refers to. *(Note: [ADR 0042](0042-json-model-gaps.md) adds a field whose numbers the server writes as strings or names: it reads a number.)*
- **The IR names no emitted type.** What an adapter makes of two shapes is its business (sections 3 and 4).
- A property the server neither reads nor writes is no field, as a `[JsonIgnore]` property was no field before.
- **Per surface** (`JsonContext.DefaultIgnoreCondition`): the ignore condition of the serializer's options, `Never`, `WhenWritingNull` or `WhenWritingDefault`. It replaces `IgnoreNullValues`, which nothing ever set.

### 2. What "the server reads" and "the server writes" mean is what the framework does

`JsonMemberPremiseTests` asks the real System.Text.Json, with the web defaults; `QueryObjectBindingTests` (ADR 0031) asks the real model binder. The extractor follows them (`JsonMemberAccess`):

| Property | Read | Written |
|---|---|---|
| public getter and public setter, `init`, `required` | yes | yes |
| getter only: a computed value, an auto-property without a setter | no | yes |
| getter only, and the constructor the serializer uses has a parameter of its name (a positional record, a class with one public constructor, `[JsonConstructor]`) | yes | yes |
| getter only, a collection or an object | no | yes |
| the same with `[JsonObjectCreationHandling(Populate)]` on the property or the type | yes | yes |
| non-public setter (`private set`, `internal set`, `protected set`) | no *(Note: System.Text.Json reads it where the constructor it uses has a parameter of its name.)* | yes |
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
- **What was received can be sent back without a cast:** a value of the response shape is assignable to the request shape of the same type. The request shape has no field the response shape lacks, and it requires no key the response shape may leave out (section 5). The one exception is the backend's own: a member it requires explicitly and leaves out when it writes (`required string? Code` under `WhenWritingNull`); there the assignment is an error, and rightly so, because the server would refuse the request. *(Note: there are more exceptions, some of them added by later decisions, such as a number the server writes as a string, [ADR 0042](0042-json-model-gaps.md). [Request and response shapes](../reference/request-and-response-shapes.md) lists them.)* Type-check tests hold this (`RequestResponseShapeTests`, `ResponseOptionalityTests`, `ShapeEchoTypeCheckTests`), for nested types, generic types and unions, and under each ignore condition.
- **`[ClientRename]` renames both shapes:** the request shape is the renamed name with `Input`.
- **`<Name>Input` is an emitted identifier like any other.** When it is the name of another emitted type, generation fails with the name-collision error (#54), which names the type and says that its request shape is what clashes. `[ClientRename]` on either type resolves it. Nothing is renamed automatically. *Changed by ADR 0042 (#293):* a number written as a string gives many more types two shapes, so a taken `<Name>Input` now gets a `_` behind it instead of failing generation.

### 4. The .NET client keeps one record per type

- **No second record.** A generated record is a positional record that the client serializes and deserializes itself, and nullability already says what a caller may leave empty. Two records per type would double every contract and make a caller convert between them by hand, where TypeScript's structural typing makes the conversion free. The .NET client has no `undefined` either: a missing key and a `null` both arrive as `null`.
- **A record used in one direction only leaves out what does not cross the wire in that direction:** a record that is only sent has no property the server never reads, and a record that is only received none the server never writes. A record used in both directions keeps every property, so a caller who builds one to send still passes a value for a property the server ignores.
- **A base record** has a record of its own, as before. Its fields cross the wire in every direction its derived records do, so it leaves out only what none of them has, and a derived record forwards exactly what its base has left.
- A field a derived record redeclares (section 2) is the base's property where the base has it. *Changed by the addendum of [ADR 0031](0031-query-objects.md) (#485):* a record has a property of its own, which hides the base's, where the base's cannot hold the member.

### 5. Response shape: a field is optional only if the server can leave it out

Without an ignore condition System.Text.Json writes every property, a `null` as `null` (`JsonMemberPremiseTests`). So this is the default, without a switch: `string? Note { get; set; }` is `note: string | null` in a response, and `note?: string | null` in a request.

- **What lets the server leave a key out:**
  - the options' `DefaultIgnoreCondition`: `WhenWritingNull` for a field that can be `null`, `WhenWritingDefault` for that and for a value type, whose default is left out (`count?: number`);
  - `[JsonIgnore(Condition = WhenWritingNull / WhenWritingDefault)]` on the property, by the same rule.
- **A condition on the property wins over the options,** also `Never`, `WhenReading` and `WhenWriting`: with any of them the options' condition does not apply to the property.
- **Nullability is unchanged.** A field left out when `null` keeps `| null`: the two flags stay orthogonal (ADR 0002), although a key that is present is then never `null`.
- **Nullability is taken from the annotation.** A reference type that is annotated as never null is never left out.
  - **Without annotations** (nullable reference types switched off) nothing says that a reference is never null, and the server leaves it out when it is: such a member may be left out under `WhenWritingNull`. How its nullability is typed is not changed by this.
  - **A member whose type is a type parameter** (`T Extra` in `Envelope<T>`) may be left out under `WhenWritingDefault`, since the model has one record for every type argument, and under `WhenWritingNull` unless the parameter is constrained to a value type.
- **The request shape never demands a key the response shape of the same type may lack,** unless the member is explicitly required (`required`, `[Required]`, `[JsonRequired]`; `FieldShape.IsExplicitlyRequired`). `record Memo(string Name, string? Text)` under `WhenWritingNull` is `text?: string | null` both ways, and one type.
  - **The premise** (`RequestKeyPremiseTests`, against a real `[ApiController]`): a request without the key is accepted and read as the null or default the server left out.

    | Member the server may leave out | Request without the key |
    |---|---|
    | nullable (`string?`, `int?`), as a property or a parameter of a positional record | accepted, read as `null` |
    | value type (`int`, `bool`, `Guid`) under `WhenWritingDefault` | accepted, read as the default |
    | reference without nullable annotations | accepted, read as `null`, not validated |
    | type parameter (`T`), whatever the type argument | accepted, read as the default of the argument |
    | the same with `required`, `[JsonRequired]` or `[Required]` | **refused** (400) |
    | with an initializer or a parameter default (`int Size = 20`) | accepted, but read as **that value**, not as the default the server left out |

  - **Where it is not accepted,** the key stays required: the explicitly required members. Such a type keeps two shapes under an ignore condition, and what was received is not assignable to what is sent.
  - **Where it is read as another value** the member was optional in a request before, so nothing changes; but a round trip through a client turns a `0` the server left out into the initializer's value. That is the backend's contract, not the client's typing.
  - A reference that is annotated as never null is refused when its key is missing (`[ApiController]` validation); the server never leaves it out, so the rule does not touch it.
  - `IsRequired` itself is unchanged; the rule is `TypeShapes.IsOptionalIn`, which every adapter that has two shapes uses.
- **Well-known types:** the members of `ProblemDetails` stay optional. ASP.NET Core declares each with `WhenWritingNull`, so they are left out under any options; `errors` is always written.
- **Detection** works like the detection of the naming policy (ADR 0009, ADR 0015): an assignment to `DefaultIgnoreCondition` in the options lambda of `AddJsonOptions`, `AddJsonProtocol` and the HTTP JSON options, also in a helper the lambda calls. Unset, it is `Never`, the framework default.
  - The options accept `WhenReading` and `WhenWriting` and do nothing with them, and refuse `Always`; all three are read as `Never`.
  - **Config override:** `serialization.rest.defaultIgnoreCondition: never | whenWritingNull | whenWritingDefault` wins over detection (ADR 0022: an unknown value is a config error). It says nothing about names, so it does not silence `SW1001`.
- **The HTTP JSON options** (ADR 0025) are compared in this too: when their ignore condition differs from the one of `AddJsonOptions`, `SW1002` names the `IResult` operations whose responses have other keys than the client's types say.
- **Hubs:** a type a hub sends follows the same rule with the REST context, as the type graph is built with it for hub payloads today (enum formats too). The condition of `AddJsonProtocol` is detected and recorded in the IR's SignalR context, and applied to nothing yet; the `serialization.signalR.*` keys are still not wired (#62). (Note: since ADR 0036 a type only hubs use follows the hubs' ignore condition, and the keys are applied.)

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
- **Hubs** take part with the same rules. The facts of a field are those of the REST serializer, which is the JSON context the type graph is built with today for hub payloads as well. (Note: since ADR 0036 a type only hubs use has the facts of the hubs' serializer.)

## Consequences

- **Easier:** a caller no longer makes up values the server ignores, and the generated types say what is on the wire in each direction.
- **Breaking** for the TypeScript family wherever a type that is sent and received has a property the server never reads, or a field a request may leave out: the parameter type becomes `…Input`. Code that passes a received value keeps compiling; code that names the parameter's type has to name the `Input` type, and an object literal must drop the properties that are gone.
- **Breaking** for readers of a response: an optional field becomes a present one (`note?: string | null` to `note: string | null`). Reading code keeps compiling. Code that builds a received type by hand, a test fixture or a mock, has to write every key; that also holds for a member the backend appends with a default, which is optional in the request shape only (#30).
- **Many types have an `Input` type under the default options:** every type that is sent and received and has a member a request may leave out and the server always writes: one with a default, an initializer or a nullable type. That is the common case for a class with settable properties, and no case at all for a positional record without defaults, which is why the sample backends' clients did not change.
- **Fewer under an ignore condition:** with `WhenWritingNull` a nullable member is optional both ways, with `WhenWritingDefault` a value type too. A twin is left for a member the server never reads or never writes, for an explicitly required member the server may leave out, and for a member with a default or an initializer that the server still always writes (`int Size = 20` under `WhenWritingNull`).
- **Breaking** beyond the shapes: the TypeScript family no longer emits an interface for a base that no position names, and a polymorphic base of which only single variants are named loses its union and the other variants.
- **Harder:** an adapter that names a type has to know the direction of the position. In the TypeScript adapter `TypeNameResolver` and `TypeRenderer` take it; a position that forgets it names the response shape.
- **Not modelled:**
  - `JsonSerializerOptions.PreferredObjectCreationHandling` and `IgnoreReadOnlyProperties` are not detected; only the attributes on a property or a type are. With `IgnoreReadOnlyProperties` a getter-only value or object is not written, a getter-only collection still is. *(Note: [ADR 0042](0042-json-model-gaps.md) reads `IgnoreReadOnlyProperties`, with `IgnoreReadOnlyFields` and `IncludeFields`. `PreferredObjectCreationHandling` is still not detected.)*
  - An ignore condition set where the detector does not look (a `JsonSerializerContext`, a contract resolver modifier, an options object built elsewhere) is not seen; the config override is for that.
  - A type used both as a JSON body and as a query object has one request shape: a getter-only collection that only model binding reads is part of it.
  - A member of a query object that model binding does not read although the serializer would (`[BindNever]`, a member with another binding source) stays in the type, as before (ADR 0031).
  - Public fields (`IncludeFields`, `[JsonInclude]` on a field) are no fields of the IR, as before. *(Note: [ADR 0042](0042-json-model-gaps.md) makes them fields of the IR, with non-public properties that have `[JsonInclude]`.)*
- **Risky:** a type that is sent to one endpoint and received from another, by callers that never do both, now has two names where it had one. That is the price of saying what each direction has; a type with one shape is unaffected.

## Addendum: the members at the end of a .NET record that a request may leave out have a default (#223)

Section 4 keeps one positional record per type, and its parameters had no defaults: a caller passed every member, also one the request shape treats as optional and a TypeScript caller leaves out.

### Positional parameters with defaults, not `init` properties

- **`init` properties** (`new NoteFilter { Size = 50 }`) would let a caller leave out any member in any order. They were not chosen:
  - every existing `new X(a, b)` stops compiling, and so does every deconstruction;
  - a member that must be given needs `required`, which is C# 11 with three polyfilled attributes on netstandard2.0 (ADR 0005, ADR 0006), and which System.Text.Json enforces when it *reads*: a response without the key would throw, where a missing key is read as `null` or the default today (section 4);
  - without `required`, nothing would tell a caller which members a request needs.
- **A default on a positional parameter** leaves the constructor's signature as it is: code that passes every argument compiles and runs as before, on every target framework.

### No parameter is moved

The parameters of a generated record keep the order they had: a base's first, then the record's own, in the order of the source. A caller who passes arguments by position, and one who deconstructs, gets the same members in the same places.

- C# wants the parameters with a default behind those without. So **only the run at the end gets a default:** everything behind the last parameter that has to be given. A member a request may leave out that stands before such a parameter stays a plain argument.
- Putting the members with a default last instead would have given every one of them a default, and was rejected: under `WhenWritingNull`, `record Plain(string Name, string? Remark, int Count)` would have become `Plain(string Name, int Count, string? Remark = null)`, and where two members that swap have one type the compiler does not notice. A member that becomes optional in the backend later would move again.
- `RecordDefaultsTests` holds the order against what the generator emitted for a fixture before this change.

### What a default has to be

A caller who leaves a member out must get what a request without the key gets: **the server's own default, whatever it is.** `RecordDefaultsPremiseTests` asks a real `[ApiController]`, for a JSON body and for a query:

| Member in the backend | Key left out | `null` sent |
|---|---|---|
| `string? Text` | `null` | `null` |
| `string? Hint = "none"` | `"none"` | `null` |
| `int? MaybeZero = 0`, `bool? MaybeFalse = false` | `0`, `false` | `null` |
| `int? Limit { get; set; } = 5` | `5` | `null` |
| `DateTime? At { get; set; } = <computed>` | the computed value | `null` |
| `string? Made`, set in the constructor | the constructor's value | `null` |
| `int Page = 1`, `Mood Mood = Mood.Loud` | `1`, `Loud` | refused (400) |
| `string Title { get; set; } = ""` | `""` | refused (400); in a query `Title=` is refused too |

A record is serialized as a whole, so "left out" needs a value that stands for it:

- **A nullable member** (a value or a reference) defaults to `null`, and **a `null` there is not sent:** the generated property has `[JsonIgnore(Condition = WhenWritingNull)]`, so the key is missing from a JSON body, and a query or a form leaves out every `null` anyway. The server applies its default, constant or computed; the client does not have to know it. Sending the `null`, as before, would give the server `null` where it has `0`, `"none"` or a constructor's value.
  - The price: a caller cannot send an explicit `null` for such a member any more. Where the server's default is `null`, nothing changes; where it is not, or where the server tells a missing key from `null`, `null` used to arrive and now the default does.
  - The attribute works on every target framework: it is System.Text.Json 5 and later, and the generated project has version 8 for netstandard2.0.
- **A value that is not nullable** cannot be absent. It defaults to **the constant of the source** (`int Page = 1`, an initializer `= 20`, an enum member) and is sent, which gives the server what it would have assumed. Without a constant in the source it has no default. The constant is the backend's at generation time: a client generated before the backend changed `Page = 1` still sends `1`.
  - `FieldShape.DefaultValue` now also holds the constant of a property's initializer; `string.Empty` is read as `""`.
  - **Not where the client would read it wrongly.** System.Text.Json fills a key that is missing in what it reads with the parameter's default. A value the server may leave out of a response (section 5) in a record the client also receives keeps a constant only if it is the type's own default: `Page = 1` would turn a `0` the server left out under `WhenWritingDefault` into a `1`. Such a member has no default, and the run starts behind it.
- **A reference that is not nullable has no default** and stays an argument: `string Title = ""`, a collection `= []`. An empty text is not "left out": in a query the client would send `Title=`, which `[ApiController]` refuses as a missing value, and `null` is refused everywhere. A list has no constant a parameter could have.
- **A record that is only received is unchanged:** nothing a request may leave out says anything about it.
- **A member of a type parameter has no default** (`T? Value` in `Box<T>`, #301), and nothing leaves it out: the caller always gives the value, and it is sent as given, `null` included. Where `T` is a value type, `T?` is `T` itself, so `= null` does not compile (CS1750). `= default` with a rule that leaves the default out was tried and rejected: System.Text.Json refuses `WhenWritingNull` on a value when it first uses the type, and `WhenWritingDefault` drops a `0` or `false` the caller gave, so a server that puts its own value into the member (a constructor that sets `7`) got `7`. A member behind it keeps its default by the rule above. `GenericMemberRoundTripTests` holds this against a hosted backend, over REST and a hub. The TypeScript client sends the same (`{"value":0}`, `{"value":null}`).
- **A derived record** has its base's parameters first, as before, and passes them on by position. A base's member has its attribute on the base, where it is at the end of the base's parameters; in a derived record whose own members follow it, it is an argument again, and its `null` is still not sent.

### Not possible with this

- A member a request may leave out that stands before one that must be given cannot be left out. For a class with settable properties the order is the declaration order of the backend.
- A text or a list with a default in the backend is always an argument.
- An explicit `null` for a nullable member at the end of a record cannot be sent.
- A member of a type parameter cannot be left out; the caller gives its value.

## Addendum (2026-11-25): what model binding requires is explicitly required too (#242)

`IsExplicitlyRequired` knew what the serializer demands (`required`, `[Required]`, `[JsonRequired]`). Model binding has its own way to demand a value, `[BindRequired]`, and it applies `[Required]` to a parameter differently than to a member. The clients took the C# default for "may be left out": `List([BindRequired] int page = 1)` was `list(page?)`, and a call without the value was answered with 400.

`RequiredValueBindingTests` asks a hosted backend what a request without the value gets, under `[ApiController]`:

| Where | Declared | Without the value |
|---|---|---|
| a parameter of an action (query, header, an optional route segment) | `[BindRequired] int page = 1`, `[BindRequired] string? q = null` | 400; an empty value is a value for `[BindRequired]` |
| | `[Required] int page = 1`, `[Required] int? page = 1`, `[Required] string q = "x"`, `[Required] string? q = null` | 400: a parameter that was not bound has no value, whatever its type and default |
| | `int page = 1`, `string q = "x"`, `[Range(1, 5)] int page = 1` | the default |
| a settable member of a query object or a form | `[BindRequired] int Page { get; set; } = 1`, `[BindRequired] string? Tag` | 400 |
| | `[Required] int? Limit`, `[Required] string? Note` | 400: the member is null |
| | `[Required] int Size = 10`, `[Required] int? Depth = 2`, `[Required] string Text = "x"` | the initializer's value: `[Required]` looks at the value the object has then |
| a record created through its constructor | `[BindRequired] int A = 1` on the parameter | 400 |
| | `[property: BindRequired] int B = 2` | the default: the binder asks the parameter, not the property (ADR 0031) |
| | `[Required] int? D = 4` on the parameter | the default |
| a class with `[BindRequired]` | a property without an attribute of its own, also an inherited one, also where the attribute is on a base class | 400 |
| | a parameter of a record's constructor (`[BindRequired] record R(int A = 1)`) | the default: the attribute on the class is on the properties |
| | a member with `[BindNever]` | never bound |
| a class with `[BindNever]` | a property without an attribute of its own | never bound; one with `[BindRequired]` is required |
| a nested object (`Outer.Inner`) with required members | no key under it | not created, and nothing is asked for |
| a JSON body | `[BindRequired] int A = 1`, `[BindNever] int B` | read like any member: the input formatter reads no model binding attribute |
| | `[Required] int? B` | 400 without the key and for `null` |

A controller without `[ApiController]` binds the same and runs the action with an invalid model state and the default.

1. **A parameter of an action with `[BindRequired]` or `[Required]` (or an attribute derived from one) is required,** whatever its C# default: `RestParameter.IsRequired`. That holds for the query, a header, the route and a form field, and on a controller without `[ApiController]` as well: the attribute says what the action needs, and an action there usually checks its model state.
2. **A member with `[BindRequired]` is explicitly required where model binding reads it:** as a member of a query object (or of an object a controller without `[ApiController]` binds), and as a field of a form. `BindingBehaviors` reads the attribute as the table has it: on the member, which for a record is the constructor's parameter; else on the class of the object that is bound or its nearest base, for properties only.
   - The type graph is walked with the serializer's rules, which know nothing of this. `QueryObjects` notes what it finds per record and field, and `TypeDirectionAnalysis` applies it to the fields: `IsRequired` and `IsExplicitlyRequired`. The IR is unchanged.
   - **In a JSON body the attribute means nothing,** and a type that is only ever a body keeps its fields as the serializer reads them.
   - **A type that is a query object in one operation and a body in another has one field for both.** The stricter statement holds: the member is required. So does a base's field that only a derived class with `[BindRequired]` requires. That costs a caller an argument and never a refused request.
3. **An explicitly required value has no null in the client where a null cannot be sent.** A query, a header, a path and a form carry no null: a client leaves the value out, and the server then refuses the request. So a parameter with `[BindRequired]` or `[Required]`, a member of a query object with `[BindRequired]` or `[Required]`, and such a field of a form are not nullable: `page: number`, `int page`, where the action has `int?`. In a JSON body `[Required] int? B` stays `number | null`: a null can be sent there, and the response shape of the same type may have one.
   - A record that is a query object and is also received has one type in .NET, and one field: the member is not nullable there either. A server that writes `null` for a member it requires in every request is not expected.
4. **A member with `[BindNever]` is not read by the server** where the record is only ever bound: `IsReadByServer` is false, so the request shape does not have it, and a record that is only sent has no such member. In a .NET record it was an argument a caller had to fill as soon as a required member followed it. A record that is also a JSON body keeps it: the serializer reads it.
5. **`[Required]` on a member is unchanged in what it requires.** It was explicitly required already (section 2), for every type and next to an initializer; the framework asks for less there, which costs a caller an argument and never a refused request. *(Since #262 not for a value type in a type that is only a query object or a form: see the next addendum.)*

- **Breaking:** such a parameter loses its `?` (TypeScript) or its default (.NET), moves in front of the optional ones and is no longer nullable; such a member is a required key that is not nullable, and in a .NET record an argument; a `[BindNever]` member of a query object is gone from its type.
- **Not covered:** a nested object that is itself required (`[Required] Inner? Inner`) keeps its `null`; `[ModelMetadataType]` is not read; `[Bind]` on a type still limits what is sent without changing the type (ADR 0031).

## Addendum (2026-11-30): a value that binding leaves at its default is optional in a query object and a form (#262)

Section 2 of the addendum above took the request shape's "may be left out" from the C# declaration, as the serializer reads it: a member of a value type that is not nullable and has no initializer was required. Model binding reads a query object and a form otherwise. `public bool Descending { get; init; }` was `Descending: boolean`, and every call had to pass it, although the server reads a missing key as `false`.

`MissingMemberBindingTests` asks a hosted backend, under `[ApiController]` and a nullable context, what a request without the key of an `int` member gets:

| The member | JSON body | Query object | Form |
|---|---|---|---|
| initializer `= 5` | 5 | 5 | 5 |
| positional parameter with a default `= 5` | 5 | 5 | 5 |
| none | 0 | 0 | 0 |
| positional parameter without a default | 0 | 0 | 0 |
| `required` | 400 | 0 (the client asks for it all the same, item 2) | 0 (the same) |
| `[Required]` | 0 | 0 | 0 |
| `[BindRequired]` | 0 | 400 | 400 |
| `[JsonRequired]` | 400 | 0 | 0 |
| `string` without an initializer (property or positional) | 400 | 400 | 400 |
| `string` with an initializer | the initializer | the initializer | the initializer |

1. **In a type that is only bound from a query or a form, a member of a value type that is not nullable is optional** (`IsRequired` and `IsExplicitlyRequired` false), unless `[BindRequired]` or the `required` modifier is on it. That holds for a property without an initializer, for a positional record's parameter without a default, for `[Required]` and for `[JsonRequired]`, and for the members of the objects in a query object, as far as `QueryObjects` reads them. A form's fields (`FormFields`) follow the same rule. `QueryObjects` notes such members per record and field (`TypeRegistry.BoundDefault`), and `TypeDirectionAnalysis` applies them, as it applies `[BindRequired]`. The IR is unchanged.
2. **`required` stays required, as a deliberate exception to following the server:** model binding gives the member its default and nothing refuses the request, so the server would accept the missing key; the client asks for the value because the backend's code says `required`, the statement that a caller gives one. Keeping it costs a caller an argument and never a refused request. The binding table of the reference says so in its row.
3. **A type that is a JSON payload anywhere is the serializer's everywhere:** a request body, a member of one, an argument of a hub method. Such a type has one request shape, and the JSON body needs the key; so its members stay as they were in every use, also as a query object, and so do the fields of a form whose DTO is such a type (`TypeRegistry.FormFieldDefaults`, resolved once every payload is known).
4. **A reference type that may not be null keeps its rule:** a `string` without an initializer is refused without its key in every source (`[ApiController]` validates it as required), so it stays required.
5. **JSON bodies are unchanged.** A missing value is its default there as well, but the rules of the body are the serializer's, and this record does not change them.
6. **An explicit `undefined`** is accepted where the client leaves it out anyway: an optional member of a record that is only a query object (`TypeShapes.BoundOnly`) is `name?: T | undefined`, and so is an optional form field. Under `exactOptionalPropertyTypes` `{ page: undefined }` was refused, although the client drops the value like a missing key. A body's optional member keeps `name?: T`; nothing here is about bodies.
7. **.NET:** the record of a query object has no constant for such a member, so it gets no default and a caller passes a value, which is what the server assumes without the key. A form field of such a member is `T? Name = null` in the operation's form record, behind the fields that have to be given, and is left out when `null`.

- **Breaking for callers, though members only become optional:** in a .NET form record such a field moves behind the mandatory fields and becomes nullable, so construction by position shifts arguments (two of one type swap silently); named arguments keep working. A type that is a query object and also a response gets two shapes in the TypeScript family (its query parameter is the `…Input` type). In TypeScript a form or query member accepts `undefined` too.
- **A form whose fields may all be left out, sent without any:** ASP.NET Core refuses a multipart body without a part (400, "Form section has invalid Content-Disposition value"), and reads an empty `application/x-www-form-urlencoded` body. The .NET client sends that when it has no part. `fetch` sends an empty `FormData` as a multipart body with its closing boundary only, which the server reads (`MissingMemberRoundTripTests`, in Node; browsers were not tested).

## Addendum (2026-12-01): the null-forgiving default is no initializer (#274)

Rule 4 of `IsRequired` makes a member with an initializer optional. `public string Name { get; init; } = default!;`, the usual way to silence the compiler for a member model binding or the serializer fills, has one, so it was optional in every request shape: `name?: string`. The initializer leaves the member `null`, though, and `[ApiController]` validates a reference that may not be null as required.

`NullForgivingBindingTests` asks a hosted backend, under `[ApiController]`, what a request without the key gets:

| The member | JSON body | Query object | Form |
|---|---|---|---|
| `string`, an object, a `List<int>`: no initializer, `= default!`, `= null!` | 400 | 400 | 400 |
| `string` with `= ""` or `= string.Empty`; an object with `= new()`; a list with `= new()` or `= []` | the initializer | the initializer | the initializer |
| a positional record's `string X = default!` | `null` | `null` | `null` |
| the same members without nullable annotations | `null` | `null` | `null` |

1. **An initializer that is `null` or `default`, behind null-forgiving operators and parentheses (`default!`, `null!`, `default(string)!`, `(null!)`), on a reference type annotated as never null, does not make the member optional.** `NullabilityAnalyzer.IsRequired` reads it from the syntax; rule 5 then holds, as without an initializer. The member is not explicitly required (`IsExplicitlyRequired` stays false), like a `string` without one.
2. **This holds for every request shape:** a JSON body, a query object and a form field refuse the missing key alike.
3. **Unchanged:** an initializer that gives a value, a value type (`int X = default!` is `0`, and #262 applies), a positional parameter's default (the framework does not validate it), and members without nullable annotations, which the client keeps required although the server accepts a missing key: that costs a caller an argument and never a refused request.

- **Breaking** for callers that left such a member out: the request was refused, now the type asks for it.

## Addendum (2026-12-01): an empty collection a query or a form has to carry is refused (#275)

A query and a form have no representation for an empty collection: the client leaves the key out, and that is all it can send for "none". `CollectionBindingTests` asks a hosted backend what binds without the key, for arrays, lists, sets and `IEnumerable<int>`:

| The collection | JSON body | Query object | Form | Parameter (`[FromQuery]`, `[FromForm]`) |
|---|---|---|---|---|
| may not be null, no initializer | 400 | 400 | 400 | `[]` |
| with `= []` | `[]` | `[]` | `[]` | — |
| may be null | `null` | `null` | `null` | `[]` |
| `[Required]`, `= []` | `[]` | `[]` | `[]` | — |
| `[Required]`, no initializer | 400 | 400 | 400 | — |
| `required` modifier, `= []` | 400 | `[]` | `[]` | — |
| `required` modifier, no initializer | 400 | 400 | 400 | — |
| `[BindRequired]`, `= []` | `[]` | 400 | 400 | — |
| without nullable annotations | `null` | `null` | `null` | — |
| the same with `[Required]` / `[BindRequired]` | 400 / `null` | 400 / 400 | 400 / 400 | — |
| a positional parameter without / with `= default!` | 400 / `null` | 400 / `null` | 400 / `null` | — |

An empty value (`Ids=`) is refused (400) everywhere; an `IEnumerable<int>` initialised with `[]` keeps the empty array in a query object and a form and drops the values a request sends.

1. **Where the server refuses no key and the client cannot express an empty collection, the client refuses an empty one before the request**, with an error that names the collection: `nonEmpty$`, which `rest-client.ts` declares only where a request needs it, throws a `RangeError` in TypeScript, the .NET client an `ArgumentException` with the parameter's name. That is how an empty path value is refused (ADR 0030), and the precedent decided between this and a type that excludes the empty collection (`[T, ...T[]]`), which no other position uses and which an array a caller computes does not satisfy without a check of its own.
   - It applies exactly where the server refuses the missing key, to a member of a query object (also a nested one) and a field of a form: `[BindRequired]` on it, or a member that is null without its key (no initializer, the null-forgiving one of #274, a positional parameter without a default) and that model validation demands (`[Required]`, or a type annotated as never null in a nullable context). It counts as null only where nothing in the type's source can have set it: no constructor of the type or a base assigns it or calls a method, its getter is the compiler's, and every base's source is at hand (a constructor that sets it was taken for null, and an empty collection the server accepted was refused). A collection parameter of the action is refused empty only with `[BindRequired]` (`RestParameter.IsRefusedWithoutKey`); otherwise it is an empty one without its key. A client that refused what the server accepts would be wrong in the worst way, so the `required` modifier, `[Required]` with an initializer and members without nullable annotations are not refused.
   - The extractor records the fact per member and field, as `RestQueryMember.IsRefusedWithoutKey` and `RestFormField.IsRefusedWithoutKey`, set for collections of values (an IR addition: what the client asks for, `IsRequired`, and what the server refuses are two facts, which the shapes of a type cannot tell apart). `NullabilityAnalyzer.IsRefusedWithoutKey` decides it.
   - The member's doc comment says so (`schema.ts`, the .NET record's `<param>`): it must not be empty, an empty collection cannot be sent in a query or a form, and the server requires the key.
2. **A form field that is such a collection is required,** as in a query object, where `FormFields` made every collection field of a form optional unless `[BindRequired]` or `[Required]` was on it. A collection field the server accepts without its key stays as it was.
3. **Where the server accepts no key** (an initializer, a nullable member, a member without nullable annotations, a parameter of the action), nothing changes: the member is optional, or required only where the type asked for it before, the parameter takes an empty collection, and an empty one is not sent.
4. **No warning:** the backend is healthy, and the refusal names what the caller has to give. A backend that wants "none" as a value gives the member an initializer or makes it nullable; the reference says so.

## Addendum (2026-12-02): a dictionary in a query or a form is sent as numbered pairs (#290)

A dictionary in a query was sent as its `String()` in TypeScript (`map=%5Bobject+Object%5D`) and as its type name in .NET, without a warning. The server bound nothing useful. `DictionaryBindingTests` asks a hosted backend how model binding reads a dictionary, for a `[FromQuery]` parameter, a member of a query object and a form, in every wire form:

| Wire form | What the action gets |
|---|---|
| numbered pairs, `map[0].Key=a&map[0].Value=1` | every key: `]`, `[`, `.`, `=`, `&`, spaces, letters beyond ASCII; the empty key makes the action fail (500) |
| keys in brackets, `map[a]=1` | most keys, but `map[a]b]=1` arrives as the key `a` with no value |
| dots, `map.a=1` | the same keys as brackets |
| no prefix, `a=1` | only for a parameter: model binding then reads *every* key of the query into it |
| `map=` | an empty dictionary. A member accepts it, also one the server refuses without its key, and one with `[BindRequired]`. A parameter with `[BindRequired]` refuses it. Next to numbered pairs it breaks them |
| nothing | a member: `null` or its initializer; 400 where it may not be null and has no initializer, or has `[BindRequired]`. A parameter: an empty dictionary, or all the other keys of the query |

What binds: `Dictionary<K, V>`, `IDictionary<K, V>`, `SortedDictionary<K, V>` and a class derived from `Dictionary<K, V>`. The keys are values: a string, a number, a `Guid`, an enum, also a framework enum such as `DayOfWeek`. The values are values or collections of values. A collection as a value binds from a repeated `Value` key; an empty one makes the server refuse the request. Objects as values bind only from keys like `map[0].Value.X`. An `IReadOnlyDictionary` is never created: as a parameter the action fails, as a member it stays `null`. Without `[ApiController]` a dictionary that names no source binds from the query in the same way.

1. **The clients send numbered pairs,** because they are the only form that carries every key a dictionary can hold. Keys and values follow the value rules of ADR 0029. A `null` value is sent empty and arrives as `null`.
2. **An empty dictionary is `map=`.** A dictionary *parameter* that is `null` is sent as `map=` too: the server never holds `null` there, and without any key it would read all the other keys into the dictionary. A member that is `null` is not sent.
3. **Refused before the request,** as in the addendum of #275:
   - an empty dictionary parameter with `[BindRequired]`, in the query and in a form. The server refuses even `map=`;
   - an entry whose value is an empty collection;
   - an empty key, on which the server fails.

   A member with `[BindRequired]` is not refused: it is sent as `Tags=`, which the server accepts. Two keys that are one key on the server (`red` and `Red` for an enum, `1` and `01` for a number) also make it fail; the client does not check for them.
4. **Left out with a warning** where the client cannot send what the server reads (`SW2007` in a query, `SW2005` in a form):
   - a dictionary whose values are objects;
   - an `IReadOnlyDictionary`;
   - a member of a query object whose type is a class derived from a dictionary, which the client's type holds as an object.

   A member left out this way is no part of the request shape of a type that is only bound, as a struct member is not (#276). Sending objects as values would be possible; that is left for a decision of its own.
5. **Nothing the client holds as an object reaches a request as its `String()` any more.** `FlatValues` in `SignWeave.Core` is the one table of what a query or a form can carry: a value, a collection of values, a dictionary of values.
   - A value is a primitive, an enum, or a type the model has no definition for, such as a framework enum. Those were sent as their text before, and still are.
   - A type the backend parses from one text itself (`TryParse`, `IParsable<T>`, a type converter) is a `string` in the client. That was already true for a single parameter (#172). Now it also holds for the element of a collection and for the key or value of a dictionary.
   - The extractor decides on the C# type. It leaves out, with `SW2007` or `SW2005`, what model binding cannot read from a text: `object`, `dynamic`, `JsonElement`, a list of objects, `KeyValuePair<,>`, a tuple, an interface, a framework class like `MailAddress`. That holds for a top-level parameter too.
   - The builders of both client families ask the same table. They throw at generation time for a record or a union of the model, so such a value cannot reach a request as `[object Object]` again. A test checks every kind of IR type reference against the table.
6. **A query parameter that a model binder of its own reads keeps what worked, and gets the warning `SW2023`.** Only the binder knows which keys and which text it reads, so the client cannot know whether its request arrives.
   - With an explicit `[FromQuery]` the client sends what it sent before: one value, or an object member by member. A binder that reads the members (`r.X`) gets them.
   - Without a source attribute the object used to be sent as its `String()`, which no binder reads. Now the parameter is a `string`, sent under its name, as a type the backend parses itself is. A binder that reads that text gets it.
7. **The IR does not change.** A dictionary was a `MapTypeRef` before. It now also stands in a query parameter, a query member and a form field, also for a derived class or a `SortedDictionary`. `RestFormField.IsRefusedWithoutKey` is set for a dictionary parameter with `[BindRequired]`, and `RestParameter.IsRefusedWithoutKey` as for a collection. For a member the flag only says that the server refuses a missing key; `Tags=` avoids that, so the client refuses no empty dictionary member.

## Addendum (2026-12-03): a framework type in a query object or a form is one text value (#302)

A type the client has no definition for (a framework enum such as `DayOfWeek`, `char`, `IPAddress`, `Version`, `Uri`, `CultureInfo`) worked as a single query parameter (#290), but not inside a query object or a form:

- a form field or a form collection of a framework enum named the type, which the client never generates (TS2305, CS0246);
- a member of a query object of any of these types was left out with `SW2007`, although it stayed in the generated type;
- a `[FromForm] IPAddress`, `CultureInfo` or `Uri?` was split into form fields of its members (`address`, `scopeId`, …), which the server does not read;
- a member of a form DTO of such a type was left out with `SW2005`.

`FrameworkValueBindingTests` asks a hosted backend under `[ApiController]` how model binding reads these types in every position: a parameter, a collection parameter, a member of a query object, a form field, an element of a form collection, and a dictionary's key and value. The query, a urlencoded form and a multipart form give the same answers.

| The type | What binds | A bad text |
|---|---|---|
| `DayOfWeek`, `HttpStatusCode` | the member name in any case, or the number, in every position | 400 (also a number outside the enum) |
| `char` | one character | 400 for `xy`; an empty value is `null` for a single parameter, 400 in a collection |
| `IPAddress`, `Version`, `Uri`, `CultureInfo` | their text, in every position | 400 |
| `TimeZoneInfo` (no converter, no `TryParse`) | nothing: a parameter fails (500), a list is empty, a member is `null`, a dictionary is 400 | — |

1. **A member of a query object and a form field decide on the C# type whether they are one value,** as a single parameter does. A type that model binding reads from one text is a value. The client sends the text the caller passes.
   - In a query object the member's type is the type of the record's field: `unknown` (TypeScript) or `object` (.NET), with `SW4002` on the record's field.
   - In a form the field has its own type: `string` for a type read from one text, `unknown` / `object` for a framework enum, with `SW4002` on the operation.
   - A `[FromForm]` parameter or a DTO member of such a type is one field, not a form of its members.
2. **A dictionary member of a query object whose keys or values are such framework types is sent,** as numbered pairs. The #290 rule that leaves out a dictionary of a type the backend parses itself now applies only where the client holds that type as a record of the model, whose text the client does not know.
3. **Unchanged:** a record of the model that the backend parses from its own text (`IParsable<T>`, a type converter) is a `string` as a single parameter, an element or a dictionary entry, and is left out with `SW2007` as a member of a query object. As a form field it is now one `string` field, as a parameter is (item 1). *(Since #315 a member of a query object is sent as its text too: see the last addendum.)*
4. **A TypeScript form whose fields are all left out** no longer leaves the `form` parameter unused, which `noUnusedParameters` refused (TS6133).
5. **The IR does not change.** `DanglingReferences` now also repairs the types of query members and form fields.
6. **A class derived from a collection** (`Tags : List<string>`, `IdSet : HashSet<int>`) made the generator crash as a query parameter ("A query or a form has no text for a value"). Where it has members of its own, it was sent as a query object of them, which the server never reads. `CollectionClassBindingTests` measured what model binding does:
   - It reads the class as the collection it derives from, in the query and in a form: repeated keys (`tags=a&tags=b`), or indexed keys for objects, as for `List<T>`. It never reads the class's own members (`Extra`, neither as `Extra=7` nor as `tags.Extra=8`).
   - A class without a public constructor without parameters fails the request. A class derived from `ReadOnlyCollection<T>` keeps its own items and ignores the keys.

   In the way #290 handles a class derived from a dictionary:
   - **A query parameter, a form field and a member of a form DTO** are a list of the elements in the client, sent as repeated keys. Their types are the client method's or the form's own, so nothing in the JSON model changes.
   - **A member of a query object** is left out with `SW2007`. The client's type of the query object is the record's, which holds the class as an object, and the client cannot write that object as repeated keys.
   - **Left out with `SW2007` or `SW2005`:** a class that model binding cannot create or fill (abstract, no constructor without parameters, read-only), and a collection of objects, as before for `List<T>`.

- **Breaking:** a `[FromForm]` parameter or DTO member of `IPAddress`, `CultureInfo`, `Uri`, `Version` or a type of your own that parses itself is now one `string` field instead of fields of its members. Query-object members of these types are now sent, so their `SW2007` entries leave a warnings baseline, and new `SW4002` entries appear for form fields. A query parameter of a class derived from a collection that has members of its own is now a list of its elements instead of an object of those members; a query-object member of such a class is left out with `SW2007`.

## Addendum (2026-12-03): the members of an object inside a query object or a form (#294)

Some members were not sent, but the type still asked the caller for them, or the type let the caller leave out what the server refuses to miss:

- a member whose type is a record of the model that parses itself (`IParsable<T>`, a type converter) was left out of a query object with `SW2007`, but stayed required in the type;
- an object inside a form DTO (`public Inner In { get; set; }`) was left out with `SW2005`, although model binding reads it from `In.X=7`. Where it may not be null and has no initializer, the server refused every request;
- an object with `= new()` was optional in the type, but the server refused the request when a member inside it was missing.

`NestedMemberBindingTests` asks a hosted backend under `[ApiController]`. The query, a urlencoded form and a multipart form give the same answers.

| What the request has | What the action gets |
|---|---|
| `In.X=7&In.Items=1&In.Items=2&In.Deep.Y=3` | the object, two levels deep; the keys in any case, a list also as `In.Items[0]=1` |
| `Node.V=1&Node.Next.V=2&Node.Next.Next.V=3` | an object that contains itself, as deep as the keys go |
| `R=1,2` for a type that parses itself | the parsed value; `R.Lo=1` is ignored, `R=bad` is 400 |

| The member | No key under it | Some keys under it |
|---|---|---|
| `Req In = new()`, where `Req` has `string Name` without an initializer | 400 | 400 without `In.Name` |
| `Mid M = new()`, where `Mid` has `Req Leaf = new()` | 400 | 400 without `M.Leaf.Name` |
| `Req? In` | `null` | 400 without `In.Name` |
| `Req? In = new()` | 400 | 400 without `In.Name` |
| `Req In { get; } = new()`, without a setter | 400 | 400 without `In.Name` |
| `Req In` without an initializer | 400 (#274) | — |
| `= new()` of a type with `[BindRequired] int B` | the object | 400 without `In.B` |
| `= new()` of a type with `[Required] int? N` | 400 | — |
| `= new() { R = "" }` of a type with `required string R` | the object | — |
| `= new()` of a type whose `Name` has `= "x"` | the object | — |
| `= new("a", 1)` of a positional record | the object | 400 without `In.Name` |

How model binding reads a form's DTO and the objects in it (same test class, a urlencoded and a multipart form alike):

| What the form has | What the action gets |
|---|---|
| `filter.min=5&year=2024` for `[FromForm] Report filter` | nothing: one key is under `filter`, so every member is read behind `filter.`, and `year` is not |
| `filter=3&year=2024` for a DTO with a value `Filter` | nothing, for the same reason (`filter[0]` and any case count too) |
| `filter.filter.min=5&filter.year=2024` | both values |
| `in.filter=3&year=2024` | both values: a name deeper down is no key under `filter` |
| a file part named `filter`, and `year=2024` | both: a file part does not count for the prefix |
| `filter.min=6&year=2025` for `[FromForm(Name = "p")]`, `[Bind(Prefix = "p")]` or `[ModelBinder(Name = "p")]` | nothing; `p.filter.min=6&p.year=2025` gives both |
| `inner.a=1` for a member `[FromForm(Name = "a")] A1` (also `[ModelBinder(Name)]`, `[BindProperty(Name)]`) | the value; `inner.A1=1` gives nothing |
| `in.d=4` for a member with `[FromQuery(Name = "d")]` | nothing: it is read from the query |
| file parts `in.file`, `in.files`, `in.files` | the files of the object |
| `in.a=Read, Write` or `in.a=3` for a `[Flags]` enum; `in.l=High` or `in.l=2` | the value; an `[EnumMember]` text is 400 |
| `in=7` for a type with `[ModelBinder(typeof(X))]` | what the binder makes of it; `in.x=7` gives nothing |
| `name=n&x=1` for `[FromForm(Name = "")] NameDto name` or `[FromForm, Bind(Prefix = "")]` | both values; `name.name=n&name.x=1` gives nothing |
| `name=n&x=1` for `[FromForm] NameDto name` | nothing: `name` is the name, so `name.name=n&name.x=1` is needed |
| `filterMode=m&x=1` for `[FromForm] ModeDto filter` | both values: `filterMode` is no key under `filter` |
| `v=3` for `[FromForm] V v` whose type has its own binder (attribute or provider) | the value; `v.v=3` is a 400 |
| `v=3` for `[FromForm] SingleV v` without any binder (one member `V`) | nothing (`V` is 0); `v.v=3` gives the value |

1. **An object inside a form is sent member by member,** with the keys of a query object behind the field's name: `in.X=7`, `in.Items=1`, `in.Deep.Y=3`. The field's type is the object's record, in both client families. Its members follow the same rules as the members of a query object, with these additions for a form:
   - A member's key is its explicit name where `[FromForm(Name = …)]`, `[ModelBinder(Name = …)]` or `[BindProperty(Name = …)]` gives one, as `[FromQuery(Name = …)]` does in a query.
   - An object that an auto-property holds without a setter (`{ get; } = new()`) is sent as well: model binding fills it in place. A property that computes an object (`=> new()`) is still no part of the form, as before.
   - Left out with `SW2005`, each with its true reason: a file (the client's record of the object has no file member, so the client cannot send it; it binds as a member of the DTO itself), a type that a model binder of its own reads (`[ModelBinder(typeof(X))]` on the type or the member; only the binder knows its keys, so the client does not guess them), and a member with `[FromQuery]` (read from the query). A binder that the application registers with a provider cannot be seen in the source; such a type is still sent member by member.
   - An object none of whose members can be sent is not reported as one entry. Each member it leaves out is reported once, with its reason.
   - **The .NET client writes an enum inside such an object by number,** as `FormValues` does for the form's own fields: one rule for the values of a form. The same goes for the members of an object that a controller without `[ApiController]` reads from a form (#230), which were written by name before. A dictionary in a form keeps writing its keys and values by name, as before (#290). MVC's default enum conversion reads names and numbers alike, also `Read, Write` for a `[Flags]` enum, so the action gets the same value either way. That does not hold for an enum with a `TypeConverter` of its own, which may read only one of the two.
   - **The IR gains `RestFormField.Members`**, the members of such a field as `RestQueryMember`s, like `RestParameter.QueryMembers`. A field without it is what it was.
2. **A form's DTO is sent behind the prefix model binding reads it under.** Model binding reads a DTO without a prefix, unless one key of the form is the parameter's name or is under it (`filter`, `filter.min`, `filter[0]`, in any case). Then it reads every member behind that name, and none without. A file part does not count. A parameter with an explicit name (`[FromForm(Name = "p")]`, `[Bind(Prefix = "p")]`, `[ModelBinder(Name = "p")]`) is always read behind that name. The client sends a DTO behind the prefix exactly where one of these holds for the keys it sends. That is the rule the query side already had for a query object. Elsewhere the keys are what they were.
   - **An empty explicit name means no prefix** (`[FromForm(Name = "")]`, `[FromForm, Bind(Prefix = "")]`). Model binding then reads the members without a prefix and never falls back to the parameter's name. The same holds for `[FromQuery(Name = "")]` on a query object. Before, the client sent such a query object as `name.Name=…`, and nothing arrived.
   - **A type with a model binder of its own gets no prefix.** That covers `[ModelBinder(typeof(X))]` on the parameter or on its type. The binder reads `v=3`, and `v.v=3` is a 400, so the client keeps what it sent before.
   - **A DTO whose only key is the parameter's name gets no prefix** (`[FromForm] Single v` with one member `V`). A binder that the application registers through a provider cannot be seen in the source. For this one shape, a prefix would turn a request that such a binder reads into a 400, so the client keeps what it sent before. Without such a binder, MVC reads the DTO behind the name (`v.v`), binds nothing from `v=3`, and the member arrives at its default. The client cannot tell the two apart, so it reports `SW2025` with both remedies that need no guess: rename the parameter or the member, or put the binder where SignWeave can see it. *Known limit:* a provider's binder for a DTO with more than one key is not detected, and that DTO is still sent behind the prefix where the rule above says so.
   - **A key only counts if it is the name or sits under it.** A member `FilterMode` of a DTO named `filter` is no key under `filter`, because the next character is neither `.` nor `[`.
   - **The IR gains `RestFormField.Key`**: the form key where it is not `Name` (`filter.year`). The field keeps its `Name`, so the form type does not change. The members in `Members` have the prefix in their keys already.
3. **An object that its initializer creates without arguments (`= new()`, `= new T()`) is required** where its type has a member that model validation demands once the object exists. "Demands" means the existing rule of #275: `[Required]`, or a reference that may not be null, that has no initializer. It also counts when such an object sits inside, at any depth, and where the member's type admits null (`Req? In = new()`): the initializer makes the object exist all the same. `[BindRequired]` inside does not count, because it applies only once a key is under the object. An initializer with arguments or an object initializer does not count either, because the object then may have its values.
   - The extractor records this as `TypeRegistry.KeyDemanded`. It makes the record's field required, also where the record is a JSON body as well: the server refuses the body in the same way, and the stricter statement holds, as for `[BindRequired]`.
   - **Not where a hub uses the record**, as an argument, a result or an event's value, directly or inside another record. SignalR does not refuse such an argument, so the field stays as it was there.
4. **A member that no operation sends is not part of the request shape** of a type that is only bound. That was the rule for a struct (#276) and a dictionary it cannot send (#290). It now holds for every member that a query object or a form object leaves out and that no other query object or form object sends: a record of the model that parses itself, a collection of objects, an object that contains itself, an object model binding cannot create, a member with a source of its own, and an object none of whose members can be sent.
   - **A member that one operation leaves out and another one sends stays.** For example, `Customer.LastOrder` stays: `[FromQuery] Customer` sends it, though `[FromQuery] Order` leaves it out as the way back from `Order.Buyer`. Likewise a member with `[FromQuery]` stays when one DTO is read from the query in one action and from a form in another. Each operation sends only what it can, and reports the rest.
5. **A record of the model that parses itself is sent as its text** (replaced by the addendum of #315 below). The server reads it from one text (`R=1,2`), so the member is a `string` in the request.
6. **An object that contains itself is sent without the member that refers back** (`node.V=4`, no `node.Next`). That member is left out with `SW2007` or `SW2005`, as before. It is not part of the type either, unless another operation sends it.

- **Breaking:** a form DTO's object member is now a field of the form, typed as its record, and sent. A required object field changes the form record's constructor in .NET. A DTO whose keys model binding reads behind the parameter's name is now sent behind it; it did not arrive before. An object with `= new()` whose type demands a key is now required, also in a record that is a JSON body as well. A record that a hub uses does not change. A member that no operation sends is gone from a type that is only bound. Warnings baselines lose the `SW2005` entries of object members that are now sent, and gain one entry per member for what inside them cannot be sent.

## Addendum (2026-12-04): a member that parses itself is sent as its text (#315)

Item 5 of the addendum above left out a member of a query object whose type is a record of the model that parses itself (`TryParse`, `IParsable<T>`, a type converter), with `SW2007`. Its advice asked for a change of the backend, although the server reads such a member well.

`NestedMemberBindingTests` asks a hosted backend under `[ApiController]`. The query, a urlencoded form and a multipart form give the same answers.

| What the request has | What the action gets |
|---|---|
| `S=1-2`, `In.S=3-4` for a record class with `IParsable<T>`; `T=ab` for a class with a type converter | the parsed values, at any depth, in a query and in a form |
| `S.From=1`, `In.S.From=3`, `T.Text=x` | nothing: the members of such a type are never read |
| `S=bad` | 400 |
| `S={"from":1,"to":2}`, the JSON the serializer writes for the record | 400 |
| `In.T=` | `null`: an empty text is no value |
| `Page=2&S=5-6` for a positional record `SpanRecord(int Page, Span? S, int Size = 10)` | the parsed value, through the constructor |
| a JSON body `{"s":{"from":1,"to":2}}` | the record, read member by member as JSON |
| `L=1-2&L=3-4` for a `List<Span>` or a `Span[]` | both values, in a query and in a form |
| `V[0].Key=a&V[0].Value=1-2` for a `Dictionary<string, Span>`, `K[0].Key=3-4&K[0].Value=b` for a `Dictionary<Span, string>` | the pairs, with the parsed keys and values |
| `G=1-2` for a member without a setter (`Span? G { get; } = …`) | nothing: model binding does not set it |
| no key for `[BindRequired] Span? B`, `[Required] Span? R` or `Span P` (not nullable, no initializer) | 400, each on its own |
| no key under `Inner In { get; set; }` (no initializer) | 400; one key under it (`In.S=1-2`) creates it |

1. **The member is a `string` that the client sends under its key,** as a single parameter of such a type is (#172). The caller passes the text that the backend's code parses. This holds for a member of a query object, of an object inside one, of an object inside a form (#294), and of an object that a controller without `[ApiController]` reads from a form or the query (#230). A struct that parses itself counts as well: it is read from one text and set as a whole, so the copy problem of #276 does not apply. A form field of such a type was a `string` already (#302).
2. **In a type that is only bound** (a query object, a form object, never a JSON payload a client sends), the member is a `string`, optional unless the server demands it (item 6). The field gets `FieldShape.IsSentAsText` (an IR addition): the request shape has it as a `string`, the response shape keeps the record's type. Where the record is never received, the field's type is the `string` as well, and the record of the parsed type is not emitted for it.
   - **TypeScript:** `S?: string | undefined` (`| null` where the member admits null). A type that is also received has two shapes: `EchoedInput` has the `string`, `Echoed` the record.
   - **.NET:** an init property `string? S { get; init; }`, not a positional parameter (item 6). A `null` is not sent.
3. **In a type that is a JSON payload as well,** the field keeps the record's type: a JSON body reads it as an object (last row of the table). The text cannot come from the object: the server refuses the JSON text, and only the backend's code knows which text it parses.
   - **TypeScript:** the type of the query or form parameter has the `string` in place of the record, by the mechanism of #293 that changes a type for one parameter only (`TypeShapes.Field`): `{ [K0 in keyof Both]: K0 extends "S" ? (… string …) : Both[K0] }`. The key stays as optional as it is in the JSON type. The method, the URL helper and the TanStack factories use that type.
   - **.NET:** the client has one record per type (section 4). Its property is the record that the JSON body needs, so it cannot hold the text. The member stays left out of the query or the form, with `SW2007` or `SW2005`. The warning says why and that the TypeScript family sends it. It gives no advice to change the backend, because the server reads the text well. A second property for the text was not added. It would be one more member of a record that is a JSON body, and the JSON body would have to leave it out.
4. **In a type that is only bound and also received** (a query object that a response returns), the .NET record has the record's type for the response, so the .NET client leaves the member out with `SW2007` as well. The TypeScript family sends it, as in item 2.
5. **A collection or a dictionary of such a type** as a member is sent as well, as the table shows: a list or an array (with a setter) as repeated keys, `string[]` in the client; a dictionary as numbered pairs, with its keys and values as text, `{ [key: string]: string }` and `IReadOnlyDictionary<string, string>`. A member without a setter is not sent, since model binding does not set it.
6. **A member that #315 makes sendable does not change the positional shape of a record that earlier versions generated.** No new required parameter, and nothing in front of an existing one:
   - In .NET such a member is an init property of a query object's record. In a form's record (`…Form`), whose fields are all parameters, it comes after the fields that were there before. An object that only such members fill (`Inner In { get; set; } = new()` with `Span? S`) is new as well, and follows the same rule. `TextMemberRoundTripTests` compiles calls written for the earlier client, by position, by name and as a deconstruction, and sends them.
   - **Exception, where the server demands the key:** `[BindRequired]`, `[Required]`, or a reference that is not nullable and has no initializer (the last rows of the table). Such a member is required, by the same rule as any other demanded member (`NullabilityAnalyzer.IsRefusedWithoutKey`): a positional parameter in .NET, a required key in TypeScript. A call written for the earlier client no longer compiles there. Every such call was answered with 400, because the member was never sent.
   - **Exception, a converter that only a base class declares** (`Label : LabelBase`, `[TypeConverter]` on `LabelBase`): earlier versions did not see the converter and sent the member as an object, by its members (`L.Text=x`), which the server ignored. The member keeps its place, its type changes to `string`: `Query(int Page, string? L = null)` where it was `Query(int Page, Label? L = null)`. A call that passed `null` or nothing still compiles; one that passed a `Label` passes its text.

- **Breaking:** a member of a query object or a form object that was left out with `SW2007` or `SW2005` is now sent, and is a `string` in the client's type: a new optional member in TypeScript, an init property in .NET (item 6). Where the server demands it, it is required, which breaks calls that the server refused anyway; a member whose converter only a base class declares changes its type to `string`. Warnings baselines lose those entries; the .NET client gains them for a record that is a JSON payload or a response as well, with the new text. In TypeScript, a query or form parameter whose record is a JSON body as well now has a `string` for such a member where it had the record (which was never sent).
