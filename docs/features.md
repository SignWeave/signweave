[Documentation](README.md) › Feature overview

# Feature overview

What SignWeave 1.0.0-beta.2 does, per target. The tables are derived from the code, its tests and the open issues, and they name what is missing.

- **Yes:** supported and covered by tests.
- **Partial:** works, with the gap the note names. A number such as #171 is the open issue for it in the SignWeave repository.
- **No:** not supported yet; the issue is where it is planned.
- **n/a:** does not apply to the target.

Vue and React build on the TypeScript client: they generate the same `schema.ts`, `rest-client.ts` and `hub-client.ts` and add composables or hooks. Where the three columns agree, that is why.

## REST

| Feature | TypeScript | Vue | React | .NET | Notes |
|---|---|---|---|---|---|
| A typed client per controller | Yes | Yes | Yes | Yes | Controllers with attribute routing. `create<Controller>Client(adapter)`, or `client.rest.<controller>` of the entry point; in .NET `client.Rest.<Controller>`. |
| One entry point for the whole backend | Yes | Yes | Yes | Yes | TypeScript: `create<Backend>Client(options)` in `client.ts`, with one adapter and one token for every REST client and one shared connection per hub. Vue: a plugin (`app.use`) or `provide<Backend>Client`, and `use<Backend>Client()`; React: `<Backend>ClientProvider` and `use<Backend>Client()`; the composables and hooks take the provided client when called without an adapter or a URL (#88, [ADR 0037](adr/0037-typescript-client-entry-point.md)). .NET: the façade `<Backend>Client`. |
| A wrapper per controller for the framework | n/a | Yes | Yes | n/a | `use<Controller>Client`. Can be switched off with `restWrappers: false`. |
| Actions and routes of a base controller | Yes | Yes | Yes | Yes | Also from a generic base class. An override has the attributes of the action it overrides. [Details](reference/routes-and-url-values.md#what-a-controller-inherits). |
| A controller of a project the backend references | Yes | Yes | Yes | Yes | Its public controllers, which ASP.NET Core serves as a default application part, with their types and the usual filters. One of a package or a DLL is reported (`SW2032`); `ConfigureApplicationPartManager` is not read (`SW2033`) (#259). [Details](reference/routes-and-url-values.md#which-controllers). |
| `[Route]` on an action, `[AcceptVerbs]`, several routes for one action | Yes | Yes | Yes | Yes | One client method per action, for its first route; the others are named by `SW2014`. An action without an HTTP method attribute is left out (`SW2015`). [Details](reference/routes-and-url-values.md#an-actions-route). |
| Overloaded actions | Yes | Yes | Yes | Yes | A method per overload a client can reach, named by what distinguishes its route (`get`, `getById`). Actions with the same HTTP method and route: one at most (`SW2010`, `SW2017`, `SW2018`). [Details](reference/routes-and-url-values.md#overloaded-actions). |
| Services injected into an action | Yes | Yes | Yes | Yes | Left out of the client method: `[FromServices]`, the framework's own types, an interface or abstract class without a source attribute, and under `[ApiController]` a concrete class that the startup code registers (`AddScoped<T>()`, `AddDbContext<T>()`, `AddHttpClient<T>()`, …; a registration in a method nobody calls does not count). A registration that is not in the source (a package's own method) is not seen; a parameter that looks like a service without one stays a parameter, with `SW2052`. [Details](reference/routes-and-url-values.md#what-is-a-parameter-of-the-client-method). |
| Queries and mutations | Partial | Partial | Partial | n/a | Every operation is classified in the model: `GET`, `HEAD` and `OPTIONS` are queries, other methods mutations, and so is a safe method's action that answers only with a redirect, a challenge, a sign-in or a sign-out (`SW2028`, [Details](reference/responses.md#navigation-results)); `[ClientQuery]`, `[ClientMutation]` or `operations` in `signweave.yaml` say otherwise; `inspect --explain` says why. Vue and React use it for the TanStack Query building blocks (`tanstackQuery: true`, next row). The TypeScript and .NET clients call every operation the same way ([ADR 0039](adr/0039-queries-and-mutations.md), [Details](reference/configuration.md#queries-and-mutations-operations)). |
| TanStack Query building blocks | n/a | Yes | Yes | n/a | With `tanstackQuery: true`: `queries.ts` with a cache key, the query options and the mutation options for each REST operation, from `use<Backend>Queries()`. `data` is the body that `ok()` returns, `error` is typed `ApiError`, and the abort signal is passed on. Files and streams get no query (`SW2036` where one is made a query against its HTTP method). Mutations invalidate nothing by themselves. Needs `@tanstack/vue-query` or `@tanstack/react-query` 5.100.11 or later ([Guide](guides/tanstack-query.md), [ADR 0041](adr/0041-tanstack-query-building-blocks.md)). |
| Minimal APIs (`MapGet`, …) | No | No | No | No | Not read. A backend that has some gets warning `SW2021`, once, with their number and the first routes. |
| Route tokens | Yes | Yes | Yes | Yes | `[controller]`, `[action]` and `[area]`, also with `routeOptions.lowercaseUrls`. A token of a route value attribute of your own is not read; its action is left out (`SW2011`). [Details](reference/routes-and-url-values.md#route-tokens). |
| Path parameters: constraints, optional and default-valued placeholders, catch-all placeholders | Yes | Yes | Yes | Yes | Values are percent-encoded, and a value that can never reach its route is refused. A parameter the route cannot do without is required, and an optional placeholder behind a dot is left out with its dot. A placeholder the route needs and nothing fills is sent as written (`SW2012`). |
| Query parameters, with explicit binder names | Yes | Yes | Yes | Yes | |
| Query objects (`[FromQuery]` on an object) | Yes | Yes | Yes | Yes | Members a flat query cannot carry are left out with `SW2007`. |
| Dictionaries in a query or a form | Yes | Yes | Yes | Yes | Sent as numbered pairs (`map[0].Key=…&map[0].Value=…`), which carry every key. Keys and values have to be values; a dictionary of objects and an `IReadOnlyDictionary` are left out with `SW2007` or `SW2005`. [Details](reference/routes-and-url-values.md#dictionaries-in-a-query-or-a-form). |
| Header parameters (`[FromHeader]`) | Yes | Yes | Yes | Yes | A parameter of the client method, sent as that header: a value, or a collection as one comma-separated line. What no header carries is refused before the request. Left out with `SW2050`: an object under `[FromHeader]`, a header the client's HTTP stack sets itself (`Content-Type`, `Content-Length`, …) and a name that is no header name; a member with `[FromHeader]` inside a query object is left out with `SW2007`. A header a browser sets itself (`Cookie`, `Origin`) is optional in the TypeScript family (`SW2051`). [Details](reference/routes-and-url-values.md#header-parameters-fromheader). |
| Enums, dates and numbers in a URL, as model binding reads them | Yes | Yes | Yes | Yes | |
| JSON request bodies | Yes | Yes | Yes | Yes | With `[FromBody]`, and inferred as `[ApiController]` infers it: a complex type, on every HTTP method. [Details](reference/routes-and-url-values.md#where-a-parameter-is-read-from). |
| A request body on `GET` or `HEAD` | No | No | No | Partial | `fetch` cannot send one, so the operation is left out of the TypeScript family (`SW2013`). .NET sends it; not on .NET Framework. |
| Parameters of a type the backend parses itself (`TryParse`, `IParsable<T>`, a type converter) | Yes | Yes | Yes | Yes | A `string` in the client: the text the type parses. |
| Controllers without `[ApiController]` | Yes | Yes | Yes | Yes | With attribute routes. A parameter without a source attribute is sent where the framework binds it: an object as form fields on `POST`, `PUT` and `PATCH` and as a query object elsewhere, never as a JSON body. A collection of objects, a dictionary of objects or `object` there is left out with `SW2030`. [Details](reference/routes-and-url-values.md#where-a-parameter-is-read-from). |
| Conventional routes (`MapControllerRoute`) | No | No | No | No | Not read. An action that only a conventional route reaches is left out, with `SW2031` when it has an HTTP method attribute. |
| `byte[]` as a path or query parameter, a query member or a form field | Yes | Yes | Yes | Yes | One Base64 value, which is what model binding reads. TypeScript takes the Base64 text, .NET a `byte[]`. A Base64 text with a `/` cannot be a path value. No bytes are no value there, a limit of the wire format (#237, [Routes and URL values](reference/routes-and-url-values.md)). |
| Response arms from `Results<…>`, `ActionResult<T>` and `TypedResults` | Yes | Yes | Yes | Yes | A status-discriminated result: every method returns one ([the rule](reference/responses.md#what-a-rest-method-returns)). TypeScript: `ok()` and `expectStatus()` of the runtime take it apart. .NET: `EnsureSuccess()` gives the success value or throws an `ApiException`, an `HttpRequestException` with the status, the headers and the body. |
| Response arms from `[ProducesResponseType]` | Partial | Partial | Partial | Partial | `[Produces(typeof(T))]` and `[Produces<T>]` are read as the type of the 200 response. A concrete MVC result class (`NoContentResult`, `OkObjectResult`) gives its status; a value it carries needs an annotation to be typed. API conventions (`[ApiConventionType]`, `[ApiConventionMethod]`) are read, with ASP.NET Core's rules for when they apply. A result type that is none of the framework's `HttpResults` types and says its response through `IEndpointMetadataProvider` adds the arm of the annotation it equals, also in a nested `Results<…>`, where its `PopulateMetadata` adds a `ProducesResponseTypeMetadata` with a constant status ([A result type of your own](reference/responses.md#a-result-type-of-your-own)); any other form gets `SW2027`. `[ProducesDefaultResponseType]` is not read. |
| The automatic 400 of `[ApiController]` model validation | Yes | Yes | Yes | Yes | A 400 arm with `ValidationProblemDetails` for an operation with a body, a form, a query object, a required text or a validation attribute; with `responses.invalidModelState: all` also for one that only converts values. Next to another 400 body the arm has either type: a union in TypeScript, `JsonElement` in .NET. Not derived when the backend replaces the response with a factory of its own (`SW2009`). Its `errors` (and those of `HttpValidationProblemDetails`, its base) are optional where status code pages write ProblemDetails and an action answers an empty 400 next to it, or where an action returns `BadRequest()` or `Problem(statusCode: 400)` of MVC from an `IActionResult` or `ActionResult<T>`, in any backend. |
| Controller properties bound from the request (`[FromQuery] public string Tenant { get; set; }`) | No | No | No | No | Not modelled: no method has a parameter for one, and no arm stands for the 400 a required one causes. Warning `SW2022` names each property. |
| Global arms (an error body declared for the whole API) | Yes | Yes | Yes | Yes | From MVC's global filters, or `responses.global`. |
| `ProblemDetails` written by status code pages | Yes | Yes | Yes | Yes | |
| The catch-all arm, with the body as text and as JSON | Yes | Yes | Yes | Yes | |
| A body nobody declares (`IActionResult`, `OkObjectResult`, `SW2006`) | Partial | Partial | Partial | Partial | Handed out untyped (`unknown`, `object?`), read by its content type: parsed JSON, text, or a file response. Not typed. Where nothing says the status either, every client takes any 2xx as the success. |
| The URL of an operation, without sending it | Yes | Yes | Yes | Yes | TypeScript: `client.rest.orders.get.url(id)`. .NET: `client.Rest.Orders.GetUrl(id)`, a `Uri`. The URL a call would request, with the base address, and the same encoding and checks as a call. For download links, an `EventSource`, an image `src`. |
| Streams (server-sent events, `text/event-stream`) | No | No | No | No | The clients cannot read them. An action whose signature or attributes show a stream (`ServerSentEventsResult<T>`, `[Produces("text/event-stream")]`) gets `SW2019`. It has its URL only: a member with `url` in TypeScript, Vue and React, an `…Url` method in .NET. An action that only its code makes a stream is generated and gets no warning; its methods do not read an event stream where they have a choice. .NET: after the response is disposed, the handler drains such an undetected stream for up to its drain timeout (2 s by default) before it frees the connection, so calling one through the client in a loop is slow. `IAsyncEnumerable<T>` is a JSON array, read as a list. |
| Bodies the client does not read | Yes | Yes | Yes | Yes | Let go of: TypeScript cancels the body of an arm without one, .NET disposes every response it does not hand out. |
| Error bodies that are not JSON (a proxy's answer) | Yes | Yes | Yes | Yes | The arm keeps its status and has no body. |
| An action that answers a `string`, as text or as JSON | Partial | Partial | Partial | Partial | Read by the response's content type: `text/plain` as it is, in the charset it names, JSON parsed; also in an error arm. A backend without the no-content formatter writes a null string like an empty one. |
| A response that may be null (`ActionResult<Item?>`, `Ok<Item?>`, `int?`) | Yes | Yes | Yes | Yes | `Item \| null`, `Item?`: a 204, an empty 200 and the JSON `null` are `null`. Not for a type named only in an annotation. A body that is not nullable and missing is an error that says what arrived. |
| Aborting a call | Yes | Yes | Yes | Yes | `options.signal`; in .NET a `CancellationToken`. |
| An HTTP layer that is ready to use | Yes | Yes | Yes | Yes | TypeScript family: `createHttpAdapter` on `fetch`, replaceable by an adapter of your own. .NET: the façade creates its `HttpClient` itself, on a handler of yours if you give it one (`HttpMessageHandler`, also for the hubs' HTTP, and from `IHttpClientFactory`), or sends with an `HttpClient` of yours (#89). |
| Rate-limiter rejections (429, 503) as arms | No | No | No | No | They arrive in the catch-all arm (#120). |

## SignalR

| Feature | TypeScript | Vue | React | .NET | Notes |
|---|---|---|---|---|---|
| Typed hub methods | Yes | Yes | Yes | Yes | The methods SignalR lets a client invoke: the public instance methods of the hub and of its base classes. |
| A hub of a project the backend references | Yes | Yes | Yes | Yes | When the backend maps it with `MapHub<T>`, with its receiver interface, its `[HubSendEvent]`s and its payload types. A mapped hub of a package or a DLL, whose source is not there, is reported (`SW3010`) (#254). |
| Typed events | Yes | Yes | Yes | Yes | From `Hub<TClient>`, or `[HubReceiver]` on a plain `Hub` or a base hub. |
| Events declared with `[HubSendEvent]` | Yes | Yes | Yes | Yes | One per attribute, with any number of payload types, also next to a receiver interface. A plain `Hub` that declares no events is reported (`SW3006`); calls of `SendAsync` are not read. |
| Methods of a base hub, events of a base receiver interface | Yes | Yes | Yes | Yes | Generic and abstract base hubs too. A method hidden with `new` is refused by SignalR and left out (`SW3004`). |
| `[HubMethodName]` | Yes | Yes | Yes | Yes | On hub methods and receiver events: the clients invoke and subscribe under that name; the client method keeps the C# name. Two methods of one name, which SignalR refuses, are left out (`SW3004`), as are a generic method and one with a parameter passed by reference (#253), and such an event of the receiver interface (#258). |
| Streams, from and to the server | No | No | No | No | A method that returns a stream is left out (`SW3002`), a stream parameter is untyped (`SW3003`) (#80). |
| A payload type that contains an `IAsyncEnumerable<T>` | Yes | Yes | Yes | Yes | A list where the server reads it (a hub parameter, a request body) and where a controller writes it. A hub result or an event that contains one closes the hub's connection, so it is left out (`SW3021`). |
| Parameters named like a keyword | Yes | Yes | Yes | Yes | Of hub methods and events. .NET: a C# keyword is written with its `@`, and the method's own `ct` steps aside (`__ct`). TypeScript: a reserved word (`delete`, `function`) and a name the client uses itself (`connection`, `handler`) get a trailing underscore; arguments are passed by position. A type TypeScript cannot call as the backend does is a name collision for the TypeScript targets ([Name collisions](reference/configuration.md#name-collisions), #243). |
| Services injected into a hub method | Yes | Yes | Yes | Yes | Left out of the client method: `[FromServices]`, `[FromKeyedServices]`, a type the startup code registers (as for an action, read the same way), unless `HubOptions.DisableImplicitFromServicesParameters` is set (per hub with `AddHubOptions<THub>`, which wins over the switch for all hubs); a type not found registered, an interface too, stays a parameter. A doubtful case stays a parameter, with `SW2052` (#252). |
| Building and owning the connection | Yes | Yes | Yes | Yes | TypeScript: the entry point, one connection per hub that every consumer shares (`client.hubs.<hub>`), or a connection you build for `create<Hub>HubClient`. Vue and React: `use<Hub>Hub()` follows the provided client's shared connection and leaves it running when the component goes; with a `url` it owns a connection of its own. React starts at once, on `start()`, or when `autoConnect` becomes true. .NET: the façade, one connection per hub. |
| Automatic reconnect | Yes | Yes | Yes | Yes | SignalR's `withAutomaticReconnect`. On the entry point's connections and in .NET it can be switched off per hub (`autoReconnect`, `AutoReconnect`). |
| Lifecycle: start, stop, restart, state, events | Yes | Partial | Partial | Yes | TypeScript entry point: `start`, `stop`, `restart`, `state`, `error`, `connectionId`, `onStateChanged`. Vue and React, alike: `state` (with `Connecting`), `error`, `client` while connected, `start` (a second start is the first), `stop` (no error for a stop during a start); a restart is `stop()` and `start()`, which asks for the token again. .NET: also `RestartAsync`, `ConnectionId`, `OnReconnecting`, `OnReconnected`, `OnClosed`. |
| The hub's URL | Yes | Yes | Yes | Yes | The TypeScript entry point (and through it the Vue and React wrappers without a `url`) and the .NET façade take it from the `MapHub<T>(…)` call: a constant path behind constant route groups, also in a helper. A path it cannot read is no URL (`SW3007`), a hub without a call is assumed at `/hubs/{name}` (`SW3008`). `<Hub>Hub.Path` and `<Hub>Hub.Url` in the options replace it, `hubs.<hub>.path` and `.url` in TypeScript. The warnings are reported for every target; the entry point's `start()` of a hub without a path rejects and says what to set. Without the entry point you pass the URL. |
| Payload types with the hub's own JSON settings | Yes | Yes | Yes | Yes | A type only hubs use has the settings of `AddJsonProtocol`, or `serialization.signalR.*`; the .NET façade's hub connections get them too. A type controllers and hubs both use has the controllers' form; a hub member that reaches one the hubs write otherwise is left out (`SW3022`; in .NET only for an enum). |
| `[Authorize]` on a hub or a hub method | Yes | Yes | Yes | Yes | In the doc comments of the hub client (and of `use<Hub>Hub`): what connecting requires, also from a fallback policy, and what a method requires beyond it, with the roles and policy names. A refused connection fails the start with 401 or 403 (`refusedStatus(error)` in TypeScript, `HttpRequestException.StatusCode` in .NET); a refused call throws, and the connection stays open. Not read: `MapHub(…).RequireAuthorization()`. |

## Types and serialization

| Feature | TypeScript | Vue | React | .NET | Notes |
|---|---|---|---|---|---|
| Records and classes, generics, collections, dictionaries | Yes | Yes | Yes | Yes | Interfaces in TypeScript, records in .NET. A generic type stays generic. |
| Classes derived from a collection | Yes | Yes | Yes | Yes | `class Tags : List<string>` is an array, `class Lookup : Dictionary<string, int>` a map, as on the wire; the class's own properties are not sent. In a JSON body, a response and a hub payload ([ADR 0042](adr/0042-json-model-gaps.md)); a query and a form send such a class as its collection (#302). |
| Types from projects the backend references | Yes | Yes | Yes | Yes | |
| Nullability, apart from optionality | Yes | Yes | Yes | Yes | `string?` is `string \| null`, also in collections and hub parameters. |
| Request and response shapes | Yes | Yes | Yes | Partial | TypeScript family: a type that differs between the two is generated twice (`Customer`, `CustomerInput`). .NET: one record per type, and a record that is sent and received keeps every member. .NET: the members at the end of a record that a request may leave out have a default; one that stands before a member that must be given, and a text or a collection that is not nullable, is always an argument. |
| Optional response fields from the ignore condition | Yes | Yes | Yes | n/a | .NET reads a missing key and `null` alike. |
| Property naming policy | Partial | Partial | Partial | Partial | Detected from `AddJsonOptions`: `null` (names as written) and every built-in policy of `JsonNamingPolicy`. A policy class of your own cannot be evaluated: names are then taken as written, with warning `SW1003`. `DictionaryKeyPolicy` is not read; it changes dictionary keys, which no type names. A call inside the options lambda that binds to a framework method can make the detector read unrelated methods of the same name (#186). Can be pinned in `signweave.yaml`. |
| `[JsonPropertyName]`, `[JsonIgnore]` with its conditions, `[JsonRequired]`, `[JsonInclude]` | Yes | Yes | Yes | Yes | `[JsonInclude]` on a field or on a non-public property puts it on the wire, as for the server. |
| Fields (`IncludeFields`, `[JsonInclude]`) | Yes | Yes | Yes | Yes | A field with `[JsonInclude]`, and every public field where the options set `IncludeFields = true`. A `readonly` field is only received. Under `IgnoreReadOnlyFields` it is not written, and under `IgnoreReadOnlyProperties` a property without a setter is not written, unless it is a collection. A query object and a form never send a field, because model binding never sets one. This holds also for a type that is a JSON body too: its query or form parameter leaves the fields out, also in an object inside it ([ADR 0042](adr/0042-json-model-gaps.md)). |
| Numbers as strings (`[JsonNumberHandling]`, `NumberHandling`) | Yes | Yes | Yes | Yes | Read from the property, the type and the options, for REST and hubs. TypeScript: a number the server writes as a string is `` `${number}` ``, and a `double` it may write as `"NaN"` or `"Infinity"` has those names, in what the client receives; what it sends stays `number`. .NET: the options, or a `[JsonNumberHandling]` on the record's property, read them. `AllowReadingFromString`, the web default, changes nothing. A `NumberHandling` that is no member of `JsonNumberHandling` is reported (`SW1004`) ([ADR 0042](adr/0042-json-model-gaps.md)). |
| Property names that are not identifiers | Yes | Yes | Yes | Yes | A wire name such as `x-id`, or one a kebab-case policy produces, is a quoted key in TypeScript (`item["x-id"]`) and a `[JsonPropertyName]` in .NET. |
| String enums with the converter's naming policy and `[JsonStringEnumMemberName]` | Yes | Yes | Yes | Yes | Per property, per type and from the options, in System.Text.Json's order. A `[Flags]` enum is its names joined by `", "` or a number: `string \| number` in TypeScript (#236). In the options: `JsonStringEnumConverter` for every enum and `JsonStringEnumConverter<T>` for one, in the order of the list. A source-generation context with `UseStringEnumConverter` is reported (`SW1004`), not read. |
| Numeric enums | Yes | Yes | Yes | Yes | TypeScript: a const object with the member names and a type of their numbers (`Priority.Low`), which is erasable syntax. A `[Flags]` enum is typed `number`. The underlying type (`byte` to `ulong`) is kept in .NET; in TypeScript a member whose number no double is is left out and the enum typed `number`, and warning `SW4006` says what an enum with members beyond 2^53 - 1 loses. |
| Polymorphism (`[JsonPolymorphic]`, `[JsonDerivedType]`) | Partial | Partial | Partial | Partial | A discriminated union, also where a variant is polymorphic itself, and with a base that is a value of its own. `[JsonDerivedType]` alone is enough, as for the server. A discriminator is a string, a number, or none; .NET reads a variant without one as the base, like the server (`SW4007`). A hub result or event that SignalR writes with another discriminator is left out (`SW3020`). Not: an interface as the base (`SW4002`). |
| `ProblemDetails` and its subclasses | Yes | Yes | Yes | Yes | Well-known types, generated whatever the filters say. The `errors` of `HttpValidationProblemDetails` and of `ValidationProblemDetails`, which derives from it, are optional where an action returns `TypedResults.ValidationProblem` and the backend calls `AddProblemDetails()`, which writes it without them (`SW2029`). |
| `DateOnly`, `TimeOnly` | Yes | Yes | Yes | Partial | `string` in TypeScript. .NET: aliases of `DateTime` and `TimeSpan` on `netstandard2.0`, with another default wire format there. |
| `byte[]`, `ReadOnlyMemory<byte>`, `Memory<byte>` in a body | Yes | Yes | Yes | Yes | A Base64 string on the wire: `string` in TypeScript, with a doc comment that says so, `byte[]` in .NET. Other collections of bytes (`List<byte>`) are arrays of numbers. |
| Doc comments from XML docs | Partial | Partial | Partial | Partial | Summaries of types, actions, hub methods, properties and enum members are carried over, with `[Obsolete]`: in .NET a property's summary is a `<param>` of its record's doc comment; in TypeScript the members of an enum written as names, a union of strings, are listed in the type's doc. `<inheritdoc/>` takes the summary of what a member overrides or implements, or of the base type; one with a `cref` is not followed (#165). The items of a `<list>` are lines of their own (`- item`; in .NET an XML list). `<param>` of an action or a hub method, `<returns>` and `<remarks>` are not carried. `<see cref>` is not rendered with the client's names (#167). The space between two adjacent inline elements is lost (#187). |
| Renaming with `[ClientRename]` | Partial | Partial | Partial | Yes | Types, controllers, hubs, actions, hub methods and receiver events on every target. A property only in .NET (also of a form's DTO): a TypeScript type has the wire names, so the rename is not applied there and warning `SW4004` says so. In .NET not on a member of a type that controllers and hubs both use and whose wire name differs between the two. Types, controllers and hubs can also be renamed per target in `signweave.yaml` (`renames`, #85), where the attribute wins. |
| Mapping a type to a type of your own | No | No | No | No | (#86) |

## Files

| Feature | TypeScript | Vue | React | .NET | Notes |
|---|---|---|---|---|---|
| Uploads as `multipart/form-data` (`IFormFile`, `[FromForm]`, form DTOs) | Yes | Yes | Yes | Yes | One `form` argument. A nested object is sent member by member (`in.X=7`); a collection of objects is left out with `SW2005`. |
| Downloads as a file response | Yes | Yes | Yes | Yes | Name, content type and size from the headers; the body as a stream or, in TypeScript, as a `Blob`. Also as an arm of a result. |
| Upload progress, raw request bodies, resumable transfers | No | No | No | No | (#185) |

## Authorization

| Feature | TypeScript | Vue | React | .NET | Notes |
|---|---|---|---|---|---|
| 401 and 403 arms from `[Authorize]`, a fallback policy and `RequireAuthorization` | Partial | Partial | Partial | Partial | For REST operations. Also from attributes that implement `IAuthorizeData` or `IAuthorizationRequirementData` themselves. |
| Sending a bearer token with REST requests | Yes | Yes | Yes | Yes | `accessTokenFactory` of the entry point, or `headers` of the shipped adapter; `AccessTokenProvider` of the façade. |
| Renewing a token after a 401 and repeating the request | Yes | Yes | Yes | No | `onUnauthorized` of the shipped adapter, with the request as sent, the 401 and the operation; not called for an anonymous operation, so one client signs in and renews. In .NET the 401 is an arm, and renewing is your code. |
| A bearer token for a hub connection | Yes | Yes | Yes | Yes | `accessTokenFactory` of the entry point, for REST and the hubs alike, and `restart()` after the token changed; else SignalR's `accessTokenFactory`, as an option in Vue and React. .NET: `AccessTokenProvider`, and `RestartAsync` after the token changed. |
| Cookies, API keys | Yes | Yes | Yes | Yes | No option of their own: `credentials` and `headers`; `ConfigureHttpClient` in .NET. |
| Policies, roles and schemes in the generated docs | Partial | Partial | Partial | Partial | Hub clients name the roles and policies a hub and its methods require. REST operations do not (#121). |

## Diagnostics

These are the same for every target.

| Feature | State | Notes |
|---|---|---|
| A warning with a stable code for everything that is approximated or left out | Yes | [All codes](diagnostics.md). |
| Failing a run on warnings, and a warnings baseline | Yes | CLI. With `SignWeave.Build`, MSBuild's switches for the codes. An info (`SW5006`) is printed and never fails a run. |
| Unknown and ineffective keys of `signweave.yaml` | Yes | `SW5001`, `SW5002`, with a suggestion. |
| Name collisions | Yes | An error that lists every collision of the target. |
| Explaining why something was included or left out | Yes | `signweave inspect --explain [<name>]`: the rule that decided each type, controller, action, hub, hub method and event, and whether an action is a query or a mutation ([CLI](reference/cli-and-msbuild.md#why-is-something-in-the-client-or-not-inspect---explain)). |

## Build integration

These are the same for every target.

| Feature | State | Notes |
|---|---|---|
| Command-line tool | Yes | `signweave generate`. |
| Generation as part of a build | Yes | `SignWeave.Build`. Incremental: an unchanged backend and config skip the extraction. |
| Several clients from one backend, each with its filters | Yes | Targets in `signweave.yaml`; one load of the backend. |
| Checking that committed files are up to date | Yes | `--check`, CLI only. |
| Removing files that are no longer generated | Yes | Through `.signweave-manifest.json`. |
| Only files that have content | Yes | A backend without hubs gets no hub file, and a target without a REST client no `rest-client.ts` with its runtime files (TypeScript family) and no `Rest/RestClients.cs` (.NET). |
| Byte-identical output for the same input, on every operating system | Yes | |
| Pinning the package versions of the generated .NET project | Yes | They float by default (`8.0.*`), for the patches; pinned per package with `packageVersions`, or taken from the repository's `Directory.Packages.props` with `centralPackageManagement: true`; a lock file works as for any project (#127). |
| A project template for the build-integrated client project | No | (#82) |
| Filters for single members in `signweave.yaml` | No | In the source with `[ClientExclude]`; not in the config (#84). |
| Adapters from outside SignWeave | No | (#87) |
| An OpenAPI document as input | No | (#90) |

## Platforms

| | |
|---|---|
| Running SignWeave | .NET 10 SDK. |
| Generated TypeScript | Type-checked by SignWeave's tests under `strict`, `exactOptionalPropertyTypes`, `noUncheckedIndexedAccess`, `verbatimModuleSyntax` and `erasableSyntaxOnly`. The shipped adapter needs `fetch`, `AbortSignal` and `ReadableStream`: current browsers, Node.js 18 or later. |
| Generated Vue and React code | Type-checked against Vue 3.5 and the React 19 types. |
| Generated .NET client | `netstandard2.0`, `net8.0` and `net10.0`. |
