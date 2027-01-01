[Documentation](README.md) › Frequently asked questions

# Frequently asked questions

Short answers to what new users ask, each with a link to the page that has the detail. Whether SignWeave fits your project at all is the subject of [What SignWeave is for](use-cases.md).

- [Getting started](#getting-started)
- [Generated code](#generated-code)
- [Requests](#requests)
- [Responses and errors](#responses-and-errors)
- [Authentication](#authentication)
- [SignalR](#signalr)
- [Build and CI](#build-and-ci)
- [Troubleshooting](#troubleshooting)

## Getting started

### Which .NET and Node.js versions do I need?

Generating needs the **.NET 10 SDK**: the tool and the build task run on .NET 10. Generating does not need Node.js. The generated TypeScript adapter needs `fetch`, `AbortSignal` and `ReadableStream`, which current browsers and Node.js 18 or later have. The Vue code is for Vue 3.3 or later and the React code for React 18 or later. The generated .NET client targets `netstandard2.0`, `net8.0` and `net10.0`. See [Platforms](features.md#platforms).

### Where do I get the packages?

From nuget.org, without an account. While SignWeave is a pre-release, name the version when you install the tool, or add `--prerelease`: `dotnet tool install` looks only for stable versions otherwise. See [Getting the packages](reference/cli-and-msbuild.md#getting-the-packages).

### Does generation need the backend built?

Restored, not built, except for a generator project of the solution (a `ProjectReference` with `OutputItemType="Analyzer"`), whose generator runs from its built assembly: build the solution once, or at least that project. SignWeave reads the backend and the projects it references from their source, in the `Debug` configuration, and resolves package references from the assets a restore writes. Run `dotnet restore` (or any `dotnet build`, `Release` included, which restores first) once before the first run, and in CI before every run; a source change is read without a new build. Without a restore the run fails as soon as a type does not resolve, with error `SW9003` or `SW9004`, which says to restore, and writes nothing: the types of packages and of the projects behind a project reference are missing then, and the client would be wrong. The backend also has to compile. See [What has to exist before a run](reference/cli-and-msbuild.md#what-has-to-exist-before-a-run) and [Project loading](diagnostics.md#project-loading-sw9xxx).

### Does it work with minimal APIs?

No. Endpoints mapped with `MapGet`, `MapPost` and the like are not read; only controllers and hubs are. A backend that has such endpoints gets warning `SW2021`, once, with their number and the first routes, and no client method for any of them. Move the endpoints a client calls into a controller, or call them by hand, and accept `SW2021 MinimalApis` in the warnings baseline for the rest, such as a health check. No issue is open for reading minimal APIs. See `SW2021` in [Diagnostics](diagnostics.md#codes) and [Where it does not fit](use-cases.md#where-it-does-not-fit).

### Does it work with Nuxt?

Not tested: there is no Nuxt sample and no test with Nuxt, and no issue is open for it. What can be said from the generated code: the `vue` output is plain TypeScript that imports `vue` and, for hubs, `@microsoft/signalr`, and the shipped adapter needs `fetch`. Two things to watch when code runs on a server as well. `baseUrl: ""` means the page's own origin, which a server does not have, so pass the backend's address there. And a hub composable connects as soon as it is called; pass `autoConnect: false` and call `start()` in the browser. See [Getting started with Vue](getting-started.md#vue) and [Hub clients](reference/hub-clients.md).

### Does it work with API versioning?

There is no support made for it, and no issue is open for it. A version that is written into the route (`api/v1/orders`) is part of the path like any other text. A version placeholder (`v{version:apiVersion}`) that no parameter of the action fills is sent as written, with warning `SW2012`. Of two or more actions of one controller with the same HTTP method and route that only an API version tells apart, the first has a client method and the others have none (`SW2017`). With one controller per version on the same route, each controller has its client, and both send the same request: it does not name a version, and no warning says so. Two controllers of the same name in different namespaces (`V1.OrdersController` and `V2.OrdersController`) fail the run with a name collision, whatever their routes: rename one with `[ClientRename]` or in the target's `renames`, or exclude one. See [Overloaded actions](reference/routes-and-url-values.md#overloaded-actions).

## Generated code

### Where do I configure the base URL, the token and the hubs once for the whole app?

In the entry point, `create<Backend>Client(options)` in `client.ts`, named after the backend project: one adapter and one token for every REST client (`client.rest.<controller>`) and one shared connection per hub (`client.hubs.<hub>`), with the hub URLs read from the backend. Vue installs it with `app.use(<Backend>ClientPlugin, client)`, React with `<Backend>ClientProvider client={client}`; the composables and hooks called without an adapter or a URL take it from there. Create it once per application and, with server-side rendering, once per request. The per-controller factories and the composables with an adapter or a URL keep working as before. See [The TypeScript entry point](reference/typescript-client.md).

### Is it safe to edit generated files?

No. Every run writes every generated file again, so an edit is lost with the next run, and `--check` reports the file as changed. Hand-written files can live in the same folder: a run only deletes files it wrote itself, which it tracks in `.signweave-manifest.json`. To change what is generated, change the backend, use the attributes `[ClientRename]`, `[ClientInclude]` and `[ClientExclude]`, or set a key in `signweave.yaml`. See [Generated output](reference/generated-output.md).

### What is an `Input` type?

The TypeScript, Vue and React clients generate a type twice when it is sent and received and the two shapes differ. `Customer` is what you receive, `CustomerInput` is what you send. They differ when the server writes a property it never reads, such as a computed one, or when a key may be left out of a request but is always in a response. What you received can be sent back without a cast, with a few exceptions that the page linked below lists. The .NET client has one record per type. See [Request and response shapes](reference/request-and-response-shapes.md).

### Why is a response field `T | null` and not optional?

Because the server writes the key. System.Text.Json writes a `null` property as `"note": null`; it does not leave the key out. So `string? Note` is `note: string | null` in what you receive, and a check for `undefined` would never be true. The field is optional only where the server can leave the key out, through an ignore condition such as `DefaultIgnoreCondition = WhenWritingNull`. In a request the same field is optional (`note?: string | null`) when it is a property the backend does not require explicitly (`required`, `[Required]`, `[JsonRequired]`), because the server reads a payload without the key. A parameter of a positional record is optional there only with a default value (`string? Note = null`); without one the request has `note: string | null` as well. See [Optional fields](reference/request-and-response-shapes.md#optional-fields).

### Why is my enum a number? Why is it a string?

The client has the enum as the server writes it. Without a string converter System.Text.Json writes a number, so the enum is a const object with numbers in TypeScript and a plain `enum` in .NET. With a `JsonStringEnumConverter` (in the options, on the enum or on a property) it is a union of the wire names, in the converter's naming policy: `"nextDay"` under camelCase, not `"NextDay"`. If the server writes names and the client has numbers, the converter is registered where SignWeave cannot see it; `serialization.rest.enumNaming` in `signweave.yaml` then says that the enums are strings, and in which policy. See [Serialization settings](reference/serialization.md#what-is-detected).

### Why is `byte[]` a string?

System.Text.Json writes and reads a `byte[]` as one Base64 string, not as an array of numbers. So in TypeScript the type is `string`, and it holds the Base64 text; convert with `atob` and `btoa`. The same holds for `ReadOnlyMemory<byte>` and `Memory<byte>`, and for a `byte[]` in a query or a form. The .NET client has a `byte[]`. Other collections of bytes, such as `List<byte>`, are arrays of numbers. See [Serialization settings](reference/serialization.md#what-is-detected).

### Why did a type disappear from `schema.ts`?

A type is generated when something that is generated references it: an operation, a hub method or another generated type. When you exclude the controller or the action that used it, or the action no longer uses it, the type goes with it. To keep it, put `[ClientInclude]` on the type, or name it with its full name in the target's `include` list. If the target has no such list yet, put `"**"` next to the name: a target with an `include` list generates only what the list matches, so the name alone leaves out every controller and hub. An `exclude` pattern that matches the type wins over the list, but not over the attribute. Either way some action or hub method of the backend still has to use the type, if only an excluded one; a type that none uses is not generated. If the type is still referenced but typed `unknown`, that is warning `SW4002`: the type is outside the `include` list, excluded, or comes from a package. See [Leaving out single controllers and hubs](reference/configuration.md#leaving-out-single-controllers-and-hubs).

### Why is my client empty, or why are types or members missing?

A backend that lacks a type from the restore, whose sources are missing or that does not compile fails the run with an error that names the cause: `SW9003` (compiler errors, with file and line, and "not restored" when it is), `SW9004` (a type the client reads that the backend cannot resolve, so a DTO would lose its inherited members or an enum its converter), `SW9005` (no source files), `SW9001` (a referenced C# project that cannot be loaded), `SW9006` (an SDK that MSBuild cannot find). Nothing is written then, and the CLI exits with 3, so an empty or partial client is never the result of such a backend. A backend that compiles cleanly and has no controller and no hub gets warning `SW9007`: `--project` most likely names a class library instead of the web project, or the target's `include` and `exclude` patterns leave everything out, which the warning names. A source generator SignWeave cannot load (built for a newer compiler, such as the Razor generator of the .NET 11 SDK, or a generator project that was not built) or a referenced F# or Visual Basic project is a warning (`SW9008`, `SW9009`): what they would provide is `unknown` in the client, and the compiler errors of the projects concerned do not stop the run, because none can be told from the missing code. `SW9008` comes only when the backend does not compile without the generated code. When it compiles, the types and members the generator adds are missing from the client without a warning: build a generator project of the solution before the run. A referenced project without C# source is warning `SW9010`. See [When a backend cannot be read](diagnostics.md#when-a-backend-cannot-be-read).

### Why is my endpoint missing from the client?

Ask `signweave inspect --explain <name> --project <csproj> --config <signweave.yaml>`: for each target it lists the controllers, actions, hubs, hub methods, events and types whose name contains `<name>`, says whether each is generated, excluded or left out, and names the rule: `[ClientExclude]` with its file and line, the `exclude` pattern or the `include` list of the target, or the warning that left it out (for example `SW3004` for a hub method SignalR refuses). An action it does not list is not read as one: it needs attribute routing and to be public. See [`inspect --explain`](reference/cli-and-msbuild.md#why-is-something-in-the-client-or-not-inspect---explain).

### How do I leave a controller or a type out?

In the configuration, with a pattern in the target's `exclude` list that matches the full name: one class (`MyCompany.Api.OrdersController`) or a namespace (`MyCompany.Internal.**`). In the source, with `[ClientExclude]` on a controller, a hub, an action, a hub method or a type, for every target or for the targets it names. A single property cannot be left out of a type: `[JsonIgnore]` keeps it off the wire, and a filter for members in `signweave.yaml` does not exist yet (#84). See [Filters](reference/configuration.md#filters-include-and-exclude).

### My `POST` only reads (or my `GET` changes something). How do I say so?

Every operation is a query or a mutation, and the HTTP method decides by default: `GET`, `HEAD` and `OPTIONS` are queries, `POST`, `PUT`, `PATCH` and `DELETE` mutations. A `GET` whose only answer on success is a redirect, a challenge, a sign-in or a sign-out is a mutation by default too (`SW2028`). For a search with a body, a preview or a calculation behind a `POST`, put `[ClientQuery]` on the action; for a `GET` with a side effect, `[ClientMutation]`. Without touching the source, list the action in `operations.queries` or `operations.mutations` of `signweave.yaml`, by its controller's full name and its method name (`MyCompany.Api.ItemsController.Search`, globs allowed). The attribute wins over the list. `queries.ts` of the `vue` and `react` targets with `tanstackQuery: true` uses the classification (a query gets a query there, a mutation a mutation); the other files and the .NET client call every operation the same way. The command `signweave inspect --explain Search` shows how an action is classified and why. See [Queries and mutations](reference/configuration.md#queries-and-mutations-operations).

## Requests

### Why are my paths capitalised?

`[Route("api/[controller]")]` on `OrdersController` gives `/api/Orders`: the token is replaced by the class name as it is written. ASP.NET Core matches paths without regard to case, so the request arrives. If the backend sets `RouteOptions.LowercaseUrls = true` with a constant and without a condition (`AddRouting(o => o.LowercaseUrls = true)`), the client has lower-case paths too; where the source leaves it in doubt, the paths stay as written and warning `SW2039` asks for `routeOptions.lowercaseUrls` in `signweave.yaml`, which also wins over what is read. See [Lower-case paths](reference/routes-and-url-values.md#lower-case-paths-routeoptionslowercaseurls).

### How do I abort a request?

In TypeScript every generated REST method takes the options of the call as its last parameter, and `signal` aborts the request: `notes.list({}, { signal: AbortSignal.timeout(5000) })`. Where the parameters before it are optional and you pass none, write `undefined` for them. An aborted call throws what `fetch` throws. In .NET every method takes a `CancellationToken` as its last parameter. See [Aborting a call](guides/responses.md#aborting-a-call).

### Can I use my own HTTP library, such as axios?

Yes. The TypeScript clients send through an `HttpAdapter`, an interface with one required method, `request`, and two optional ones, `url` and `sessionChanged`. Implement it on your library and pass it as the option `adapter` of the entry point, `create<Backend>Client({ adapter })`, or to a single `create<Controller>Client`. The shipped adapter is then not used, and the base URL is your adapter's own; `baseUrl` next to `adapter` is for the hubs only. Three things matter: a status that is not 2xx has to come back as a response, not as an exception; the response has to report its real `Content-Type`; and a `FormData` body has to go out without a `Content-Type` of yours. See [Writing your own adapter](reference/http-adapter.md#writing-your-own-adapter), which has an example for a library that is not `fetch`. A function that is called like `fetch` needs no adapter: pass it as the option `fetch` of the entry point or of `createHttpAdapter`.

### How do I test code that calls the client, without a server?

In TypeScript, give the client prepared answers with the option `fetch`: `create<Backend>Client({ baseUrl: "", fetch: async (url, init) => Response.json(…) })`. The client builds the request, runs `headers`, `onUnauthorized` and `onResponse` and reads the answer as it does against a server, and the global `fetch` stays as it is. See [A `fetch` of your own](reference/http-adapter.md#a-fetch-of-your-own); to replace a single method instead, see [Spies and mocks](reference/typescript-client.md#spies-and-mocks). In .NET, `HttpMessageHandler` in the options of the façade takes a function that returns a handler that answers, a new one each time it is called: `HttpMessageHandler = () => new StubHandler()`.

### How do I send a header that an action reads with `[FromHeader]`?

Pass it in the call, under the name of the action's parameter. In TypeScript it is a member of the object that has the query values as well, `orders.place(draft, { key })`; in .NET it is a parameter, `PlaceAsync(draft, key)`. The client sends it as that header (the explicit `Name`, else the parameter's name). A required header has to be passed; an optional one that is left out is not sent. A header the client sets itself for the request it builds, such as `Content-Type`, or `Host` in TypeScript, is not there; the generator says so with warning `SW2050`. In a browser a header of your own makes a cross-origin request preflighted, so the backend's CORS policy has to allow it. A header that every request needs (a tenant, an API key) still belongs to the adapter: `headers` of `createHttpAdapter` in TypeScript, `ConfigureHttpClient` in the options of the .NET façade. See [Header parameters](reference/routes-and-url-values.md#header-parameters-fromheader).

## Responses and errors

### Why does a call return `{ status, body }` instead of the value?

Because the operation can answer in more than one way. Each response arm has its own typed body, and the compiler makes you look at the 404 or the 401. In TypeScript every method returns such a result and does not throw for a status. Rule out the catch-all arm first (`if (result.unexpected) …`), then `result.status` narrows the type of `result.body`. .NET works the same way: every method returns a record with one nested record per status, and `EnsureSuccess()` gives just the success value. See [Call an endpoint and handle its response arms](guides/responses.md).

### How do I get "just the value or throw"?

In TypeScript, pass the call to `ok()`. It gives the body of a success and throws an `ApiError` for every other arm:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#ok -->
```ts
import { ok } from "./generated/runtime/http-adapter";

export async function noteTitle(notes: NotesClient, id: number): Promise<string> {
    const note = await ok(notes.get(id));       // Note; a 404, a 401 or any other status throws an ApiError
    return note.title;
}
```

The error's `response` is the arm that arrived, with its typed body. `expectStatus(call, 200, 404)` keeps the arms of the statuses you name and throws for the others. Both are exported by `runtime/http-adapter.ts` and by the client entry point. See [The value or an error](guides/responses.md#the-value-or-an-error).

In .NET, call `EnsureSuccess()` on the task: `await client.Rest.Notes.GetAsync(id).EnsureSuccess()` gives the `Note`, or throws an `ApiException`. That exception is an `HttpRequestException` and carries the status, the headers, the body text and the arm that arrived. See [The value or an exception](guides/responses.md#the-value-or-an-exception).

### One status has two bodies. How do I know which one arrived?

Look at `kind`: where a client can tell the bodies of a status apart, by their JSON kind, an enum member with values of its own in each, a member one of them always writes or the content type of the framework's problem details, the arm is split, `{ status: 404; kind: "ErrorInfo"; body: ErrorInfo }` next to `{ status: 404; kind: "ProblemDetails"; body: ProblemDetails }`. In .NET the case has one member per form, and the one that arrived is set. A body that is none of the forms arrives in the catch-all arm, unless one form has nothing of its own to be told by, such as a type without a member it always writes: that form is tested last and takes every body the others do not. An error without a body has the arm without a `kind`. Where nothing tells them apart, the body is their union (`JsonElement?` in .NET), and warning `SW2004` says why and what would separate them. See [An arm with several bodies](reference/responses.md#an-arm-with-several-bodies).

### Why does my method return `unknown` (`object?` in .NET)?

Because the action does not say what it writes: it returns `IActionResult`, `ActionResult` or `IResult` without a success annotation or with one without a type (`[ProducesResponseType(200)]`), or a result class with a value such as `OkObjectResult` (warning `SW2006`). The client hands out the body as it arrives: the parsed JSON (a `JsonElement` in .NET), the text, or a file response for anything else; `undefined` (`null`) where there is none. Return a type that says it (`ActionResult<Item>`, `Results<Ok<Item>, NotFound>`) or declare it with `[ProducesResponseType<Item>(200)]`, and the success arm has an `Item` (`EnsureSuccess()` returns it in .NET). See [A body nobody declares](reference/responses.md#a-body-nobody-declares).

### Why does my method have a 400 arm I never declared, and how do I switch it off?

A controller with `[ApiController]` answers a request that model binding refuses with a 400 and a `ValidationProblemDetails`, before the action runs. SignWeave derives that arm for the operations whose request is validated: those with a body, a form, a query object, a required text or a validation attribute. `responses.invalidModelState: none` in `signweave.yaml` removes the arm everywhere. The 400 then arrives in the catch-all arm. A backend that sets `SuppressModelStateInvalidFilter = true` gets no arm without the key. See [400 from model validation](reference/responses.md#400-from-model-validation).

### How do I download a large file without holding it in memory?

A download returns a file response when the headers are in, and nothing of the body is read until you ask. In TypeScript, `blob()` holds the whole file in memory; `stream()` gives the body as a stream, for example `await file.stream().pipeTo(target)`. In .NET, `FileResponse.Content` is a stream; copy it to its target and dispose the `FileResponse`. Uploads have no streaming or progress API yet (#185). See [Upload and download a file](guides/files.md#download).

## Authentication

### How do I send a bearer token and refresh it after a 401?

TypeScript, Vue and React: the entry point `create<Backend>Client` takes `accessTokenFactory`, asked for every REST request and whenever a hub connects, next to the shipped adapter's options. The shipped adapter takes `headers`, a function that is asked for every request, and `onUnauthorized`, which is called when a response is 401. Renew the token there and resolve to `true`: the request is sent once more with fresh headers. Requests that fail at the same time share one call. It gets the request as it was sent, the 401 and the operation, and it is not called for an anonymous operation, so one client signs in, renews and sends the token: a wrong password on the sign-in is that call's 401 arm. `shouldRefresh` leaves out the 401 of an operation that your code deals with itself. Say where another session begins, with `sessionChanged()` of the client at a sign-in and a sign-out or with the option `sessionKey`, so that a late 401 does not send a request of the user before once more as the next one. .NET: `AccessTokenProvider` in the options gives the token for every request; there is no counterpart to `onUnauthorized`, so renew and call again when you get the 401 arm. See [Sign in and send a bearer token](guides/authentication.md).

### Why does my method have a 401 arm I never declared?

The action, its controller or a base class is under `[Authorize]`, or the backend requires authorization for its controllers with a fallback policy or `RequireAuthorization`. The middleware answers 401 before the action runs, so no action declares it; SignWeave derives the arm. A policy or a role adds a 403 arm, and `[AllowAnonymous]` removes both. See [401 and 403 from `[Authorize]`](reference/responses.md#401-and-403-from-authorize).

## SignalR

### How do I give a hub connection its token?

With the TypeScript entry point, `accessTokenFactory` in its options serves the REST requests and every hub connection, which asks for it whenever it connects; after the token changed, `client.hubs.<hub>.restart()` connects again. The Vue composable and the React hook without a `url` use that connection. Without the entry point a hub connection does not use the HTTP adapter: the token goes to SignalR when you build the connection, `withUrl(url, { accessTokenFactory })`, and the Vue composable and the React hook with a `url` take `accessTokenFactory` as an option. The .NET façade uses `AccessTokenProvider` for hubs as well; a connection reads its token when it connects, so call `RestartAsync()` after the token changed. What `[Authorize]` on a hub requires is in the hub client's doc comments; a connection the server refuses fails to start with 401 or 403 (`refusedStatus(error)` in TypeScript, `HttpRequestException.StatusCode` in .NET), see [Hub clients](reference/hub-clients.md#what-is-read-from-a-hub). See [Subscribe to a hub](guides/hubs.md).

### Why does my hub client have no events?

Events are the methods of the hub's receiver interface: `TClient` of `Hub<TClient>`, or the interface that `[HubReceiver(typeof(…))]` names on a plain `Hub`. The events of the interfaces a receiver interface extends are events too. A plain `Hub` declares an event it sends with `SendAsync` with `[HubSendEvent("name", typeof(Payload))]`; without any of these it gets a client with its methods and no events, and warning `SW3006` says so. SignWeave does not read the `SendAsync` calls of a hub. See [What is read from a hub](reference/hub-clients.md#what-is-read-from-a-hub).

### Why is a hub method missing, with warning SW3022?

The hub's JSON options (`AddJsonProtocol`) write a type the method reaches otherwise than the controllers' (`AddJsonOptions`), and REST uses that type too. The client has the controllers' form of the type, so the hub method would be typed wrongly on the wire, and it is left out. The usual cause is a `JsonStringEnumConverter` registered for MVC only; add it to the hub protocol as well, `AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))`, or configure both from one helper. See [Serialization: Hubs](reference/serialization.md#hubs-addjsonprotocol).

### Why can't I call my streaming endpoint?

Because the generated clients cannot read a stream. An action that returns `ServerSentEventsResult<T>`, or declares `text/event-stream` with `[Produces]` or `[ProducesResponseType]`, gets warning `SW2019`, which names its URL.

- **TypeScript, Vue, React:** the operation has a member with `url` only. Open an `EventSource` or a `fetch` on `client.rest.<controller>.<action>.url(…)`.
- **.NET:** the operation has an `…Url` method only. Use `HttpClient` with `SseParser` on that URL.

See [Streams](reference/responses.md#streams).

### Can I call a streaming hub method?

Not through the generated client yet (#80). A hub method that returns a stream is left out, with warning `SW3002`; the hub's other methods are generated. A stream parameter is untyped, with `SW3003`. Call a method that returns a stream with SignalR's own API: in TypeScript on the shared connection of the entry point, `client.hubs.<hub>.connection`, or on a connection of yours; in .NET on a connection of yours, because the façade does not hand out its own. See [Streams](reference/hub-clients.md#streams).

## Build and CI

### How do I check in CI that the committed client is current?

Restore or build the backend, then run the command that generates with `--check`. It writes nothing, compares what it would write with the output folder, and exits with 1 when a file is changed, missing or stale. Use the same SignWeave version as locally, for example pinned as a local tool: a generated file names the version that wrote it. `--check` is a flag of the CLI; `SignWeave.Build` has no counterpart. See [Is the committed client up to date?](reference/cli-and-msbuild.md#is-the-committed-client-up-to-date---check).

### What does warning SWxxxx mean, and how do I accept one in CI?

A warning says that the client is less complete or less exact than the server at one place: an action whose response could not be read, a member that cannot be sent. Every code is in [Diagnostics](diagnostics.md), with what to do about it. By default a run succeeds with warnings. `--warnings-as-errors` fails it on any warning. `--warnings-baseline <file>` accepts the warnings the file lists, one `CODE subject` per line, and fails on any other; `--update-warnings-baseline` writes the file from the current warnings. With `SignWeave.Build`, use MSBuild's `MSBuildWarningsAsErrors` and `MSBuildWarningsAsMessages` with the codes. See [Gate CI](guides/ci.md#warnings).

## Troubleshooting

### Why does `--check` fail although nothing changed?

The output names the reason. Files that differ `(only the line that names the tool version)` were written by another SignWeave version: use the same version locally and in CI. Files that differ `(only line endings: CRLF on disk, LF generated)` were converted by git on checkout: add a `.gitattributes` line such as `path/to/generated/** text eol=lf`. A file can differ in both, and is marked with both; that happens after an upgrade on Windows. A generator project of the solution that was not built before the run can make a difference too: the run does not have what it generates, and warning `SW9008` says so when the backend does not compile without it. Nothing else needs a build. A backend with a type that does not resolve because the restore is missing is not compared at all: the run fails with error `SW9003` or `SW9004` and exits with 3. See [`--check`](reference/cli-and-msbuild.md#is-the-committed-client-up-to-date---check).

### Why do the property names in the client have the wrong case?

SignWeave reads the naming policy from the calls that configure the backend's serializer (`AddControllers`, `AddJsonOptions`). If they are in another project than the one `--project` names, it finds none, takes the names as written in C# and reports warning `SW1001`. A policy class of your own cannot be evaluated either (`SW1003`). In both cases, say what the server does with `serialization.rest.propertyNaming` in `signweave.yaml`. A controller action that returns `TypedResults` writes with the HTTP JSON options instead; configure both alike (`SW1002`). See [Serialization settings](reference/serialization.md).

## See also

- [What SignWeave is for, and what it is not for](use-cases.md)
- [Feature overview](features.md): what is supported and what is missing, per target.
- [Troubleshooting](reference/troubleshooting.md): messages of the tool and what to do.
