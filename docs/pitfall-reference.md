# Pitfall reference

A typed client is only worth its types if they describe what is on the wire. This page lists the places where a client for an ASP.NET backend typically gets that wrong, and says for each one what SignWeave does about it today: the decision record behind it, a test or sample that shows it, and what is still open. The tests and samples it links to are files of the source repository.

Two causes are behind most of the entries:

- **The wire format is decided by the serializer's configuration, not by the C# declaration.** A naming policy, a converter or an ignore condition in `Program.cs` changes the JSON without changing a type.
- **REST and SignalR are described by different things.** An OpenAPI document describes HTTP operations. A hub is not one, so a type that only a hub uses is in the document only if the backend adds it there, and a description of a hub says nothing about the REST surface.

SignWeave reads the C# source and the serializer configuration with Roslyn, and builds one model for both surfaces ([ADR 0003](adr/0003-csharp-source-only-input.md)).

## 1. `null` is not `undefined`

**On the wire.** `record Player(string Name, string? Nickname)` is written as `{"name":"Ann","nickname":null}`: the key is there, its value is `null`. A client type `nickname?: string` says the key may be absent. `p.nickname === undefined` is then never true, and a caller cannot pass `null` where the server accepts it.

**SignWeave.** Whether a value may be `null` and whether a key may be absent are two flags on every field and parameter ([ADR 0002](adr/0002-nullability-optionality-orthogonal.md)). `string? Nickname` is `nickname: string | null` in what a client receives. A response field is optional only where the server can leave its key out (an ignore condition), and a request field where the server reads a payload without it ([ADR 0033](adr/0033-request-and-response-shapes.md)).

- Parameters and results of hub methods keep their nullability: `string? cursor` is `cursor: string | null`, and `Task<Message?>` is `Promise<Message | null>`.
- Elements and type arguments keep theirs: `List<string?>` is `(string | null)[]`, and `Page<int?>` is `Page<number | null>`.
- Shown by: [`NullabilityAnalyzerTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Analysis/NullabilityAnalyzerTests.cs), [`TypeRefBuilderTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/TypeRefBuilderTests.cs), [`ResponseOptionalityTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.TypeScript.Tests/Emitters/ResponseOptionalityTests.cs).

## 2. Enum values are written with the converter's naming policy

**On the wire.** With `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` the member `MessageKind.Text` is written as `"text"`. A client type built from the C# member names (`"Text" | "Image"`) compiles, and `message.kind === "Text"` is false for every message. Nothing fails; the code just takes the wrong branch.

**SignWeave.** The model keeps the wire name of every enum member. It follows the precedence System.Text.Json itself uses: a converter on the property, then the converter registered in `AddJsonOptions`, then a converter on the enum type. `[JsonStringEnumMemberName]` on a member wins over the naming policy of each of them ([ADR 0009](adr/0009-enum-naming-from-programcs.md), [ADR 0023](adr/0023-enum-wire-formats.md)). The TypeScript union has the wire names, and the enums of the .NET client carry the converter and the member names that write them.

- In a URL the same enum is written differently: model binding reads the C# member name or the number, not the JSON name. The clients write that form there ([ADR 0029](adr/0029-url-values.md)).
- Shown by: [`EnumWireNamingTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/EnumWireNamingTests.cs), [`EnumWireRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/EnumWireRoundTripTests.cs), and the sample type [`EnumWire`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Ping/EnumWire.cs), which has one enum in four wire forms and is read in a browser by [`wire.spec.ts`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vanilla-ts/e2e/wire.spec.ts).
- Every built-in policy of `JsonNamingPolicy` and `null` are read ([`NamingPolicyDetectionTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Analysis/NamingPolicyDetectionTests.cs)). A policy that cannot be evaluated from the source, such as a class of your own, is reported with `SW1003`, and `serialization.rest` says what it does. A converter class of your own that derives from `JsonStringEnumConverter` is understood only in one shape, as the `[JsonConverter]` of the enum type (warning `SW4003` otherwise). Added to the JSON options, its naming policy is not read (warning `SW1003`). One that derives directly from `JsonConverter<T>` is not read, and no warning says so: the enum is typed as if the converter were not there.

## 3. An enum without a string converter is a number

**On the wire.** Without a `JsonStringEnumConverter`, System.Text.Json writes `PlayerStatus.Online` as `1`. A client type with the member names as strings does not match that.

**SignWeave.** Where no string converter applies, the enum is numeric in the model ([ADR 0015](adr/0015-json-detector-framework-defaults.md)). TypeScript gets a const object with the numbers (`PlayerStatus.Online` is `1`) and a type that is the union of them, .NET a plain `enum`. The type of a `[Flags]` enum is `number` in TypeScript, because a combination of flags is the number of no member.

- Shown by: [`EnumConverterTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/EnumConverterTests.cs), and the `asNumber` field of the sample type [`EnumWire`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Ping/EnumWire.cs).
- The TypeScript form is erasable syntax: it compiles under `erasableSyntaxOnly`, `isolatedModules` and `verbatimModuleSyntax` ([`ErasableEnumTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.TypeScript.Tests/Emitters/ErasableEnumTests.cs)).

## 4. A polymorphic type needs its discriminator

**On the wire.** `[JsonPolymorphic]` with `[JsonDerivedType(typeof(TextContent), "text")]` adds a discriminator property to the JSON: `{"$type":"text","body":"hi"}`. A client type without that property cannot tell the variants apart, and what a client sends without it is refused or read as the base type.

**SignWeave.** A polymorphic base is a union in the model, with the discriminator's property name and each variant's value. TypeScript gets a discriminated union (`({ $type: "text" } & TextContent) | …`) that narrows on the discriminator. The .NET client gets the same `[JsonPolymorphic]` and `[JsonDerivedType]` attributes. This holds for REST bodies and hub payloads alike.

- A variant that is polymorphic itself, with a discriminator property of its own or the same one, is an arm with its own fields under the outer discriminator, and a union of its own where it is the declared type. A base that is not abstract is an arm without the discriminator: the server writes such a value as it is ([ADR 0010, addendum](adr/0010-polymorphism-discriminator-uniformity.md)).
- A hierarchy System.Text.Json refuses (a listed type that does not derive from the base, a type or a discriminator listed twice, a discriminator named like a property) fails generation.
- **Hubs write a result and an event's arguments by their runtime type**, so a variant that is polymorphic itself has its own discriminator there, or none. Such a hub method or event is left out, with `SW3020`. The .NET client of SignalR 8 writes an argument with its runtime type, without the discriminator of a variant; the generated .NET hub client passes a polymorphic argument in a wrapper that writes it as its declared type, flat hierarchies included.
- Shown by: [`NestedPolymorphismPremiseTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/NestedPolymorphismPremiseTests.cs), [`PolymorphismAnalyzerTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Analysis/PolymorphismAnalyzerTests.cs), and the sample type [`PaymentMethod`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Orders/PaymentMethod.cs), which every frontend of `SampleBackend` sends when it places an order.
- `[JsonDerivedType]` alone makes a type polymorphic, with `$type`, as on the server. An integer discriminator is a number (`{ $type: 1 }`). A derived type listed without a discriminator is written with its own fields and nothing that names it, and read as the base. TypeScript has an arm for it without the discriminator, in what it receives only; .NET reads it as the base, as the server does, and warns with `SW4007`. A base may list itself, and then has its own discriminator; an abstract one has no arm for itself, because the server cannot create it. A generic base, or a base that lists a generic derived type, stays a plain record without its derived types (`SW4008`) ([ADR 0042](adr/0042-json-model-gaps.md)).
- Not modelled: an interface as the polymorphic base is no type of the clients (`unknown`, `object`, with `SW4002`).

## 5. Types that only a hub uses

**On the wire.** A type that appears only in a hub method or a hub event is sent like any other. A description of the HTTP operations, such as an OpenAPI document, does not name it unless the backend adds the type there by hand, so a client built from that description alone has no type for it.

**SignWeave.** Controllers and hubs are read into the same model. A type is generated when a generated operation, hub method or other generated type references it, whichever surface that is, and it is generated once.

- Shown by: [`HubExtractorTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/HubExtractorTests.cs), and the sample types `OrderTrackingSnapshot` and `DriverLocation` in [`samples/SampleBackend/Tracking`](https://github.com/SignWeave/signweave/tree/main/samples/SampleBackend/Tracking), which no controller uses.
- Hub payloads are typed with the hubs' own options (`AddJsonProtocol`), not those of `AddJsonOptions`. A type that controllers and hubs both use keeps the controllers' form; a hub member that reaches one the two write differently is left out with `SW3022`, which names the type and the difference ([ADR 0036](adr/0036-hub-json-options.md)). Configure both alike.

## 6. Hub methods and events are strings

**On the wire.** A SignalR client calls `connection.invoke("SubscribeToOrder", id)` and listens with `connection.on("OrderStatusChanged", handler)`. The names and the argument lists are strings and loose values. Renaming a hub method, or adding a parameter to an event, breaks the client at run time.

**SignWeave.** Each hub gets a typed client: one method per hub method, and one `on…` method per method of the hub's receiver interface (`Hub<TClient>`, `[HubReceiver]` on a plain `Hub`, or `[HubSendEvent]` per event, [ADR 0008](adr/0008-signalr-hub-tclient-required.md)). A hub method or an event that is renamed or removed is a compile error where the client's code uses it, and so is a call that lacks a new parameter without a default value. The handler of an event gets the event's arguments with their types.

- Shown by: [`HubClientEmitterTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.TypeScript.Tests/Emitters/HubClientEmitterTests.cs), [`GeneratedHubInvocationTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/GeneratedHubInvocationTests.cs), and the order page of every frontend of `SampleBackend`.
- Open: a hub method that returns a stream is left out (warning `SW3002`), and a stream parameter is untyped (`SW3003`, #80).

## 7. Generic types

**On the wire.** `Page<Order>` and `Page<Restaurant>` are the same shape with another item type. A description without generics has to describe each closed type on its own, and a client built from it has two unrelated types where the backend has one.

**SignWeave.** A generic type stays generic: `Page<T>` is one TypeScript interface and one .NET record, and an operation returns `Page<Order>`.

- Shown by: [`TypeGraphWalkerTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/TypeGraphWalkerTests.cs), and the sample type [`Page<T>`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Common/Page.cs).
- TypeScript cannot have `Page` and `Page<T>` side by side; that is a name collision, which generation reports.

## 8. `DateOnly` and `TimeOnly`

**On the wire.** System.Text.Json writes `DateOnly` as `"2026-05-01"` and `TimeOnly` as `"13:45:00"`. Both types do not exist before .NET 6, so a .NET client for `netstandard2.0` has no type for them.

**SignWeave.** In TypeScript both are `string`. The .NET client uses `DateOnly` and `TimeOnly` on `net8.0` and `net10.0`, and aliases them to `DateTime` and `TimeSpan` on `netstandard2.0` ([ADR 0005](adr/0005-dotnet-multitarget-csproj.md), [ADR 0006](adr/0006-emit-polyfills-as-source.md)).

- Shown by: [`DateOnlyTimeOnlyCompileTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/EndToEnd/DateOnlyTimeOnlyCompileTests.cs), which builds a generated client for `netstandard2.0` and `net10.0`.
- Open: on `netstandard2.0` the aliased `DateTime` is written with a time part. The README of a generated .NET client says how to change that.

## 9. Two JSON option sets in one backend

**On the wire.** A controller action that returns `IResult` (`TypedResults.Ok(…)`, `Results<…>`) writes its response with the HTTP JSON options (`ConfigureHttpJsonOptions`). Request bodies and `ActionResult<T>` responses use `AddJsonOptions`. A backend that configures only one of them answers some operations in camelCase with string enums and others not.

**SignWeave.** The client is typed with `AddJsonOptions`. The two option sets are compared, and when they lead to other property names, another enum format, another ignore condition, other members on the wire (`IncludeFields`, `IgnoreReadOnlyFields`, `IgnoreReadOnlyProperties`) or numbers written otherwise (`NumberHandling`), generation reports warning `SW1002` with the operations it affects ([ADR 0025](adr/0025-http-json-options-check.md), [ADR 0042](adr/0042-json-model-gaps.md)).

- Shown by: [`HttpJsonOptionsTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/HttpJsonOptionsTests.cs). The sample backend configures both from one helper ([`Program.cs`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Program.cs)).

## 10. Responses that are not in the return type

**On the wire.** `Task<Order> Get(Guid id)` under `[Authorize]` answers 401 without the action running. A reverse proxy in front of the backend answers 404 with a plain-text page. A middleware turns an exception into a 500 with the application's error type. None of this is in the action's signature, and a client that expects JSON of type `Order` fails while parsing.

**SignWeave.** An operation's result has a response arm per status it can be shown to answer with, and a catch-all arm for the rest:

- the statuses of `Results<…>` and of `[ProducesResponseType]` ([ADR 0013](adr/0013-multistatus-rest-responses.md), [ADR 0019](adr/0019-response-annotations.md));
- the statuses an API convention declares (`[ApiConventionType]`, `[ApiConventionMethod]`), where ASP.NET Core applies it ([ADR 0019](adr/0019-response-annotations.md), addendum #307);
- 401 and 403 from authorization metadata ([ADR 0018](adr/0018-authorization-derived-response-arms.md));
- statuses and bodies the backend declares once for the whole API ([ADR 0032](adr/0032-app-wide-responses.md));
- the body of an error arm is read only if it is JSON, so a proxy's answer keeps its status and has no body ([ADR 0027](adr/0027-lenient-error-bodies.md)).

Shown by: [`AuthDerivedArmsTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/AuthDerivedArmsTests.cs), [`ErrorBodiesRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/ErrorBodiesRoundTripTests.cs), and [`AppWideResponsesRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/AppWideResponsesRoundTripTests.cs), which read the 401 and 403 of a hosted backend in their arms. The [`auth-vue`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/auth-vue/src/main.ts) sample handles the 401 arms in an application with one client: its login page shows the 401 arm of a wrong password, and the client's `onUnauthorized` ends the session on the 401 of a protected call. [`authorized-call.spec.ts`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/auth-vue/e2e/authorized-call.spec.ts) runs it in a browser: signed in, the generated client's request carries the token and is answered with 200; a wrong password stays on the login page with its message; with a token the backend refuses the session ends and the page goes to the login.

Open: what an action answers is read from its signature and its annotations, not from its code. An untyped `IActionResult` without an annotation is warning `SW2006`; the client hands out its success body as it arrives, untyped and read by its content type (JSON, text or a file), not as a type. A declared `object` (`ActionResult<object>`) is read as JSON only: a text or a file it answers with is an error. Streams (server-sent events) cannot be read by the clients: an action whose signature or attributes show a stream gets warning `SW2019` and its URL only (a member with `url` in TypeScript, an `…Url` method in .NET), and one that only its code makes a stream is generated with no warning. A body that never ends still never returns where the client reads one: a text on an untyped arm, an undetected stream on a typed arm, and in .NET any response of an operation that is not sent with `ResponseHeadersRead` ([Streams](reference/responses.md#streams)). The automatic 400 of `[ApiController]` model validation is an arm of every operation whose request is validated ([ADR 0035](adr/0035-model-validation-arm.md)).

## 11. Values in a URL are not JSON

**On the wire.** Model binding reads a path or query value by other rules than the JSON serializer: an enum by its C# member name, a number and a date in the invariant culture, a `[FromQuery]` object member by member under the property names. A client that writes the JSON form into the URL (`?shipping=next_day` for a snake_case enum, `?filter={…}`) sends values the server does not read.

**SignWeave.** A value is written into a URL the way model binding reads it ([ADR 0029](adr/0029-url-values.md)), a query object is sent member by member under the keys model binding uses ([ADR 0031](adr/0031-query-objects.md)), and a path value that could never reach its route, such as `..`, is refused before the request ([ADR 0030](adr/0030-refused-path-values.md)).

- Shown by: [`UrlValueRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/UrlValueRoundTripTests.cs) and [`QueryObjectRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/QueryObjectRoundTripTests.cs), which send generated requests to a real model binder.
- A `byte[]` is one Base64 text in JSON and in a URL alike, and that text is what a TypeScript caller holds: [`BytesPremiseTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/BytesPremiseTests.cs) asks the serializer and the model binder, and `BytesRoundTripTests` of both generators' tests send generated requests to them. No bytes have the empty text, which model binding reads as no value in a URL and a form; that is a limit of the wire format, documented, not something a client can change (#237).

## 12. What a client sends is not what it receives

**On the wire.** The serializer writes a computed property (`public string Display => …`) and never reads it. A client type with one shape for both directions makes the caller invent a value for it.

**SignWeave.** A type has a request shape and a response shape ([ADR 0033](adr/0033-request-and-response-shapes.md)). Where they differ and the type is used in both directions, the TypeScript family generates `Customer` (received) and `CustomerInput` (sent). The .NET client has one record per type.

- Shown by: [`TypeDirectionTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Roslyn.Tests/Extraction/TypeDirectionTests.cs), [`RequestResponseShapeTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.TypeScript.Tests/Emitters/RequestResponseShapeTests.cs) and [`ShapeConsistencyTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/ShapeConsistencyTests.cs).
- The members at the end of a .NET record that a request may leave out can be left out, and the server then applies its own default ([`RecordDefaultsRoundTripTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Generators.DotNet.Tests/Integration/RecordDefaultsRoundTripTests.cs)). A member before one that must be given stays an argument.

## 13. A backend that does not load is not a backend without types

**On the wire.** Nothing differs: the server is built from a restored, compiling project. A generator that reads the source sees what the workspace loaded, and an unrestored checkout, a partial checkout or a compiler error loads with gaps that look like an empty or smaller API: a DTO without the members of a base type two project references away, a member typed `unknown`, a client without operations.

**SignWeave.** A backend that has no sources, does not compile, cannot be opened, or is not restored and needs a type from the restore fails the run with an error (`SW9001`, `SW9003` to `SW9006`, `SW9011`) that says what to do, and nothing is written; `--check` and the MSBuild task fail the same way. A generator SignWeave cannot load and a referenced F# or Visual Basic project are warnings (`SW9008`, `SW9009`), never a reason to reject a backend that builds. A backend that loads cleanly and has nothing to generate gets warning `SW9007` ([When a backend cannot be read](diagnostics.md#when-a-backend-cannot-be-read)).

- Shown by: [`UnreadableBackendTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Cli.Tests/EndToEnd/UnreadableBackendTests.cs), against real project folders: not restored, sources deleted, a referenced project deleted, syntax errors, a pinned SDK that is not installed; and healthy backends with compiler warnings, `TreatWarningsAsErrors` and source generators, which generate. [`ModelTypeTrustTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Cli.Tests/EndToEnd/ModelTypeTrustTests.cs) checks the types the client reads (a member's type, an interface, a type argument, an enum's converter named in an attribute) and leaves a library's internal code alone; [`GeneratorBackendTests`](https://github.com/SignWeave/signweave/blob/main/tests/SignWeave.Cli.Tests/EndToEnd/GeneratorBackendTests.cs) shows that a Razor backend and one with a generator SignWeave cannot load generate, with warning `SW9008`.
