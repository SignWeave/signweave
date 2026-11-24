# Changelog

All notable changes to SignWeave will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### BREAKING
- `dotnet`: the client method of an action whose name ends with `Async` has one suffix. `public Task<Item> GetAsync(int id)` became `GetAsyncAsync`; it is `GetAsync` now. (#228)
  - **To adapt:** rename the calls: `client.Items.GetAsyncAsync(id)` is `client.Items.GetAsync(id)`. Methods of actions without the suffix are unchanged, and so are the types named after an action (`ItemsFindAsyncResult`).
  - **Two actions of one controller that differ only in the suffix** (`Get` and `GetAsync`) would be one method name. Generation fails with the name-collision error; give one of them another name with `[ClientRename]`, which can be scoped to `dotnet`.
  - **Hub methods follow the same rule:** `Task JoinAsync(string room)` of a hub is `JoinAsync` in the hub client, where it was `JoinAsyncAsync`. The hub is invoked under the method's own name, as before.
  - `typescript`, `vue`, `react`: unchanged; a method has the action's name as it is (`getAsync`).
- All targets: every overloaded action has a client method with a name of its own (ADR 0028, addendum). All overloads were named after the C# method, so a TypeScript client with `Get()` and `Get(int id)` did not compile (TS2300), and a .NET client did not once two overloads had a multi-status result (CS0101) or differed only in a `CancellationToken` (CS0111). (#58)
  - **The names** say what distinguishes the routes, in this order of preference: the last literal route segment that not all overloads have (`Query` at `fast` and `slow`: `QueryFast`, `QuerySlow`), the HTTP method (`UpdatePut`, `UpdatePatch`), the placeholders that not all have (`GetById`), then combinations of them, then a number in the order of the routes (`Find1`, `Find2`). An overload whose route has nothing the others lack keeps the method name: `Get()` stays `get()` next to `getById(id)`. What distinguishes an overload stands before a trailing `Async`: `LoadByIdAsync`, `loadByIdAsync`.
  - **A derived name can change** when an overload or a route is added, never with the order of the declarations. Where a derived name is the name of another action (`Get()`, `Get(int id)` and a separate `GetById`), the overloads are numbered and the new warning `SW2016` says so. `[ClientRename("…")]` pins a name.
  - **`[ClientRename("…")]` on an action now names its client method.** It was read and ignored. A renamed action is no overload of its method name any more. A rename to the name of another method of the same client fails generation with the name-collision error.
  - **Of the actions with the same HTTP method and route a client gets one at most,** also where the templates differ only in case or in the name of a placeholder (`by/{id}` and `by/{name}`):
    - told apart by nothing, ASP.NET Core answers every request for the route with an ambiguous-match error; none has a client method, with the new warning `SW2010`;
    - told apart by `[Consumes]`, the one that takes the JSON a client sends has a method; the others are left out, with `SW2018`;
    - with an attribute that may tell them apart in a way that is not read (an action constraint, an API version), the first has a method and `SW2017` names the others.
  - **To adapt,** `dotnet` only, where plain overloads compiled: `GetAsync(id)` becomes `GetByIdAsync(id)`; the result record of a multi-status overload is renamed with it (`OrdersFindByIdResult`). Pin a name with `[ClientRename]` if you prefer another. An action that is the only one with its name is unchanged.

- All targets (bug fix with a behavior change): under `[ApiController]` a parameter without a source attribute is sent where the framework reads it (ADR 0028, addendum). ASP.NET Core decides in this order: a complex type from the body, a name that is in the route from the route, anything else from the query. The extractor looked at the route first and inferred a body only for `POST`, `PUT` and `PATCH`, with its own idea of "complex". (#172)
  - **A complex type whose name is in the route is the body,** not a path parameter: for `[HttpPost("{item}")] Save(Item item)` the client now sends `item` as the body, where it sent nothing and got a 415. Nothing fills the placeholder then, and it is sent as written (`/items/{item}`), which the route still matches; the new warning `SW2012` says so. `[FromRoute]` on the parameter reads it from the route.
  - **A complex type is the body on every HTTP method,** as in the framework: `[HttpDelete] Delete(Item item)` was sent as a query value the server never reads (415).
  - **A body on `GET` or `HEAD` cannot be sent from a browser:** `fetch` refuses it. `[HttpGet] Search(Filter filter)` and `[HttpGet] Get(int[] ids)` need one, and so does an explicit `[FromBody]` on `GET`. In `typescript`, `vue` and `react` such an operation is left out of the client, with the new warning `SW2013`; add `[FromQuery]`. `dotnet` keeps the method and sends the body (and reports `SW2013` too: on .NET Framework `HttpClient` refuses it).
  - **Complex is what MVC calls complex:** a type it cannot convert from one string. Not complex, and so read from the route or the query on every method: an enum, the simple types of the base class library (`Guid`, `Version`, the date and time types, `Uri`), a type with a `TryParse` method, a type that implements `IParsable<T>` (also explicitly), and a type with a `[TypeConverter]`, its own or a base class's. `[HttpPost] Set(Kind kind)` sent the enum as a JSON body the server ignored; it is a query parameter now. `object`, arrays, collections and tuples are complex.
  - **A type the backend parses itself is a `string` in the client:** for a parameter whose type has `TryParse`, `IParsable<T>` or a type converter, the framework hands the text of the route or query value to that code, so the caller passes that text. Such a parameter was typed as the class and sent as `[object Object]`, or as the record's `ToString()` from .NET. This also holds without `[ApiController]`.
  - **A parameter with a model binder of its own** (`[ModelBinder(typeof(X))]` on the parameter, on its type or on a base of it) is never an inferred body: the binder is its source, and it stays the path or query parameter it was.
  - `dotnet`: a JSON body is sent on `GET`, `DELETE`, `HEAD` and `OPTIONS` too. The body parameter of such a method, also one with an explicit `[FromBody]`, was in the signature and never sent.
  - **To adapt:** the argument stays, its position can change: a body comes after the required path and query parameters. Calls of an operation that is left out have to go; they could not succeed. Controllers without `[ApiController]` keep their rules, but for the `string` above.

- All targets (bug fix with a behavior change): a path parameter the route cannot do without is a required parameter, and an optional placeholder behind a dot is left out together with the dot (ADR 0030, addendum). (#177)
  - **Required where the route needs the value.** For `mid/{x?}/tail`, `def/{x=1}/tail` and `typed/{name}.{ext=txt}` ASP.NET Core does not match the route without the value, although the action declares the parameter optional. The clients refused such a call at run time (since #160); now the signature says it: `mid(x?: string | null)` is `mid(x: string | null)`, and `DefAsync(int? x = null)` is `DefAsync(int x)`. The parameter therefore moves in front of the optional ones and of the body. To adapt: pass the value; a call that passed it by position after other arguments has to be reordered.
  - **`files/{name}.{ext?}` without a value for `ext` requests `files/report`,** not `files/report.`, which ASP.NET Core answers with a 404. That holds wherever the segment stands (`docs/{name}.{ext?}/meta`). The value before the dot is then its segment alone, so `.` and `..` are refused for it like for any whole segment.
  - A placeholder at the end of the path (`opt/{id?}`, `last/{page=1}`) is unchanged: it stays optional and is left out without a value.
  - **A placeholder the action has no parameter for** is left out where the route matches without it: `fmt/{id}.{format?}` for `Get(int id)` requests `fmt/5`, not `fmt/5.{format?}`, and likewise an optional or default-valued segment at the end. Where the route needs it (`{tenant}/items` with the tenant read from the route data), it is still sent as written, and the warning `SW2012` now says so.
- `typescript`, `vue`, `react`: an enum the server writes as a number is a const object and a type of the same name, where it was a `const enum`: `export const Priority = { Low: 0, High: 1 } as const; export type Priority = (typeof Priority)[keyof typeof Priority];`. A `const enum` is error TS1294 under `erasableSyntaxOnly` and cannot be inlined across files under `isolatedModules` and `verbatimModuleSyntax`. `Priority.Low` and the type `Priority` work as before. (#211, addendum to ADR 0023)
  - **To adapt:**
    - import the name as a value where you use its members: `import { Priority } from "./schema"`, not `import type`;
    - the type is the union of the members' numbers, so a `number` is no longer assignable to it: check or cast a number that comes from elsewhere (`value as Priority`);
    - a member is no type of its own: write `typeof Priority.Low` where you wrote `Priority.Low` as a type.
  - **A `[Flags]` enum is typed `number`,** because a combination of flags is the number of no member. The model marks such an enum with `EnumType.IsFlags`.
  - The members' doc comments are carried over to the object.
- `typescript`, `vue`, `react`: a `byte[]` is a `string` that holds the Base64 text, where it was a `number[]`. System.Text.Json writes and reads a `byte[]` as one Base64 string and refuses an array of numbers, so the old type described neither what a response has nor what a request may send. The same holds for `ReadOnlyMemory<byte>` and `Memory<byte>`, which had no usable type. It applies to a field (with a doc comment `Bytes as Base64 text.`), a request body, a response, a hub argument, a path or query parameter, a query member and a form field. `List<byte>`, `IEnumerable<byte>` and `byte?[]` stay `number[]`, which is what the wire has for them. (#171, addendum to ADR 0029)
  - **To adapt:** pass and read Base64 text: `btoa(String.fromCharCode(...bytes))` to send, `Uint8Array.from(atob(text), (c) => c.charCodeAt(0))` to read, or `Uint8Array.fromBase64`/`toBase64` where the runtime has them.
  - **In a URL and a form the text is sent as it is:** a plain `byte[]` path or query parameter used to go out as one value per byte (`?data=1&data=2`, answered with 400), and a form field as one part per byte. Both are one Base64 value now, which is what model binding reads.
  - **The `__base64` function is gone from `rest-client.ts`.** It converted the `number[]` of a query member; the member is the Base64 text now, so there is nothing to convert and no `RangeError` for an element that is no byte.
  - **In the model** a `byte[]` is `PrimitiveRef(Bytes)`, not an `ArrayTypeRef` of `Byte`.
- `typescript`, `vue`, `react`, `dotnet`: a `byte[]` form field is required where any other value would be (`[FromForm] byte[] hash`); it was always optional, as a collection is. In .NET the form record's `byte[]` member loses its `?` and its default.
- Serialization detection: a naming policy that cannot be evaluated from the source is reported and no longer taken for camelCase. `PropertyNamingPolicy = new MyPolicy()`, a variable, a method call or a condition, and the same as the policy of a `JsonStringEnumConverter`, give the new warning `SW1003`, and the names are taken as written in C#. The property names used to be camelCase in that case, without a warning, whatever the policy did. (#164, addendum to ADR 0015)
  - **To adapt:** set `serialization.rest.propertyNaming` or `serialization.rest.enumNaming` in `signweave.yaml` to what the policy does; that ends the warning. A backend whose own policy happens to write camelCase sets `propertyNaming: camelCase` to get the output it had.

### Added
- `signweave.yaml`: `routeOptions.suppressAsyncSuffixInActionNames` (default `true`), for a backend that sets `MvcOptions.SuppressAsyncSuffixInActionNames = false`. It decides what the `[action]` route token stands for (see Fixed, #57).

### Fixed
- All targets: a service that is injected into an action without `[FromServices]` is no parameter of the client method. Since .NET 7 a registered service needs no attribute, so `[HttpGet] Get(IClock clock, int n)` gave the client a `clock` parameter, and on `POST` the service was taken for the body in front of the real one. (#229)
  - **What counts as a service:** a parameter whose type is an interface or an abstract class, without a polymorphism declaration (`[JsonPolymorphic]`, `[JsonDerivedType]`) and without an attribute that names a source (`[FromBody]`, `[FromQuery]`, …). Neither the serializer nor model binding can create such a type, so a request cannot supply it. Collection interfaces (`IReadOnlyList<T>`, `IDictionary<,>`) are parameters as before.
  - **Not covered:** a service of a concrete class, such as a `DbContext`. The container's registrations are not read; mark such a parameter `[FromServices]`.
- All targets: an action's route is what its `[Route]` and HTTP method attributes make together (ADR 0028, addendum). Only the first HTTP method attribute was read and a `[Route]` on the action was ignored, so `[HttpGet, Route("first")] First()` was requested at the controller's route. (#227)
  - **`[Route]` gives the template, the attribute without one the HTTP method:** `[HttpGet, Route("first")]` is `GET …/first`. `[AcceptVerbs]` is read, with its `Route`. A template that starts with `/` or `~/` replaces the controller's route, as before.
  - **An action with several routes has one client method, for the first,** in the order of its attributes: `[HttpGet("a"), HttpGet("b")]`, `[HttpPost, Route("one"), Route("two")]`, `[HttpGet, HttpPost, Route("x")]`. The new warning `SW2014` names the routes the client does not call.
  - **An action without an HTTP method attribute is left out, with the new warning `SW2015`,** where it used to be left out silently: ASP.NET Core answers every method there, and nothing says which a client is to send. Only for an action attribute routing reaches; conventional routing is not read.
- All targets: the route tokens `[action]` and `[area]` are replaced, and `[controller]` in any case (ADR 0001). Only `[controller]`, written exactly so, was; any other token was copied into the path as written, and every call of such an operation got a 404: `/api/Reports/[action]`. (#57)
  - **`[action]`** is the action's name: what `[ActionName("…")]` says, else the method name without a trailing `Async`, as in ASP.NET Core. If your backend keeps the suffix (`SuppressAsyncSuffixInActionNames = false`), set `routeOptions.suppressAsyncSuffixInActionNames: false`.
  - **`[area]`** is the value of `[Area("…")]` on the action, the controller or a base class.
  - **Token names are matched without regard to case** (`[Controller]`), `[[` and `]]` are literal brackets, and `routeOptions.lowercaseUrls` applies to a token's value as to the text around it.
  - **A token without a known value leaves its action out, with the new warning `SW2011`:** `[area]` without an `[Area]`, or the token of a custom route value attribute. ASP.NET Core does not start with such a template, so the path cannot be generated.
  - The client methods and their signatures are unchanged; only the paths are.
- All targets: a client has what its controller inherits. The extractor read only the members and the attributes of the controller class itself, so an action declared on a base controller was missing from the client, and a `[Route]` on a base class was left out of every path. It now reads them as MVC does. (#47)
  - **Actions:** every public action of a base class is a method of the client of each controller derived from it, also from a generic base class (`CrudController<T>`), whose parameters and results then have the type argument. An overridden action is there once. Not an action, as in MVC: a method with `[NonAction]` or an override of one, a generic method, a static one.
  - **Routes:** a controller has the `[Route]` of the nearest class that declares one, from the controller up; it replaces those of the classes below and is not combined with them. An override without a route attribute (`[HttpGet]`, …) has those of the method that declared the action first; with one, its own replace them.
  - **Several `[Route]`s on one class:** MVC serves the actions under each; the client uses the first.
  - **A generic controller class is no controller** and gets no client, as MVC cannot create it. `class CrudController<T> : ControllerBase` used to get a `CrudClient` whose methods no route answers; its actions are now in the clients of the controllers derived from it.
  - **An override has the attributes of the action it overrides,** and its parameters those of the parameters there, as the framework reads them: `[FromQuery]`, `[FromRoute(Name = …)]` and the other source attributes, response annotations, `[Authorize]` and `[AllowAnonymous]`. For `virtual Query([FromQuery] Filter f)` and an override `Query(Filter f)` both clients sent a body the server never read. An attribute that is declared as not inherited, such as `[Obsolete]`, stays with the method that has it.
- `typescript`, `vue`, `react`: a property whose wire name is no identifier is written as a quoted key in `schema.ts` (`"x-id": string`), where it used to be written as it is, which did not compile. That is every name with a `-`, a space, a dot or a leading digit from `[JsonPropertyName]`, and every multi-word property under `JsonNamingPolicy.KebabCaseLower`. The same holds for the property name of a polymorphic type's discriminator, and a discriminator value or a string enum's wire name with a `"` or a `\` is escaped. Output changes only where it did not compile. (#210)
- `dotnet`: the discriminator's property name and the discriminator values of a polymorphic type are escaped in `[JsonPolymorphic]` and `[JsonDerivedType]`; one with a `"` or a `\` gave a `Contracts.cs` that did not compile. (#210)
- A `ReadOnlyMemory<byte>` or `Memory<byte>` that an action reads from the route, the query or a form is reported with the new warning `SW2020`: model binding has no binder for these types, and the action fails whatever is sent. Such a parameter used to be reported as a type that is not generated (`SW4002`); now that it is typed as bytes, it has a warning of its own. As a member of a `[FromQuery]` object it is left out with `SW2007`. (#171)
- `dotnet`: a `byte[]` form field is sent as one Base64 text, which form binding reads. The generated client did not compile for such a field. `ReadOnlyMemory<byte>` and `Memory<byte>` are a `byte[]` in the generated records, which the client's serializer writes as the same Base64 string. (#171)
- Serialization detection: `PropertyNamingPolicy = null` is read as "names as written"; it was taken for camelCase, so a backend that keeps PascalCase JSON that way got a client with the wrong property names. `JsonNamingPolicy.KebabCaseUpper` is read, for properties and for a `JsonStringEnumConverter` (`ORDER-ID`, `NEXT-DAY`); it was taken as "as written". The model has the new `NamingConvention.ScreamingKebabCase` for it, `signweave.yaml` accepts `SCREAMING-KEBAB-CASE` (and the policies' own names, `KebabCaseUpper`, `SnakeCaseLower`, …), and the .NET client's options get the policy. The policy of a `JsonStringEnumConverter` is also read when it is passed by name (`namingPolicy: …`). Only what is set on the options being configured counts: the lambda's parameter, a helper's parameter, or a local that holds its options; a `PropertyNamingPolicy`, converter or ignore condition set on another `JsonSerializerOptions` inside the lambda used to be read as the server's. `DictionaryKeyPolicy` stays unread, which is documented: it changes dictionary keys, which no generated type names. (#164)

## [1.0.0-beta.1] - 2026-11-24

### Changed
- `dotnet`: the `README.md` of a generated client describes that client. It shows the façade (`Add<Name>Client`, `<Name>ClientOptions`, `client.Rest`, `client.Hubs`) with the client's own names, lists its REST and hub clients, its namespaces, its options and the hub lifecycle, each only if the client has it, and names all three target frameworks. It used to show manual `HttpClient` and `HubConnectionBuilder` wiring with the names of the sample backend, and two target frameworks. The generated file changes; nothing else in the output does. (#78)
- CLI: the help of `signweave generate` says "target" where it said "consumer", as the glossary does. Nothing else about the command changes. (#78)

### Added
- Docs: a documentation structure under `docs/`, indexed in `docs/README.md`: a feature overview per target (`features.md`), getting started per target, task-oriented guides (`guides/`) and a reference (`reference/`) that replaces the single-page quickstart; `docs/quickstart.md` now says where each of its sections went. The code examples of the guides are regions of files that the new `tests/SignWeave.Docs.Tests` compiles and runs against generated clients, and a test fails when a snippet in the docs differs from its region. (#184)

### Fixed
- Docs: the README, the quickstart, the diagnostics reference, the ADRs, `CONTRIBUTING.md` and the sample READMEs say what the code does: the README's scope and its example output; the .NET façade, hub clients and status-discriminated results in the quickstart; statuses and stale facts in the ADRs; SDK requirements; ports and generation paths of the samples. `docs/pitfall-reference.md` is rewritten in English as a catalogue of wire pitfalls and how SignWeave handles each. (#78)

## [1.0.0-alpha.9] - 2026-11-24

### BREAKING
- `typescript`, `vue`, `react`: a file download is a `FileResponse` instead of a `Blob` (ADR 0034). A `Blob` is in memory as a whole and says nothing about the file's size. `FileResponse` has `fileName`, `contentType`, `size`, and the body through `stream()` or `blob()`, read once and not before you ask. A file arm of a multi-status result is `{ status: 200; body: FileResponse }`. (#219)
  - **To adapt:** `const blob = await files.report()` becomes `const blob = await (await files.report()).blob()`. That is the same `Blob` as before, a `File` with the server's name where the response has one. The name is also `fileName`, without a `File` check.
  - **A download method resolves when the headers are in,** not when the file is. Two things follow:
    - a failure while the body arrives (a broken connection, an abort) is thrown by `blob()`, or by reading `stream()`, and no longer by the method. A `try` around the method call alone misses it: put the `blob()` or the reading inside it too;
    - a download whose body you never read keeps its connection until the response is garbage-collected. Read it, or call `stream().cancel()` when you only wanted the headers.
  - **`readFile` is gone** from `runtime/http-adapter.ts`; `fileResponse(response)` replaces it and returns the `FileResponse` without reading the body.
  - **`FileResponse` and `RequestOptions` are reserved names** for types in REST signatures: `RequestOptions` always, `FileResponse` once the client has files or forms. Generation fails with the name-collision error for a type of that name; rename it with `[ClientRename]`.
  - **Every REST method has one more parameter,** `options?: RequestOptions`, after all others (see Added). Calls keep compiling. A hand-written implementation of a generated client interface keeps compiling too, and ignores the options until it takes them.
  - `dotnet`: unchanged.
- `typescript`, `vue`, `react`: a response field is optional only if the server can leave its key out (ADR 0033). `string? Note { get; set; }` was `note?: string | null` everywhere, although the server writes `"note": null` every time, so every reader handled an `undefined` that never came. In what a client receives it is now `note: string | null`. This is the default and has no switch. (#200)
  - **What makes a response field optional:** the serializer's `DefaultIgnoreCondition` (`WhenWritingNull` for a nullable field, `WhenWritingDefault` also for a value type), or `[JsonIgnore(Condition = …)]` with one of the two on the property. SignWeave reads `DefaultIgnoreCondition` from `AddJsonOptions`, like the naming policy; without it nothing is left out. `| null` is unchanged.
  - **A request is unchanged, with one relaxation:** a member with a default, an initializer or a nullable type may still be left out of what you send. And the request never needs a key the response of the same type may lack: where the server leaves a member out, it reads a request without the key as that null or default. `record Memo(string Name, string? Text)` under `WhenWritingNull` is `text?: string | null` both ways (it was `text: string | null`). A member that is explicitly required (`required`, `[Required]`, `[JsonRequired]`) stays required.
  - **Without nullable annotations and for a type parameter:** a reference in code with nullable reference types switched off may be left out under `WhenWritingNull`, and a member whose type is a type parameter (`T Extra`) under `WhenWritingDefault`, and under `WhenWritingNull` unless the parameter is constrained to a value type.
  - **So more types are generated twice** (#199): a type that is sent and received and has a member a request may leave out and the server always writes is `Customer` (`note: string | null`) and `CustomerInput` (`note?: string | null`), and methods that send it take `CustomerInput`. A received value is still assignable. Types that are only sent, and positional records without defaults, are unchanged. Under `WhenWritingNull` or `WhenWritingDefault` there are fewer: a member the server leaves out is optional both ways.
  - **To adapt:**
    - code that reads a response keeps compiling; checks for `undefined` on such a field can go;
    - code that names the type of something it sends names the `Input` type;
    - code that builds a *received* type by hand (a test fixture, a mock) has to write every key, also one for a member the backend added with a default;
    - a backend that leaves out nulls in a way SignWeave cannot see (a `JsonSerializerContext`, options built elsewhere) pins it with the new config key `serialization.rest.defaultIgnoreCondition: whenWritingNull` (or `whenWritingDefault`, `never`).
  - **The members of `ProblemDetails` stay optional:** ASP.NET Core leaves them out when they are null, under any options.
  - **`SW1002` also reports a differing ignore condition** between `AddJsonOptions` and the HTTP JSON options (ADR 0025): the responses of `IResult` actions then have other keys than the types say.
  - `dotnet`: unchanged. A missing key and a `null` both arrive as `null`.
  - `SignWeave.Core`: `FieldShape` has `MayBeOmittedByServer`; `JsonContext.DefaultIgnoreCondition` replaces `IgnoreNullValues`, which nothing set.
- All targets (bug fix with a behavior change): a property the server never reads is no longer something a client has to send (ADR 0033). A getter-only property such as `public int Offset => (Page - 1) * Size;` was a required member of the generated type, although the serializer and model binding both skip it. A type now has a request shape (what the server reads) and a response shape (what it writes). (#199)
  - **What the server reads** is what System.Text.Json does, and for a query object what model binding does: a public setter or `init`, a parameter of the constructor the serializer uses, a non-public setter with `[JsonInclude]`, a getter-only collection or object with `JsonObjectCreationHandling.Populate`. Not read: a getter-only property, a non-public setter, `[JsonIgnore(Condition = WhenReading)]`. The table is in ADR 0033.
  - `typescript`, `vue`, `react`:
    - **A type that is sent and received and has such a property is generated twice:** `Customer` has the response shape, the new `CustomerInput` the request shape without the property. A method that sends the type takes `CustomerInput`, also inside other types: `Page<CustomerInput>`, a field of another `Input` type, a variant of a union (`FigureInput`).
    - **A received value can still be passed as it is:** `Customer` is assignable to `CustomerInput`. To adapt: where your code names the type of something it sends, name the `Input` type; where it builds the object, delete the properties that are gone.
    - **A type that is only sent** (a query object, a request body) keeps its name and loses the property. A type that is only received loses a property the server never writes (`[JsonIgnore(Condition = WhenWriting)]`, a property without a public getter). A type that is the same either way is unchanged.
    - **A type that is only included explicitly** (`[ClientInclude]`, an `include` entry by name) counts as sent and received, since nothing says how you use it: it gets its `Input` type when it has such a property.
    - **A base that no action or hub method names has no interface any more.** TypeScript flattens a base into the interfaces derived from it, so nothing referenced `export interface Entity`; neither it nor an `EntityInput` is generated, and its name is free. A base that some signature or member names is generated as before.
    - **`<Name>Input` can collide** with a type of that name. Generation then fails with the name-collision error, which says that the request shape of `<Name>` is what clashes; rename either type with `[ClientRename]`. A `[ClientRename]` on the type renames its `Input` type with it.
  - `dotnet`: one record per type, as before. A record that is only sent no longer has a property the server never reads, and a record that is only received none the server never writes, so its constructor has one parameter less; delete the argument. A record that is sent and received is unchanged, and so is an explicitly included one.
  - **Whether a property is read depends on the type that is deserialized:** a getter-only property of a base is read for a derived type whose constructor binds it (`Product(Guid id, …) : base(id)`), and stays part of what you send for that type.
  - **`[JsonRequired]` is read** as the `required` modifier is: the member is required in what you send.
  - **More types can disappear** (#176 continued): a type that only a property references which crosses the wire in no direction its type is used in, such as the type of a computed property of a query object; and, for a polymorphic base of which only single derived types are named, the union and the derived types nothing names.
  - **A multipart form** no longer has a field for a member model binding never reads (a value, a file or an array without a public setter).
  - **`[JsonIgnore]` with a condition no longer removes the property.** Every `[JsonIgnore]` did, whatever its condition. `Never`, `WhenWritingNull` and `WhenWritingDefault` leave the property on the wire, so it is a member of the generated types now (in a .NET record a new constructor parameter); `WhenReading` is in the response shape only, `WhenWriting` in the request shape only. `[JsonIgnore]` without a condition is unchanged.
  - `SignWeave.Core`: `FieldShape` has `IsReadByServer` and `IsWrittenByServer`, `TypeDefinition` has `Directions`, and `TypeShapes` derives the two shapes for an adapter.

### Added
- `typescript`, `vue`, `react`: SignWeave ships an HTTP adapter, so a project no longer writes its own (ADR 0034). `createHttpAdapter({ baseUrl, headers?, credentials?, onUnauthorized? })` is generated as `runtime/http-client.ts` and is built on `fetch`. (#219)
  - **`headers`** returns the headers of a request, or a promise of them, and is called for every request: the place for the bearer token. A value that is `undefined` is not sent, so `token ? { Authorization: … } : {}` compiles and works. A header of the request wins over one of the same name, whatever the case.
  - **`onUnauthorized`** is called when a response is 401. One call runs at a time, and its outcome is that of every request that was sent before it finished: `true` sends each of them once more with fresh headers, `false` hands each its 401, a throw fails each with that error. A request is repeated at most once. An abort ends a request's wait for the call at once.
  - **A download's `fileName` has no path:** it is the last path segment of what `Content-Disposition` says (`../../x` is `x`). Its `size` is `undefined` for a response with a `Content-Encoding`, whose `Content-Length` counts the compressed bytes.
  - **Your own adapter keeps working.** The contract in `runtime/http-adapter.ts` only gained two optional members (below), and nothing imports the shipped adapter unless you do. The quickstart shows an adapter for another HTTP library.
  - The sample frontends use it and lost their own adapters.
- `typescript`, `vue`, `react`: every generated REST method takes `options?: RequestOptions` as its last parameter, and `options.signal` aborts the request: `orders.list(20, undefined, { signal })`. An action parameter that is itself called `options` keeps its name; the generated one is then `__options`. (#219)
  - **The adapter contract grew by two optional members:** `HttpRequest.signal`, which an adapter passes to its HTTP library, and `HttpResponse.body`, the response as a stream. An adapter without them still compiles: its requests cannot be aborted, and a download's `stream()` is the stream of its `Blob`.

## [1.0.0-alpha.8] - 2026-11-24

### BREAKING
- All targets (bug fix with a behavior change): a type is generated only when something that is generated for the target references it, or when it is included explicitly. The type graph started from every action and hub method before any filter ran, so the types of what a target leaves out were generated all the same, and took part in the name-collision check: generation could fail for a collision with a type no signature names. (#176)
  - **What can disappear**, unless something else in the client uses it. A backend without any filter can be affected too:
    - the types only an excluded controller or hub uses, or only an action or hub method under `[ClientExclude]`;
    - the types only a parameter uses that no client sends: a server-only one (`[FromServices]`, …) or a header parameter (`[FromHeader]`);
    - the types only a public controller method without an HTTP verb attribute uses;
    - the item type of a hub method that is left out because it returns a stream (`SW3002`), and of a stream parameter (`SW3003`);
    - the body type of a global arm (ADR 0032) for a consumer that has no REST operation at all;
    - every type only those types reference.
  - **Code that used one of these types** from `schema.ts` / `Contracts` (a hand-written client for an excluded controller, a raw `connection.stream<Item>(…)` call) no longer compiles.
  - **To get a type back,** include it explicitly: `[ClientInclude]` on the type (for every consumer or the targets it names), or an entry in the target's `include` list that is the type's full name without a wildcard. Such a type is generated as before, when some action or hub method of the backend uses it. Its filter reason in the model is `Attribute:ClientInclude` or the new `Config:IncludeByName`.
  - **An `include` pattern with a wildcard keeps nothing by itself:** it says what may be generated. A target with `include: ["MyCompany.**"]` and an excluded controller loses that controller's types like any other target.
  - **Per target:** what one consumer excludes, another may still reference.
  - **Warnings about a type that is not generated are no longer reported.** A warnings baseline that lists one prints the "no longer occurs" line for it; remove the entry.
  - `typescript`, `vue`, `react`: `rest-client.ts` no longer imports the type of a header parameter, which no method names (TS6196 under `noUnusedLocals`).
  - Unchanged: well-known types (ADR 0016), the body type of a global arm while the consumer has an operation, and a type a generated type still declares a member of, such as a query object's member that is not sent.
- All targets (bug fix with a behavior change): an action that returns `IActionResult`, `ActionResult` or `IResult` and declares a success response with an annotation no longer has a 200 arm that nothing declares (ADR 0019). `[ProducesResponseType<Order>(201)]` on such an action gave the client a 201 arm and a 200 arm without a body, which the action never answers. The 200 arm is gone: code that handled it (`case 200`, `OrdersCreateResult.Ok`) no longer compiles and can be deleted, and an operation left with one arm returns its value directly instead of a result. When the annotations name error statuses only, the 200 arm and warning `SW2006` stay. (#197)
- All targets (bug fix with a behavior change): a `JsonHttpResult<T>` (`TypedResults.Json(value, statusCode: …)`) is no longer read as a 200 response (ADR 0019). Its status is only known at run time, like that of a `ProblemHttpResult`. (#196)
  - `Results<Ok<Session>, JsonHttpResult<LoginProblem>>` typed the 200 arm `Session | LoginProblem` (`JsonElement` in .NET), with warning `SW2004`. The 200 arm is `Session` again.
  - When an annotation names the same type, `[ProducesResponseType<LoginProblem>(401)]`, the type is the body of that status only.
  - Without such an annotation the type is not part of the result, its responses arrive in the catch-all arm, and warning `SW2001` says so. `SW2001` was worded for `ProblemHttpResult` and now covers both; the status argument at the call site is not read.
  - **An action that returns `JsonHttpResult<T>` for a plain 200** has to say so: return `Ok<T>`, or annotate `[ProducesResponseType<T>(200)]`. Until then its client method returns nothing.
  - A return type with runtime statuses only (`JsonHttpResult<T>`, `ProblemHttpResult`) keeps its 200 arm without a body only until an annotation declares a success status, like an untyped result (#197).
  - `SignWeave.Core`: `DiagnosticCatalog.ProblemHttpResultStatus` is renamed to `RuntimeStatusResult`.
- All targets (bug fix with a behavior change): a controller action that returns `void`, `Task` or `ValueTask` has a 200 arm without a body instead of a 204 arm (ADR 0013). MVC answers such an action with 200; 204 is what `NoContent()` answers. An operation with that arm alone is unchanged: its method returns nothing and accepts any success. Next to a second arm, typically the 401 derived from `[Authorize]`, every successful call arrived in the catch-all arm (`unexpected: true`, `Unexpected`). There `{ status: 204 }` becomes `{ status: 200 }` and the case `NoContent` becomes `Ok`, so code that handled the 204 arm, which never occurred, no longer compiles. (#213)
- All targets: an error body the backend declares once for the whole API is typed in every operation (ADR 0032). It is breaking for a backend that already has such a declaration: its operations change with the upgrade. (#194)
  - **The declaration is ASP.NET Core's own:** a response type among MVC's global filters, `AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)))`, also the generic attribute and `AddControllersWithViews`, `AddMvc`, `AddMvcOptions`, `Configure<MvcOptions>`. SignWeave detects it in the source, as it detects the JSON options. ApiExplorer reports it for every action, so an OpenAPI document sees the same.
  - **Every operation gets a global arm** for each declared status. With one, every operation returns a status-discriminated result, never a bare value: an operation that returned `Promise<Order>` / `Task<Order>` and threw on an error status now returns a result.
  - **A global 401 or 403 adds no arm.** It gives its body to the arm authorization derives (ADR 0018), which had none: `{ status: 401 }` becomes `{ status: 401; body?: ErrorInfo }`, `Unauthorized` becomes `Unauthorized(ErrorInfo? Value)`. An anonymous operation gets neither.
  - **An arm the action declares itself wins** for its status, through its return type or an annotation on the action or the controller. Nothing is merged. One exception: an empty 401 or 403 of the action (`UnauthorizedHttpResult`, `ForbidHttpResult`) shares the arm of the middleware's, which has the global body.
  - **Error statuses only:** a global arm is declared for 400 to 599. A global response type for another status is not applied and is reported (`SW2009`; in the config key `SW5002`).
  - **A global 400 claims every 400 of an operation.** The automatic validation response of `[ApiController]` is a `ValidationProblemDetails` and is then read as the global type. A backend that keeps that response should give it the same type (`ApiBehaviorOptions.InvalidModelStateResponseFactory`) or leave 400 out of the global declaration until #214.
  - **`signweave.yaml`:** the new key `responses.global` declares the same, a type by its full name and its statuses, for a backend where detection cannot see it. When present it replaces detection. A generic type cannot be named (`SW5004`).
  - The type is generated although no action names it. In a TypeScript target it must not be named `ApiError`, which is the runtime's own name (#54).
- All targets: settings in `Program.cs` that change what every action answers are detected (ADR 0032). It is breaking for a backend that has one of them: its operations change with the upgrade. (#53)
  - **`AddProblemDetails()` with `UseStatusCodePages()`:** every error arm (4xx, 5xx) without a body, an action's own and a derived one alike, has an optional `ProblemDetails` body. `{ status: 404 }` becomes `{ status: 404; body?: ProblemDetails }`, and `NotFound` becomes `NotFound(ProblemDetails? Value)`. An arm from a global declaration (#194) stays as declared.
  - **A fallback policy** (`AddAuthorization(o => o.FallbackPolicy = …)`, `AddAuthorizationBuilder().SetFallbackPolicy(…)`): the operations without authorization metadata of their own get the derived arms. They return a status-discriminated result instead of a bare value, like operations under `[Authorize]`.
  - **`MapControllers().RequireAuthorization(…)`:** every operation gets the derived arms, next to its own attributes. With a policy, an operation under a plain `[Authorize]` gains a 403 arm.
  - **401 only** when the policy recognisably requires an authenticated user and nothing else; otherwise 401 and 403. `[AllowAnonymous]` still wins.
  - **`signweave.yaml`:** `responses.emptyErrorBody` (`problemDetails`, `none`), `responses.fallbackAuthorization` and `responses.controllerAuthorization` (`none`, `authenticated`, `policy`) declare the same and replace the detection of their setting.
  - A setting that is found but cannot be read is warning `SW2009` and changes nothing: a policy built elsewhere, controllers mapped on a route group from another method, and status code pages with a handler, a format or another path of their own next to `AddProblemDetails()`. **A backend with `AddProblemDetails()` and `UseStatusCodePagesWithReExecute` (or `WithRedirects`, or a custom handler) therefore gets a new warning** with this version, which fails a run with `--warnings-as-errors` or a warnings baseline until `responses.emptyErrorBody` is set or the warning is accepted.
  - `RequireAuthorization` on a route group the controllers are mapped on (`app.MapGroup("api").RequireAuthorization().MapControllers()`) is read like the call on the controllers.

### Added
- `vue`, `react` targets: the target option `restWrappers: false` leaves the REST composables (`composables/use<Resource>Client.ts`) and REST hooks (`hooks/use<Resource>Client.ts`) out, for projects that create their REST clients elsewhere, for example in stores. The hub composables and hub hooks are still generated. The default is `true`, and without the option the output is unchanged. The wrapper files of an earlier run are deleted by the next one (ADR 0024). An unknown option on a `vue` or `react` target now names `restWrappers` instead of saying that the adapter takes no options. See "Target options" in the quickstart and the amendment of ADR 0022. (#201)
- CLI: `generate --check` tells whether the generated code on disk is up to date, for CI when the generated files are committed. It generates as usual, writes nothing, and exits with 1 when a file would change (`changed`), is not there (`missing`), or is listed in `.signweave-manifest.json` and no longer generated (`stale`); each such file is one line of output. Another tool version and CRLF line endings on disk are differences, and the output says when they are the only ones. The warnings policy applies as in a normal run; `--check` with `--update-warnings-baseline` is refused. See "Is the committed client up to date?" in the quickstart and the amendment of ADR 0024. (#198)
- Warning `SW2007` for a member of an object bound with `[FromQuery]` that a client cannot send as a query value: a collection of objects, a dictionary, an object that contains itself, a type without a known text, a struct (model binding does not bind one), an object model binding cannot create (a record with several constructors that have parameters, a class without a constructor without parameters), or a member with a binding source of its own such as `[FromHeader]`. The member is left out of the request, and the warning names the operation and the member. A struct or an object that cannot be created as the `[FromQuery]` parameter itself is reported too: the action fails for it, and nothing is sent. A run with `--warnings-as-errors` or a warnings baseline fails on it until the member is changed, marked `[BindNever]`, or the warning is accepted in the baseline. (#29)
- Warning `SW2008` for a parameter whose value cannot reach the action as its own: a route value under a name no placeholder of the route has, or the second of two parameters that read one query key or one route value (model binding gives both the first one's value). Such a parameter is no longer a parameter of the client method, unless the route needs it to fill a placeholder. A run with `--warnings-as-errors` or a warnings baseline fails on it until the names are fixed or the warning is accepted in the baseline. (#209)
- Warning `SW2009` for an app-wide response setting that is found in the source but cannot be read, such as a global response type whose status is not a constant. It is not applied; the warning names the `signweave.yaml` key that declares the same. (#194)
- Warning `SW5004` for a type named in `signweave.yaml` (`responses.global[].type`) that the backend does not have. (#194)
- All targets: the catch-all arm has the JSON of a JSON response (ADR 0020). A response whose status the operation does not declare was handed over as text only, also when the server had sent `application/json`, so the caller had to parse it again without knowing whether that was worth trying. (#195)
  - `typescript`, `vue`, `react`: the arm is `{ status: number; body: string; json?: unknown; unexpected: true }`. `json` is set when the response's content type is JSON (`application/json` or a `+json` type) and the text parses, and absent otherwise. `runtime/http-adapter.ts` gains `readUnexpected`, which the generated code calls.
  - `dotnet`: the `Unexpected` case gains `JsonElement? Json`, `null` under the same conditions. It is a member next to the positional `Status` and `Body`, so the constructor and the deconstruction are unchanged, and two values are equal when their status and body text are, as before.
  - `body` / `Body` is the response's text as before. Nothing that compiled against the arm stops compiling.

### Fixed
- All targets: an operation that binds an object from the query (`[FromQuery] ItemFilter filter`) can be called (ADR 0031). The TypeScript clients sent `?filter=[object Object]` and the .NET client the record's `ToString()`. The object stays one parameter of the client method, and the client now sends it member by member, as ASP.NET Core's model binding reads it. (#29)
  - A key is the C# property name, or the explicit name on the property (`[FromQuery(Name = …)]`, `[BindProperty(Name = …)]`, `[ModelBinder(Name = …)]`), not the JSON wire name. On a positional record the name is read from the constructor's parameter, as model binding reads it; a name on the property alone (`[property: FromQuery(…)]`) is not a key. A nested object is sent with dot notation (`Sort.Field=name`), a collection of values as a repeated key.
  - A value is written in the form model binding reads: an enum by its C# member name, a member that is `null` or `undefined` not at all. A `byte[]` member is one Base64 value; TypeScript, where it is a `number[]`, encodes it with the global `btoa` (browsers, Node.js 16 and later) and refuses an element that is no byte with a `RangeError`. A plain `byte[]` query parameter is still sent one value per byte from TypeScript (#171).
  - The keys get the parameter's name as prefix (`filter.Page=1`) only where the query would be read wrongly without it: the parameter has an explicit name, two parameters of the action have the same key, or a key is the parameter's name. A key the binder reads for a member that is not sent counts too.
  - A value in a property without a public setter is not sent, nor is a property with `[BindNever]`: the binder does not read them.
  - A member a client cannot send as a query value is left out with the new warning `SW2007`.
  - Only an object under an explicit `[FromQuery]` is sent this way.
- All targets: a parameter with an explicit binder name is sent under that name (ADR 0029). For `[FromQuery(Name = "q")] string term` the clients sent `?term=…`, which model binding does not read, so the action got no value, or answered 400 for a required one. For `[FromRoute(Name = "id")] int orderId` the placeholder `{id}` stayed in the request path as written. The parameter keeps its C# name in the client method. (#209)
  - `[ModelBinder(Name = …)]` names no source, so the value is sent where the framework reads it: under `[ApiController]` the parameter's own name decides between route and query, in a plain controller the explicit name is looked up in the route first.
  - A placeholder no path parameter fills takes the value of a query parameter of its name, besides the query (`a/7?id=7`), so a request never carries `{id}` as written where a value is at hand.
  - A key is escaped wherever it is written into generated code. `[FromQuery(Name = "a\"b")]` made `rest-client.ts` a syntax error.
  - Two parameters that read one key no longer make `rest-client.ts` fail to compile; see `SW2008`.
- `typescript`, `vue`, `react` targets: an enum in a path, a query or a form is sent by its C# member name, as the .NET client sends it in a path and a query (ADR 0029). It was sent by its JSON wire name, which ASP.NET Core's model binding does not read: with snake_case or kebab-case enum naming, or a `[JsonStringEnumMemberName]`, the request was answered with 400, or with 404 for a route with a constraint. You still pass the wire name; `rest-client.ts` now has a lookup to the member name for each enum it writes into a request. An enum the server writes as a number is sent as that number, as before. (#163)
- All targets: an enum behind a route constraint is sent in the form that matches the route (ADR 0029). The generator evaluates the built-in constraints, `regex` included, for the enum's own numbers and names. Where only the numbers pass (`status/{status:int}`, `{status:range(0,9)}`, `{status:regex(^[[0-9]]+$)}`) the number is sent; the .NET client sent the member name there, which was answered with 404. Where only the names pass (`{status:alpha}`, `{status:minlength(2)}`) the member name is sent, also from TypeScript for an enum the server writes as a number, which was sent as its number and answered with 404. Where the constraints do not decide, or a constraint is the application's own, nothing changes. (#163)

## [1.0.0-alpha.7] - 2026-11-24

### Added
- Warning `SW2006` for an action that returns `IActionResult`, `ActionResult` or `IResult` and declares no success response. The client expected status 200 without a body for it and still does, but what the action really writes (a body, a file, a 204) was lost without a word. The warning names the operation and the ways to declare the response. A run with `--warnings-as-errors` or a warnings baseline fails on it until the response is declared or the warning is accepted in the baseline. (#192)

### Fixed
- The second design-time build that tells a build warning from an error (`SW9001`, #150) no longer inherits the MSBuild variables of the SDK the tool itself loaded. On a machine where `dotnet` resolves a newer SDK than that one, for example .NET 11 next to .NET 10 without a `global.json`, the two could disagree: the build of a project then failed without logging an error, and a plain build warning was reported as `SW9001`. (#169)
- CLI: `--update-warnings-baseline` together with `--warnings-as-errors` wrote the baseline and then failed the run, because the warnings it had just written were not accepted. Now the run generates and exits with 0. (#178)
- `SW1001` (no JSON registration found) is reported only for a surface the project has. A backend with controllers and no hub got it for SignalR, where it has no effect, and `--warnings-as-errors` then failed the run. (#191)
- `SignWeave.Roslyn`, and with it `SignWeave.Cli` and `SignWeave.Build`, depend on `System.Security.Cryptography.Xml` 10.0.15 instead of 10.0.10. Versions up to 10.0.12 of it and of `System.Security.Cryptography.Pkcs`, which it brings in, have known denial-of-service vulnerabilities (GHSA-7hqp-7c5m-4vq6, GHSA-c399-9853-6jmj, GHSA-r955-8q5j-3h83, GHSA-846f-f764-76mx, GHSA-2fmv-rv2c-59x7). `SignWeave.Roslyn` now references `System.Security.Cryptography.Pkcs` 10.0.15 itself, because a project that uses the ASP.NET Core shared framework otherwise got version 8.0.0. The solution could not be restored from source any more, because NuGet reports the vulnerabilities as errors. (#188)
- Samples and tests: the ASP.NET Core packages are at 10.0.15 instead of 10.0.9 (`Microsoft.AspNetCore.SignalR.Common` up to 10.0.12 has a known denial-of-service vulnerability, GHSA-334f-vvp4-7g6p), and `System.IdentityModel.Tokens.Jwt` is at 8.19.2, which they need. No package changes by this. (#188)

## [1.0.0-alpha.6] - 2026-10-11

### BREAKING
- All targets (bug fix with a behavior change): a path value that can never be a route value is refused before the request (ADR 0030). (#160)
  - A value of exactly `.` or `..` was resolved by the URL parser instead of being sent, and an empty value left an empty segment: `get("..")` requested the parent route, `delete(".")` and `delete("")` the collection route.
  - Refused are `.` and `..` as a whole segment, also as one segment of a catch-all value, and no value at all (`null`, `undefined`, empty) for a segment the route needs.
  - **A segment can be left out only at the end of the path.** Without a value for `x`, `mid/{x?}/tail` requested `mid/tail` and `def/{x=1}/tail` requested `def/tail`, which are other routes. `x` now needs a value, and of several optional segments at the end an earlier one needs a value when a later one has one.
  - **A catch-all value that starts the path** (`{**rest}` without a prefix) must not start with `/`. `/x` left the path of the base address, and `//host/x` named another host, which then got the request with its headers.
  - TypeScript throws a `RangeError`, .NET an `ArgumentException` that names the parameter. Nothing is sent.
  - For an optional segment an empty string now leaves the segment out, like `null`: `/things/opt` instead of `/things/opt/`.
  - `typescript`, `vue`, `react`: `runtime/http-adapter.ts` gains `pathSegment`, `pathPart`, `pathRest` and `hasPathValue`, which every path value goes through. A hand-written `HttpAdapter` is not affected.
  - `dotnet`: the text of a `Guid`, a number, a date or an enum cannot be such a value and is written as before. Every other value is checked (`string`, `Uri`, `byte[]`, `object`, a type without a known text), and so is `null` for a segment the route needs, whatever its type.
- `typescript`, `vue`, `react` targets (bug fix with a behavior change): a property name and an enum member's wire name are the ones System.Text.Json writes. (#126)
  - The naming policies were simplified copies: camelCase lowered only the first letter, the separator policies put a separator before every capital. Now they are ports of System.Text.Json's own algorithms, in which a run of capitals is one word.
  - A name that starts with or contains an acronym changes: under camelCase `IPAddress` is `ipAddress` (was `iPAddress`) and `URLs` is `urLs` (was `uRLs`); under snake_case `HTTPResponse` is `http_response` (was `h_t_t_p_response`). The old names were never on the wire, so code that read them got `undefined`.
  - Names without a run of capitals (`Id`, `OrderId`, `CreatedAt`) are unchanged.
  - `dotnet` target: only the wire name the client writes out for an enum member changes, in the same way. Property names were already right, because the client applies the policy at run time.
  - The algorithms come from dotnet/runtime. Their license is in `THIRD-PARTY-NOTICES.md`, which every package now contains.
- All targets (bug fix with a behavior change): a hub method that returns a stream is left out of the client, with the new warning `SW3002`. (#65)
  - A hub method that returns a stream (`IAsyncEnumerable<T>`, `ChannelReader<T>`) was generated like a method that returns one value, with the stream as the any-type and warning `SW4002`. It could not be called that way: the server answered `The client attempted to invoke the streaming 'Counter' method with a non-streaming invocation`.
  - The method is no longer generated; the hub's other methods are. Call it on a SignalR connection (`connection.stream(...)`, `StreamAsync<T>`); the quickstart has an example. The Vue composable, the React hook and the .NET façade do not hand out their connection, so with those it takes a connection of your own.
  - **A method that takes a stream** stays as it was: generated, with the stream parameter untyped (`unknown`, `object`), for a caller who passes a `signalR.Subject` or an `IAsyncEnumerable<T>`. Its warning is now `SW3003` instead of `SW4002`.
  - Which types are streams follows SignalR's own rule. Typed streaming comes later (#80).

### Changed
- Packages are published to the GitHub Packages registry of the `SignWeave/signweave` repository instead of nuget.org while the project is in alpha: a version there can be withdrawn, one on nuget.org cannot. Installing needs the package source and a token; see "Getting the packages" in `docs/quickstart.md`.

### Fixed
- All targets: an `IAsyncEnumerable<T>` is a list wherever a contract has one, such as the result of a REST action or a member of a DTO: `T[]` in TypeScript, `IEnumerable<T>` in .NET. ASP.NET Core writes it as a JSON array. Before, it was the any-type (`unknown`, `object`) with warning `SW4002`. (#59)
- `dotnet` target: the REST client compiles for every parameter name and every parameter type (ADR 0029). (#159, #32)
  - **Names:** a parameter named like something a generated method declares itself no longer collides with it (CS0136, CS0841, CS0100). That covers `query`, `url`, `request`, `response`, `content`, `stream`, `ct`, `body` and `form`: the generated name steps aside (`__query`, `__ct`), as `path` has done since 1.0.0-alpha.5. A parameter that is a C# keyword is written with an `@`.
  - **Types:** a `Guid` in the query, a required enum or other value type in the path or the query, and `Uri`, `TimeSpan`, `byte[]` and `object` parameters generated code that did not compile.
  - **One table** now gives a value's text for a path segment, a query value and an element of a query collection. On the wire that changes four things:
    - `DateTime` and `DateTimeOffset` are sent in the round-trip format, e.g. `2026-10-10T12:30:15.1234567Z`. Before, fractions of a second were lost, and a `DateTime` lost its UTC marker.
    - A `DateOnly` is sent as `2026-10-10`. Before, it was `10/10/2026`, which as a path value matched no route because of its `/`.
    - A `TimeOnly` keeps its seconds and their fractions.
    - A `byte[]` query parameter is one Base64 value, which model binding reads. Before, it was one pair per byte, which it does not.
  - A client that compiled before is generated as before, apart from these values.
- `typescript`, `vue`, `react` targets: the REST client compiles for every parameter name. (#162)
  - A parameter named `response`, `body` or `form` no longer collides with the method's own name; that one steps aside (`__response`). A parameter named `adapter` no longer hides the adapter.
  - A parameter that TypeScript reserves (`delete`, `function`, `default`, `class`, …) gets a trailing underscore in the signature (`delete_`). So does one named like a global or an import the method calls (`String`, `JSON`, `FormData`, `undefined`, `ApiError`, …), which it would hide. The query key and the path stay as they were, and callers pass arguments by position.
- `react` target: the hub hook builds its connection with `withAutomaticReconnect()`, like the Vue composable and the .NET client. Without it SignalR never raised `onreconnecting` or `onreconnected`, so the hook's `state` never became `Reconnecting`, and a dropped connection went to `Disconnected` and stayed there. It now reconnects with SignalR's default policy. (#68)
- `vue`, `react` targets: the hub composable and the hub hook compile under TypeScript's `exactOptionalPropertyTypes`. They passed `accessTokenFactory: options.accessTokenFactory` to SignalR, which is an explicit `undefined` when the option is not set (TS2769). The option is now left out. (#51)
- All targets: generated files have LF line endings on every operating system. On Windows a file mixed CRLF (written by the emitters) with LF (from the templates), so the same backend gave different bytes on Windows and on Linux. On Windows the files that contained CRLF change once. (#161)

## [1.0.0-alpha.5] - 2026-10-10

### BREAKING
- `typescript`, `vue`, `react` targets (bug fix with a behavior change): path parameters are percent-encoded with `encodeURIComponent`. (#152)
  - Previously a value was inserted as it was: `../../me` reached another route, `x?y=1` added a query string, and a `%` or a space broke the request.
  - GUIDs, numbers and plain ids give the same URL as before.
  - Callers that encoded a value themselves must stop, or it is encoded twice.
  - The .NET target already encoded path parameters with `Uri.EscapeDataString`; its output is unchanged.
- `typescript`, `vue`, `react` targets: the body of a declared error arm is optional, and reading it never throws (ADR 0027). (#151)
  - A multi-status arm with a status outside 2xx changes from `{ status: 404; body: ProblemDetails }` to `{ status: 404; body?: ProblemDetails }`. Code that read `r.body.title` no longer compiles under `strictNullChecks`; use `r.body?.title`.
  - Previously the client parsed every such body with `JSON.parse`. When a proxy or CDN answered the status with plain text, HTML or nothing, that threw a `SyntaxError` and the caller never saw the status.
  - The body is now parsed only when the response's `Content-Type` is JSON (`application/json` or a `+json` type) or absent. It is left out when the content type is something else, the body is empty, or it isn't valid JSON.
  - `runtime/http-adapter.ts` gains the helper `tryReadJson`. An `HttpAdapter` has to report the response's real `Content-Type` through `headers.get`, or `null`.
  - 2xx arms and single-response operations are unchanged: a 2xx response that isn't the declared JSON still throws.
- `dotnet` target: the value of a declared error case is nullable, and reading it never throws (ADR 0027). (#154)
  - A case with a status outside 2xx changes from `NotFound(ProblemDetails Value)` to `NotFound(ProblemDetails? Value)`; a value-type body becomes `int?`. Code that read `notFound.Value.Title` gets a nullable warning (CS8602); use `notFound.Value?.Title`.
  - Previously the client deserialized every such body. When a proxy or CDN answered the status with plain text, HTML or nothing, that threw a `JsonException` and the caller never saw the status.
  - The value is now read only when the response's content type is JSON (`application/json` or a `+json` type) or absent. It is `null` when the content type is something else, the body is empty, or it isn't valid JSON.
  - 2xx cases and single-response operations are unchanged.
- All targets (bug fix with a behavior change): route placeholders are read in one place and understood in every form (ADR 0028). Affected operations change their signature or their URL; until now they could not reach their action. (#153)
  - **Catch-all** (`{*path}`, `{**path}`): the parameter is a path parameter again. Its value is sent as the rest of the path: each segment is percent-encoded and the `/` between them stay, so `docs/a b.txt` becomes `docs/a%20b.txt`. Previously the placeholder stayed in the path as written, and the value went into the query.
  - **Optional** (`{id?}`) and **default-valued** (`{page=1}`): the segment is left out when the caller passes no value, and sent encoded otherwise. A parameter the caller cannot leave out (not nullable, no default value) is always sent. Previously the placeholder stayed in the path as written; an optional value was dropped, and the .NET client did not compile.
  - **Controller prefix:** a placeholder in the controller's `[Route]` is a path parameter. Previously it stayed in the path as written, and the parameter went into the query.
  - **Case:** a placeholder matches its parameter without regard to case, as in ASP.NET Core (`{OrderId}` and `orderId`). Previously such a parameter went into the query.
  - **Order:** an optional route parameter follows the required parameters and the body in the client method's signature.
  - `.NET`: the method's own `path` local is named `__path` when a parameter is called `path`; otherwise the generated code is the same as before for `{name}` and `{name:constraint}`.

### Fixed
- CLI and MSBuild: `SW9001` is reported only when a project's design-time build has an MSBuild error, or the project can't be opened. Previously every MSBuild *warning* of a loaded project was reported as `SW9001` as well, such as a NuGet audit finding (`NU190x`), `NU1510` or `NU1702`: MSBuildWorkspace reports warnings and errors in the same words. A run gated by `--warnings-as-errors` or a baseline then failed for a reason that had nothing to do with the client. (#150)
  - To tell the two apart, SignWeave runs the design-time build of such a project once more with `dotnet msbuild`. That takes about a second per project, and only when MSBuildWorkspace reported something for it.
  - Build warnings get no SignWeave code and are not reported at all; they are in your build output.
  - A baseline entry `SW9001 <project>` that stood for a build warning no longer occurs. The CLI names it as stale; remove it.
- CLI and MSBuild: no `SW9002` for a project reference to a library without a reference assembly (`netstandard2.0`, `netstandard2.1`, .NET Framework, or `ProduceReferenceAssembly=false`). The reference was always loaded correctly, and the warning appeared whether or not the library was built. (#149)
  - The workaround `<ProduceReferenceAssembly>true</ProduceReferenceAssembly>` in such a library is no longer needed.
  - A baseline entry `SW9002 <library>.csproj` for such a library no longer occurs; remove it.
  - The warning stays for a multi-targeted library without a reference assembly, where the loaded target can be the wrong one.

## [1.0.0-alpha.4] - 2026-10-01

### BREAKING
- `typescript`, `vue`, `react` targets: the `HttpAdapter` contract reads bodies lazily (ADR 0026).
  - `HttpResponse` is now `{ status, headers.get(name), text(), blob() }`, a structural subset of the fetch API's `Response`. A fetch-based adapter returns the `fetch(...)` response as it is.
  - Adapters that built `{ status, body }` no longer compile; return the response instead (see the quickstart section "The TypeScript `HttpAdapter`").
  - `HttpRequest.body` is `string | FormData`. A `FormData` body must be passed on without a `Content-Type` header.
  - The generated client reads each body once: `text()` for JSON, `blob()` for files. (#115)
- All targets: only an explicit list of parameters is server-only (ADR 0026). The list is `CancellationToken`, `HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, `HubCallerContext`, `[FromServices]` and `[FromKeyedServices]`. Previously every parameter of a `Microsoft.AspNetCore.*` type vanished silently; any other such parameter now appears in the client, as the any-type with `SW4002` when it has no client counterpart. (#132)

### Added
- All targets: file downloads (ADR 0026). Actions that answer with a file are generated again instead of being left out with `SW2002`, which is retired. That covers `TypedResults.File`/`Stream`, an MVC `FileResult`, a returned `Stream`, also as a `Results<…>` or `ActionResult<T>` arm or an annotated type. (#115)
  - TypeScript returns a `Blob`, which is a `File` named by `Content-Disposition` when the response has one. A cross-origin frontend can read the name only if the backend exposes the header (`WithExposedHeaders("Content-Disposition")`).
  - .NET returns a `FileResponse` (`Content` stream, `ContentType`, `FileName`, `Length`). The response is read as soon as its headers arrive, and the caller disposes it. A file arm in a multi-status union is `Ok(FileResponse Value)`.
  - Content types come from `[ProducesResponseType(…, "image/png")]` or `[Produces]`; the default is `application/octet-stream`.
  - Once a client has downloads, `Blob` (TypeScript) and `FileResponse` (.NET) are reserved names in REST signatures (#54).
- All targets: form uploads (ADR 0026). Actions that bind form data are generated again instead of being left out with `SW2003`, which is retired. They send `multipart/form-data`. That covers `IFormFile`, `IFormFileCollection` or a collection of `IFormFile`, `[FromForm]` values, a DTO under `[FromForm]` or with `IFormFile` members, and `IFormCollection`. (#132)
  - The client method takes one `form` argument: in TypeScript an object with one member per form key (files as `Blob`/`File`), in .NET a generated `<Resource><Action>Form` record (files as `FileUpload`).
  - The whole form (`IFormCollection`) is a `FormData` or a `MultipartFormDataContent`.
  - A DTO member that is an object or a collection of objects is left out of the form with the new warning `SW2005`.
  - `FormData` (TypeScript) and `FileUpload` (.NET) are reserved names in REST signatures of a client with forms.

### Fixed
- `typescript`, `vue`, `react` targets: `runtime/http-adapter.ts` compiles under TypeScript's `erasableSyntaxOnly`, which current Vite templates enable. `ApiError` declared its fields as constructor parameter properties (TS1294).

## [1.0.0-alpha.3] - 2026-10-01

### BREAKING
- `signweave.yaml`: a target is a consumer of an adapter (ADR 0022). A target whose `name` isn't an adapter id now needs `adapter:`. `adapter` must be an adapter id (`typescript`, `vue`, `react`, `dotnet`), so assembly names such as `SignWeave.Generators.TypeScript` are rejected. A target named after an adapter can't use another adapter. Previously `adapter` was ignored, and a target named e.g. `web` was accepted but could never be generated. (#122)
- CLI: without `--target`, a `--config` that lists targets generates those consumers instead of `typescript` into `./generated`.
  - With one target configured, that target is generated, into its `output` or `./generated`.
  - With several, each is generated into its `output`. A target without `output` is an error, and so is `--out`.
  - Scripts that relied on the implicit `--target typescript` while the config lists other targets must pass `--target typescript`. (#122)
- `SignWeave.Build`: the `OutputDir` metadata defaults to empty. The task then writes to the consumer's `output` from `Config`, else `$(MSBuildProjectDirectory)\generated` as before. Targets that read `%(SignWeaveBackend.OutputDir)` without setting it now get an empty value. (#122)
- `SignWeave.Config` API: `FilterResolver.Resolve` takes an optional `adapter` parameter, which breaks binary compatibility for compiled callers. (#122)
- All targets: enum wire formats follow System.Text.Json's converter precedence (ADR 0023). Previously these enums were typed as integers while the wire carried strings (TS comparisons were always false, and .NET threw `JsonException`); they are now strings, and fields with a property-level converter change their TypeScript type. (#117)
  - **Type level:** with no converter in the options, an enum's own `[JsonConverter(typeof(JsonStringEnumConverter))]` / `JsonStringEnumConverter<T>` makes it a string enum, and `JsonNumberEnumConverter<T>` makes it numeric. A converter subclass passes its `base(JsonNamingPolicy.X)` policy; if that can't be read, names are taken as written with warning `SW4003`.
  - **Property level:** a `[JsonConverter]` on a property overrides the format at that field. TypeScript types the field as the literal union of the values on the wire; .NET mirrors the attribute.
  - **Member names:** `[JsonStringEnumMemberName]` sets a member's wire name and wins over a naming policy.
  - **.NET project:** the generated project references System.Text.Json 9 for `netstandard2.0`/`net8.0` (and `Microsoft.Bcl.AsyncInterfaces` 9 for `netstandard2.0`) only when it emits `[JsonStringEnumMemberName]`.
- All targets: a controller left without operations for a target, and a hub with neither server nor receiver methods, no longer produce a client (ADR 0024). This happens when everything is filtered out or skipped (file responses, form-bound actions). Previously every generator emitted an empty shell: TS interface and factory, Vue/React wrapper, .NET client class, façade property and hub options, and for hubs a connection with nothing to call. Code that referenced such an empty client no longer compiles; it could call nothing. A hub that only receives events keeps its client. (#118)
- `typescript`, `vue`, `react` targets (bug fix with a behavior change): a single-response operation without a body now throws `ApiError` on a non-2xx status, like the bare-return form already did. That covers `void`/`Task` (204), `IActionResult`/`IResult` (200) and a bare `NoContent`. Previously a 4xx/5xx resolved as if it had succeeded. Callers that relied on that now get an exception. The .NET target already called `EnsureSuccessStatusCode()`. (#50)
- CLI: warnings are printed as `warning SWxxxx: subject: message` (stable code first) instead of `warning: subject: message`. Scripts that parse the old prefix need updating. (#124)
- `SignWeave.Roslyn` API: `ExtractionResult` carries structured `Diagnostics` (`SignWeaveDiagnostic`: code, subject, message); `Warnings` remains as a read-only `subject: message` view. (#124)

### Added
- Warning `SW1002`: controller actions that return `IResult` (`TypedResults.*`, `Results<…>`) write their responses with the HTTP JSON options (`ConfigureHttpJsonOptions`), not with `AddJsonOptions`. When the two lead to other property names or another enum format, the warning names the affected operations, whose responses won't match the client (ADR 0025). The detector now reads `ConfigureHttpJsonOptions` and `Configure`/`PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>`. Previously such a mismatch went unnoticed, e.g. string enums in the client while the server sent numbers. Fix it on the backend by configuring both from one helper. (#138)
- CLI and MSBuild: every run writes `.signweave-manifest.json` into the output folder, listing the generated files (ADR 0024). The next run deletes the files the previous manifest lists but no longer generates, and directories that leaves empty. Previously a renamed or removed client stayed on disk and could break the consumer's build. Files the manifest doesn't list are never touched. The first run into a folder without a manifest deletes nothing, so leftovers from earlier versions have to be deleted once by hand. The CLI prints `deleted <path>` for each deletion. (#125)
- `signweave.yaml`: one config can describe several consumers, also on the same adapter (ADR 0022). (#122)
  - `name` identifies a consumer, `adapter` picks its generator (default: the name), and `output` is its default output folder relative to the config.
  - `--target` and the MSBuild `GeneratorTarget` select a consumer; `--out` / `OutputDir` win over `output`.
  - Without `--target`, the CLI generates every consumer with a single project load and gates their warnings together.
  - In `[ClientInclude/Exclude/Rename]`, a `Targets` string matches a consumer by name, or every consumer of an adapter by the adapter id. Renames resolve consumer, then adapter, then untargeted.
- Warning `SW5003`: a `Targets` string names neither a configured consumer nor an adapter, so it matches nothing. Matching is case-sensitive, and near misses get a "did you mean". Previously `Targets = new[] { "TypeScript" }` was silently ignored. (#122)
- `SignWeave.Roslyn`: `SymbolExtractor.ExtractFromProjectAsync` has an overload that takes several `ExtractionOptions` and loads the project once. (#122)
- `signweave.yaml`: every key is checked against the config model (ADR 0022). An unknown or misspelled key is warning `SW5001`, naming the key path and the nearest known key ("did you mean 'enumNaming'?"). Previously the loader ignored it silently. The known but ineffective keys `sourceProject` and `targets[].extends` are `SW5002` and will be removed in 1.0.0-beta.1. The quickstart no longer shows the non-existent `rename:` key. (#48)
- Every warning has a stable code (`SW1xxx` serialization, `SW2xxx` REST, `SW3xxx` hubs, `SW4xxx` types, `SW5xxx` config, `SW9xxx` project loading) and a machine-independent subject, documented in `docs/diagnostics.md` (ADR 0021). The MSBuild task logs the code, so `MSBuildWarningsAsErrors` / `MSBuildWarningsAsMessages` apply per code. (#124)
- CLI: `--warnings-as-errors` fails the run on any warning (exit 1, nothing written). `--warnings-baseline <file>` accepts the listed warnings (`CODE subject` per line), fails on any other, and reports entries that no longer occur. `--update-warnings-baseline` writes the file. (#124)

### Fixed
- `dotnet` target: XML doc summaries are escaped. A source doc with `&amp;` or `&lt;` produced `/// <summary>` lines with a raw `&` or `<`: compiler warning CS1570, and the summary was cut short in IDEs. (#144)
- All targets: doc summaries keep the content of inline elements at any depth. A `<see cref>` inside `<b>`, `<i>` or `<para>`, as well as `<see langword>`, `<paramref>` and `<typeparamref>`, used to vanish ("discriminated by , not …"). Paragraphs are separated by a space. A cref now reads as a short name (`` `Outcome.Kind` ``, `` `Outcome` ``) instead of a documentation ID with namespace (`` `P:MyApp.Models.Outcome.Kind` ``), which changes the text of affected doc comments. (#144)
- `typescript`, `vue`, `react` targets: a backend without hubs no longer gets a `hub-client.ts` (ADR 0024). The file held only an `@microsoft/signalr` import, so a REST-only consumer without that package failed to type-check (TS2307). The Vue/React hub wrappers were already emitted per hub. A `hub-client.ts` left over from a run before the output manifest (#125) has to be deleted once by hand. The .NET client is unchanged. (#71)
- `SignWeave.Config`: `ConfigLoader.Parse` could throw "Exception during deserialization" when called from several threads at once on first use (a shared YamlDotNet deserializer). It now builds its deserializer per call.
- All targets: a reference to a type that has no definition in the model is reported as warning `SW4002` and falls back to the any-type (TypeScript `unknown`, .NET `object`). Such a type is either outside a target's `include` set or a framework/package type (ADR 0014). The warning names the referencing member, the missing type, and why it is missing. Previously the clients imported or referenced a type that was never emitted and failed to compile (TS2305, CS0246) with exit 0. `System.Text.Json.JsonElement`/`JsonDocument` and the `System.Text.Json.Nodes` types now map to the any-type directly, without a warning. (#45)
- All targets: an action that binds form data is left out of the generated client with warning `SW2003`, which names the form-bound parameters. Form data means an `IFormFile`, `IFormFileCollection` or `IFormCollection` parameter, a collection of `IFormFile`, a `[FromForm]` parameter, or a DTO with `IFormFile` members. Previously the file parameters were silently stripped, `[FromForm]` fields moved to the query string, and DTOs were sent as JSON. The methods compiled (or failed on a dangling `IFormFile`), but returned 400/415, or 200 with no file received. Types used only by such an action are no longer emitted. Real form and multipart support follows later. (#61)
- All targets: an action route template starting with `/` or `~/` is absolute, as in ASP.NET Core attribute routing. It now replaces the controller's `[Route]` prefix instead of being appended to it. `[Route("api/v1")]` + `[HttpPut("/orders/{id}/note")]` used to generate `PUT /api/v1/orders/{id}/note` with no warning; it now generates `PUT /orders/{id}/note`. In the IR, an operation path with a leading `/` is absolute. (#123)

## [1.0.0-alpha.2] - 2026-09-29

### BREAKING
- **Tooling needs .NET 10.** `SignWeave.Cli` and the `SignWeave.Build` task now target `net10.0` (alpha.1: `net8.0`), so consumers need a .NET 10 SDK or runtime to generate clients. All tests and samples moved to `net10.0` as well.
- `dotnet` target: **unified-client façade** (ADR 0012, #6).
  - New `{Project}Client` with `Rest.{Controller}` and `Hubs.{Hub}` groups, and a singleton `services.Add{Project}Client(...)`.
  - New `{Project}ClientOptions`: `BaseAddress`, `AccessTokenProvider`, `ConfigureJson`, `ConfigureHttpClient`, `ConfigureAllHubs`, and per hub `AutoReconnect` (default `true`) and `Configure`.
  - REST bearer auth goes through a generated `BearerTokenDelegatingHandler`.
  - Hub clients connect lazily and idempotently, with `StartAsync`/`StopAsync`/`RestartAsync`, `State`, `ConnectionId` and `OnReconnecting`/`OnReconnected`/`OnClosed` (#1).
  - The public `HubConnection Connection` accessor was removed.
- All targets: **multi-status responses** (ADR 0013, #7).
  - `Results<…>`/`TypedResults` return types are extracted.
  - The TypeScript family returns a status-discriminated union for operations with two or more statuses; .NET returns a sealed-record union.
  - The runtime adapters return non-2xx responses as data instead of throwing.
- All targets: response arms that share a status code are merged into one arm (ADR 0017) instead of keeping only the first.
  - `Results<Ok<A>, Ok<B>>` types the 200 body as `A | B` in TypeScript and as `JsonElement` in .NET, with a generation warning.
  - `Results<NotFound, NotFound<ProblemDetails>>` gives an optional body in either order: TS `body?: ProblemDetails`, .NET `NotFound(ProblemDetails? Value)`. It is parsed only when the response actually has one.
  - Arms are ordered success first, then by ascending status code. IR: `RestResponse` gains `BodyTypes`/`IsBodyOptional`. (#44)
- All targets: REST operations carry 401/403 arms derived from their authorization metadata (ADR 0018).
  - `[Authorize]` and `AuthorizeAttribute` subclasses on the action, controller or base classes add a bodyless 401; a `Policy`, `Roles` or a custom subclass also adds a 403. `[AllowAnonymous]` anywhere wins.
  - Derived arms merge with the handler's own arms of the same status.
  - An authenticated endpoint that returned a bare `T` becomes a status-discriminated result.
  - SignalR hubs are not covered (#46); fallback policies are not detected (#53). (#44)
- `typescript`, `vue`, `react` targets: the catch-all arm of a multi-status result is `{ status: number; body: string; unexpected: true }`, and declared arms carry `unexpected?: false` (ADR 0020). The old catch-all's `status: number` overlapped every declared status, so `if (r.status === 200)` left `r.body` as `T | string`. After ruling out `r.unexpected`, `r.status` narrows to the declared arm. (#98)
- All targets: **JSON defaults follow the ASP.NET framework defaults** (ADR 0015, #7). With no `JsonStringEnumConverter` detected, enums are emitted as numbers; with `AddControllers`/`AddSignalR` present, property names fall back to camelCase.
- `typescript`, `vue`, `react` targets: DTO members that have a default value, or were appended to a positional record, are emitted as optional (`member?: T`), so consumers reading them see `T | undefined`. (#30)
- `dotnet` and TS-family targets: collection-typed query parameters are sent as repeated keys (`?tag=a&tag=b`) instead of a comma-joined value, a wire change. (#28)
- `signweave.yaml` target `options:` are forwarded to the generators and validated when the config loads: unknown keys, non-string values, invalid names, and options on targets whose adapter takes none (`typescript`, `vue`, `react`) now fail generation instead of being silently ignored. (#42)
- `typescript`, `vue`, `react` and `dotnet` targets: generation fails when two emitted names would collide for a target, for example two types, controllers or hubs with the same simple name in different namespaces, or a type named like a generator-owned identifier such as `ApiError`. Previously these went through silently as merged TS interfaces or duplicate C# declarations. The error lists every collision and suggests `[ClientRename]`. (#54)

### Added
- All targets: `ProblemDetails`, `HttpValidationProblemDetails` and `ValidationProblemDetails` are well-known types (ADR 0016).
  - They are emitted whenever the API references them (e.g. `NotFound<ProblemDetails>`), regardless of include/exclude.
  - They have fixed RFC 9457 member names and top-level extension members: a TS index signature, and a .NET `[JsonExtensionData] Extensions`. User subclasses inherit from them.
  - `ValidationProblem` maps to 400 with an `HttpValidationProblemDetails` body instead of no body.
  - `ProblemHttpResult` stays out of the typed result, because its status is only known at runtime; it now produces a generation warning instead of being dropped silently. (#43)
- All targets: `[ProducesResponseType]` (every form, including `<T>`) and `[ProducesErrorResponseType]` on actions, controllers, base classes and the assembly are read with MVC ApiExplorer semantics (ADR 0019).
  - For a status an annotation declares, it replaces the arm from `Results<…>`.
  - An untyped success status takes the declared return type; an untyped error status takes the error response type, which defaults to `ProblemDetails` under `[ApiController]`.
  - This types the statuses of a `ProblemHttpResult` and of untyped `IActionResult` endpoints. (#52)
- `dotnet` target: target options `rootNamespace` (root namespace and csproj/assembly name, default `<Backend>.Client`) and `clientName` (prefix for `<Name>Client`, `<Name>ClientOptions` and `Add<Name>Client()`, default the backend project name) in `signweave.yaml`. The MSBuild integration gains a matching `ClientName` item metadata; `RootNamespace`/`ClientName` metadata wins over the YAML options, and both are validated as C# names. (#42)
- All targets: types from referenced source projects are emitted (ADR 0014, #7, #8).
- All targets: `[controller]` route tokens are resolved, and `signweave.yaml` gains `routeOptions.lowercaseUrls`. (#8)
- `serialization.rest.propertyNaming` override in `signweave.yaml` for the REST naming policy. (#5)
- `serialization.rest.enumNaming` in `signweave.yaml` forces string enum emission with the given naming policy for the REST surface, overriding both detection and the numeric-enum framework default. Previously documented (ADR 0009) but never consumed. (#37)
- All targets: `[Obsolete]` on endpoints and hub methods propagates to C# `[Obsolete]` and TS `@deprecated`. (#33)
- Build-time warning for a `CancellationToken` parameter on a non-streaming hub method. (#22)
- Samples: `SampleAuthBackend` with the `auth-vue` frontend (JWT, protected hub, token expiry); a multi-status `ItemsController` demonstrating ProblemDetails bodies; `OrderTrackingHub.GetSnapshot`; `SampleBackend.Models` for cross-project DTOs; the Blazor sample migrated to the façade.

### Changed
- Packages are built with deterministic source paths (`/_/…`), so the DLLs and PDBs no longer embed the build machine's absolute paths.
- Releases are built, tested, scanned and published from a pushed tag by GitHub Actions via NuGet Trusted Publishing, instead of from a local machine with a stored API key.
- The generated `.NET` client csproj multi-targets `netstandard2.0;net8.0;net10.0` (the `net8.0` leg is kept for consumers that haven't moved to .NET 10).
- `vue` target: the generated hub composable enables automatic reconnect. (#12)
- Dependency updates: Roslyn 4.14 with aligned `Microsoft.Build.*`, Scriban 7.2.5, ASP.NET Core 10.0.x packages, and `System.Security.Cryptography.Xml` past NU1903. (#14)

### Fixed
- All targets: an operation whose success response is a file is left out of the generated client, with a generation warning. That covers `TypedResults.File`/`Stream`, an MVC `FileResult`, a returned `Stream`, and `[ProducesResponseType(typeof(FileResult), …)]`. Previously the clients referenced the server type `FileResult` and failed to compile (CS0246, TS2305), or read the binary body as JSON. First-class binary responses are tracked in #115.
- `SignWeave.Build` package: the MSBuild task's files and the BuildHost's localized resources are packed at their intended paths. Culture and runtime subfolders were doubled (`BuildHost-netcore/de/de/…`), and packing on Linux produced `tasks/net10.0//…` entries.
- All targets: the `// Generated by SignWeave …` banner carries the package version including its pre-release suffix (e.g. `1.0.0-alpha.2`) instead of the pinned assembly version `1.0.0`. (#55)
- `dotnet` target: a single-response operation whose body is a value type (e.g. `ActionResult<int>`, `Ok<bool>`, a `Guid` or an enum) no longer generates `DeserializeAsync<int>(…) ?? throw …`, which failed to compile (CS0019). (#99)
- All targets: a DTO that inherits from a plain (non-polymorphic) base class keeps the inherited fields. TS-family interfaces include the base chain's fields; the .NET client emits the base as a non-sealed record and forwards its parameters. A base that is excluded for the target, or generic, is flattened with its type arguments substituted. (#92)
- `dotnet` target: DTO members with a server-side `[JsonPropertyName]` override emit `[property: JsonPropertyName("…")]`, so the client's naming policy no longer renames them and their values deserialize. (#93)
- All targets: a DTO member marked `[JsonExtensionData]` is modelled as additional properties (ADR 0016) instead of an ordinary field, matching the wire. A member redeclared on top of a base that already has one, or several on one type, produce a warning. (#49)
- `typescript`, `vue`, `react` and `dotnet` targets: a type-level `[ClientRename]` reaches the generated code (declarations, references, union variants, base types and TS `import type` lists) instead of only the IR. (#54)
- `dotnet` target: a polymorphic union variant whose base record declares its own primary-constructor parameters forwards them through the base constructor call instead of emitting an invalid parameterless call (CS1729); TS-family targets include the inherited field in the variant's interface. (#40)
- `dotnet` target: the backend project name is sanitized before it is used as a C# type/method-name prefix, so a dotted project file name (e.g. `MyCompany.Core.csproj`) no longer produces invalid identifiers. (#36)
- `dotnet` target: compile errors in generated REST clients: required body before optional query params (CS1737, #25), a `body` local collision (CS0136) and `HttpMethod.Patch` on netstandard2.0 (CS0117) (#27).
- `typescript` target: optional REST parameters follow required ones (TS1016). (#11)
- All targets: method-level `[ClientExclude]`/`[ClientInclude]`/`[ClientRename]` are honoured on actions and hub methods. (#9)
- Generated .NET hub client: `DisposeAsync` is atomic and idempotent (#2), with disposal/gate coordination and a `StopAsync` disposed guard.
- `JsonOptionsDetector` traces lambdas and local functions, and falls back to a syntactic-name search when the semantic model can't resolve a helper. (#4)
- Generated clients guard non-2xx responses on bare-return methods and skip null/undefined query parameters. (#13)
- Hub extraction: lifecycle overrides are no longer extracted as server methods, and receiver methods are never treated as streaming.
- A dynamic `StatusCodeHttpResult` is dropped instead of being emitted as status 0; unmapped external types fall back to `unknown`.
- Generated .NET enums carry explicit integer values, and the enum converter attribute is emitted only for string enums.
- TS schema imports include `MapTypeRef` keys, and `onclose` is typed so the output passes `tsc --strict`.

## [1.0.0-alpha.1] - 2026-04-22

### Added
- `SignWeave.Attributes` — opt-in/opt-out attributes (`[ClientInclude]`, `[ClientExclude]`, `[ClientRename]`, `[HubReceiver]`, `[HubSendEvent]`).
- `SignWeave.Core` — intermediate representation (IR) for REST + SignalR models with orthogonal nullability/optionality, first-class polymorphism (`UnionType` + `DiscriminatorStrategy`), and per-target filter metadata.
- `SignWeave.Roslyn` — Roslyn-based extractor producing `Model` from an ASP.NET project, including `NullabilityAnalyzer`, `PolymorphismAnalyzer`, and `JsonOptionsDetector`.
- `SignWeave.Config` — `signweave.yaml` loader + filter precedence (Attribute > Config > Default, per ADR 0004).
- `SignWeave.Generators.TypeScript` — base TypeScript client: `schema.ts`, `rest-client.ts`, `hub-client.ts`, `runtime/http-adapter.ts`. Uses `@microsoft/signalr`.
- `SignWeave.Generators.Vue` — Vue 3 composables layered on the TS client (`composables/use<Resource>Client.ts`, `composables/use<Hub>Hub.ts`).
- `SignWeave.Generators.React` — React 18+ hooks layered on the TS client (`hooks/use<Resource>Client.ts`, `hooks/use<Hub>Hub.ts`).
- `SignWeave.Generators.DotNet` — multi-targeted `netstandard2.0` + `net8.0` C# client with `DateOnly`/`TimeOnly` polyfills for NS2.0.
- `SignWeave.Cli` — `dotnet tool install -g SignWeave.Cli` → `signweave generate` with `--target`, `--out`, `--config` flags.
- `SignWeave.Build` — MSBuild task package. Consumer csproj declares `<SignWeaveBackend>` items with `GeneratorTarget` + `OutputDir` metadata; the task runs before `CoreCompile` and writes client files idempotently.
- `samples/SampleBackend` — restaurant + order-tracking backend exercising polymorphism, camelCase enum naming, nullability edge cases, and SignalR server/receiver methods.
- Documentation: README with installation + quickstart pointers, end-to-end `docs/quickstart.md`, expanded `CONTRIBUTING.md`, `docs/pitfall-reference.md`, ADRs 0001–0011.
- Test suites across every library; end-to-end tests driving each adapter against `samples/SampleBackend`.
- GitHub Actions CI building and testing on ubuntu-latest + windows-latest with .NET 9.0.x.
- MIT license.
