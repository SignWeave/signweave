# ADR 0036: Hub payloads follow the hubs' JSON options

Date: 2026-11-25
Status: Accepted

Amends ADR 0009, ADR 0015, ADR 0023 (decision 6) and ADR 0033 (sections 5 and 6, on hubs).

## Context

A hub serializes its payloads with the JSON hub protocol, whose options (`AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions…)`) are independent of the controllers' (`AddControllers().AddJsonOptions(…)`). The detector read both since ADR 0009, and the IR had a context per surface (`SerializationContext.Rest`, `.SignalR`), but nothing read the second one (#62):

- every type was built and named with the REST context, hub payloads included: their property names, their enum formats, which of their keys a response may leave out;
- `serialization.signalR.*` in `signweave.yaml` was validated and applied to nothing;
- the .NET façade built its hub connections without `AddJsonProtocol`, with the SignalR client's defaults;
- a backend without controllers has no REST registration, so its hub payloads were typed with the names as written (PascalCase), while the hub writes camelCase.

`SignalRJsonPremiseTests` asks a hosted hub and a controller of the same backend, with a connection of the test's own whose arguments and results are raw JSON:

| | Controllers (`AddControllers()`) | Hubs (`AddSignalR()`) |
|---|---|---|
| property names written | camelCase | camelCase |
| property names read | without regard to case | without regard to case |
| enums | numbers; a name is refused (400) | numbers; a name is refused (an invocation error) |
| ignore condition | none: a `null` is written as `null` | the same |
| a number in a string (`"5"`) | read (the web defaults' `AllowReadingFromString`) | refused (an invocation error) |
| `byte[]`, `DateTime`, dictionary keys | Base64, ISO 8601, the keys as they are | the same |
| a missing key | read as the default | the same |
| a backend with hubs and no controllers | | the same as above |
| `AddJsonOptions(snake_case, string enums, WhenWritingNull)` | changes all of it | changes nothing |
| `AddJsonProtocol(snake_case, string enums, WhenWritingNull)` | changes nothing | changes all of it |

So the defaults agree in everything a client's types say; the one difference, numbers in strings, is about what a server reads that no client sends. Two option sets that are configured differently do differ, and one type can be used by both: a DTO that an action returns and a hub event sends.

## Decision

### 1. A type has the surfaces that use it

`TypeDefinition.Surfaces` (IR addition, flags `Rest` and `Hubs`) says which serializers write and read the type: those of the positions that reach it, through fields, bases, variants and type arguments, after the types nothing emitted references are gone (#176). A REST position is a request or response body, a parameter or a form member of an operation, or a global arm's body; a hub position is a parameter or the result of a hub method or of a receiver event.

`SerializationContext.Of(type)` is the context of a type: `SignalR` for a type only hubs use, else `Rest`.

### 2. A type only hubs use is built with the hubs' context

Its facts are the hubs': the enum format of an enum (`EnumType.WireFormat` and the members' wire names, with the converters of `AddJsonProtocol`, `JsonStringEnumConverter<T>` included), and whether the server may leave a field's key out (`FieldShape.MayBeOmittedByServer`, from the hubs' ignore condition). The extractor builds such a type again with that context where the two contexts would build it otherwise, and what was reported about it (`SW4006`, for one) is what the hubs' context gives. An adapter names its fields with `Of(type).PropertyNaming`.

A type only controllers use is unchanged. So is every type when the backend has no hub, byte for byte.

### 3. A type both use is one type, in the controllers' form; a hub member it would be wrong for is left out

Where the two contexts write a type both use alike, it is one type, with the REST context's facts, which are then the hubs' as well. Where they do not, one type cannot describe both:

- **The TypeScript family** types the JSON itself: a field's name is its wire name, an enum is its values on the wire, an optional key is `?`. A difference in a wire name, in an enum's format or names, or in a key that one of the two may leave out makes the type two different types.
- **The .NET client** has C# names and a serializer of its own per connection: the REST client's options follow the controllers' (as before), and each hub connection now gets the hubs' options (section 4). A difference in names or in what may be left out is taken care of by those options. An enum's names are not: its generated attributes (a type-level converter, `[JsonStringEnumMemberName]`) say one format for every connection.

**Such a type keeps its REST form, and every hub member that reaches it is left out, with `SW3022`** (the pattern of `SW3002`, `SW3020` and `SW3021`): generation succeeds, the REST client is what it was, and no hub member is emitted whose typing would be wrong on the wire.

- **"Reaches"** is what the type graph connects: the types of a hub method's parameters and result, and of a receiver event's parameters, and from them the types of their fields, their bases, the variants of a polymorphic base, type arguments and elements. A hub member that names `Circle` reaches its base `Figure` and so every variant of `Figure`: a little more than the wire needs, never less.
- **What differs** is the target's: in the TypeScript family a wire name, an enum's format or names, or a key one of the two may leave out; in .NET only an enum's format or names, because each connection's own options make the rest right. *(Since [ADR 0042](0042-json-model-gaps.md) two more differences count: the format of numbers, in the TypeScript family, and which members are on the wire (`IncludeFields`, `IgnoreReadOnlyFields`, `IgnoreReadOnlyProperties`), in every target, .NET included.)*
- **One warning per left-out member** names the member, the types it reaches and what differs, and the fix: configure the hub protocol like MVC, in the classic case of a string enum for MVC only `AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))`, after which everything is generated. `serialization.signalR.*` is for options SignWeave reads wrongly, not for making a real difference go away; an override that describes the hubs otherwise than they are makes the client wrong on the wire, and SignWeave cannot see that.
- **Where one of the two contexts is a guess,** because its registration was not found and nothing pins it (warning `SW1001`), a difference is no fact, and nothing is left out: a type both use keeps the REST context's form, as before.

A first version of this record refused the combination: generation failed. That stopped the classic backend, `AddControllers().AddJsonOptions(o => …Converters.Add(new JsonStringEnumConverter()))` with a plain `AddSignalR()` and an enum a controller and a hub share, which got a working REST client before. Leaving out what would be wrong keeps what is right.

#### A second type: considered, deferred

The alternative was a second emitted type for the hubs' form, in the spirit of the `Input` type of ADR 0033 (`OrderStatus` and, say, `OrderStatusHub`), with every type it references twinned along, and the two twins of ADR 0033 twinned again (`OrderStatusHubInput`). It is deferred:

- **The common case does not need it.** The defaults of the two agree in everything a type says (the table above), and a backend that configures one usually configures both from one helper, as the samples and the documentation's backend do.
- **The cases that differ are, almost always, an oversight** with a bug behind it: a `JsonStringEnumConverter` added to `AddJsonOptions` and not to `AddJsonProtocol` makes one enum a string in a response and a number in an event. A client that hid this with two types would make an inconsistency of the backend a supported feature (the same reasoning as ADR 0025 for the HTTP JSON options), and every caller who passes a value from a response to a hub method would have to convert it by hand.
- **It would double names and code** for every type a hub and a controller share, with a name scheme that can collide, for no backend that needs it.

If a backend that needs both forms of one type turns up, a second type can be added later for the members left out today, without breaking anything that compiles.

### 4. The .NET façade's hub connections get the hubs' options

The façade's hub builder calls `AddJsonProtocol` with what differs from the SignalR client's defaults (camelCase, no enum converter): the hubs' naming policy, and a `JsonStringEnumConverter` with the hubs' enum naming. A hub's `Configure` in the options runs afterwards and can change them further; there is no extra hook. `[JsonStringEnumMemberName]` is generated for the members whose name the options of one of the connections that write the enum would write otherwise. A renamed member (`[ClientRename]`) of a type only hubs use says its wire name with the hubs' policy.

`SW4004` for a renamed member of a hub payload (ADR 0004, addendum) stays for a type both use, where the two policies give the member two names that one `[JsonPropertyName]` cannot say.

### 5. `serialization.signalR.*` works as `serialization.rest.*` does

`propertyNaming`, `enumNaming` (which makes every enum a string) and `defaultIgnoreCondition`, with the precedence config > detection > default, for the hubs' options. A naming key ends `SW1001` for SignalR. What cannot be read in `AddJsonProtocol` is reported as it is for REST: `SW1003` with the `serialization.signalR` key, `SW1004`. These warnings, and `SW1001` for SignalR, are reported only for a backend with hubs.

`AddSignalR()` without `AddJsonProtocol` is the framework's defaults, which are known: no warning, camelCase. Without `AddSignalR` where SignWeave reads, the call is elsewhere (a helper, another project), since a hub cannot run without it: the JSON hub protocol's defaults are assumed (camelCase, enums as numbers), and `SW1001` reports the guess. Nothing is left out on a guess.

## Consequences

- **Hub payloads match the wire** for every option the detector reads, in each client family, including a backend with hubs only (camelCase, where PascalCase was generated).
- **Breaking for the TypeScript family** where a type only hubs use was typed with REST settings that differ from the hubs': its field names, enum type and optional keys change to what the hub writes.
- **Breaking for a backend whose two option sets differ for a shared type:** the hub members that reach such a type are no longer in the hub clients (`SW3022`), until the options agree or the hubs get types of their own. Their payloads were typed wrongly before.
- **The .NET façade's hub connection changes** wherever the hubs' options are not the defaults: it gets `AddJsonProtocol`. For the sample backends, whose hubs have a `JsonStringEnumConverter` with camelCase, the connection now has that converter too. It read the server's `"preparing"` before only because the framework's converter reads names without regard to case, and it would have sent `"Preparing"`.
- **The model snapshot** has `Surfaces` on every type.
- **Not modelled:** a per-hub serializer (`AddHubOptions<T>` has no JSON options); the MessagePack protocol; options the detector does not see (a helper outside the projects it reads), which the config keys are for.
