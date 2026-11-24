# Diagnostics

SignWeave reports everything that makes a generated client less complete or less exact than the server as a **warning with a stable code** (ADR 0021). The client is still generated. The warning tells you what is missing or approximated, and why.

Codes are grouped by area: `SW1xxx` serialization detection, `SW2xxx` REST operations, `SW3xxx` hubs, `SW4xxx` types, `SW5xxx` configuration, `SW9xxx` project loading. A code keeps its meaning forever; retired codes are not reused.

Each warning has a **subject**: what it is about, without machine-specific paths. Examples are an operation (`Items.GetImage`), a hub method (`ChatHub.GetCount`), a type, a config key (`serialization.rest`) or a project file name (`Lib.csproj`). Code and subject together identify a warning in a [baseline](#warnings-baseline).

## Codes

| Code | Meaning | Typical cause and fix |
|---|---|---|
| `SW1001` | No JSON registration detected; property and enum naming fall back to `AsWritten`. | No `AddControllers`/`AddJsonOptions` (REST) or `AddSignalR`/`AddJsonProtocol` (SignalR) was found. For REST, set `serialization.rest.propertyNaming` or `serialization.rest.enumNaming` in `signweave.yaml` to pin the policy, which also ends the warning. `serialization.signalR.*` is not applied yet and does not end it (#62); accept the SignalR warning in a baseline, or add the `AddSignalR` call to the project SignWeave reads. Reported per surface, and only for one the project has: for REST when it has a controller, for SignalR when it has a hub. |
| `SW1002` | Controller actions that return `IResult` (`TypedResults.*`, `Results<…>`) write their responses with the HTTP JSON options (`ConfigureHttpJsonOptions`), and those lead to other property names, another enum format or another ignore condition than `AddJsonOptions`, which the client is typed with. The message lists the affected operations (those with a response body). | Configure both from one helper: `AddJsonOptions(o => Configure(o.JsonSerializerOptions))` and `ConfigureHttpJsonOptions(o => Configure(o.SerializerOptions))` (ADR 0025). |
| `SW2001` | A result with a status that is only known at runtime is not part of the generated result type: a `ProblemHttpResult` (`TypedResults.Problem`) that no annotation for an error status describes, or a `JsonHttpResult<T>` (`TypedResults.Json`) whose `T` no annotation names. Its responses arrive in the catch-all arm. The status argument at the call site is not read (ADR 0019). | Return a status-typed result (`NotFound<ProblemDetails>`, `Ok<T>`), or declare the statuses: `[ProducesResponseType<ProblemDetails>(…)]`, and for a `JsonHttpResult<T>` an annotation that names the same `T`, `[ProducesResponseType<T>(…)]`. |
| `SW2004` | One status declares different bodies. TypeScript types the body as their union; .NET falls back to `JsonElement`. | Use one body type per status, or accept the approximation. |
| `SW2005` | A member of a form DTO is an object or a collection of objects. A flat multipart form can't carry it, so it is left out of the form; the subject is the operation, the message names the member. | Send its values as separate form fields (scalars, files or collections of them), or accept JSON for that data. |
| `SW2006` | An action returns `IActionResult`, `ActionResult` or `IResult` and no annotation declares a success response. The action's code is not read, so what it writes on success is unknown: the client expects status 200 without a body, and a body, a file or another success status such as 204 does not reach the caller as such. | Return a type that says it (`ActionResult<T>`, `FileContentResult`, `Results<…>` with `TypedResults`), or declare the response: `[ProducesResponseType<Item>(200)]`, `[ProducesResponseType(204)]`, `[ProducesResponseType(typeof(FileContentResult), 200)]`. An annotation without a type, `[ProducesResponseType(200)]`, declares a response without a body: it ends the warning, and the client then expects none. |
| `SW2007` | A member of an object bound with `[FromQuery]` can't be sent as a query value. It is left out of the request; the subject is the operation, the message names the member (ADR 0031). The cases: a collection of objects, a dictionary or an object that contains itself; a type whose text the client does not know (`object`, a type with a type converter or its own `TryParse`); a struct, which model binding does not bind; a member with a binding source of its own (`[FromHeader]`, `[FromRoute]`, `[FromBody]`, `[FromForm]`, `[FromServices]`), which the server reads from there. an object model binding cannot create (a record with several constructors that have parameters, a class that is no record without a constructor without parameters). Also reported for a struct or such an object as the `[FromQuery]` parameter itself: model binding fails for it, so the action cannot be called, and nothing is sent. | Bind its values as members of their own (values, collections of values, nested objects), or accept JSON for that data. Make a struct a class or a record class. Give an object a constructor without parameters, or make it a record with one constructor. A value from a header or the route is not something the generated method takes: set the header in your HTTP adapter or handler, or make it a parameter of the action. If the member is not meant to be bound, mark it `[BindNever]`, which ends the warning. |
| `SW2008` | A parameter's value cannot reach the action as its own (ADR 0029). Either it is read from the route under a name no placeholder of the route has, for example `[ModelBinder(Name = "x")] int id` for `{id}` under `[ApiController]`, or `[FromRoute(Name = "missing")]`; or a parameter before it reads the same query key or route value, and model binding gives both the same value. Such a parameter is not a parameter of the client method. The exception is a route value under a wrong name whose own name is a placeholder nothing else fills: it stays and fills that placeholder, because the route needs the segment, and the action still never gets the value. | Give the parameter the name of a placeholder, or read it from the query (`[FromQuery]`). Give two parameters that read one key different names. |
| `SW2009` | An app-wide response setting was found in the backend's source, but what it does could not be read, so it is not applied (ADR 0032). The subject is the `signweave.yaml` key that declares the same thing. <br>`responses.global`: a response type is added to MVC's global filters (`options.Filters.Add(…)`), but its status or its type is not a constant in that call, for example a filter built elsewhere and passed in a variable, or a subclass of the attribute whose arguments are not one type and one status; or it is added for a status that is no error status (a global arm is declared for 400 to 599 only).<br>`responses.emptyErrorBody`: `AddProblemDetails()` is called and status code pages write something of their own (`UseStatusCodePages` with a handler or a format, `UseStatusCodePagesWithReExecute`, `UseStatusCodePagesWithRedirects`), which may or may not be a ProblemDetails.<br>`responses.fallbackAuthorization`, `responses.controllerAuthorization`: a fallback policy is set, or `MapControllers().RequireAuthorization(…)` is called, with a policy that is built elsewhere (a variable, a method call), so what it requires is not known; or the controllers are mapped on a route group that comes from another method, so whether it requires authorization is not known. | Write the filter where it is added, `options.Filters.Add(new ProducesResponseTypeAttribute(typeof(T), 400))`, or declare it under the key the subject names. A key that is present replaces the detection, which also ends the warning. |
| `SW2014` | An action has several routes: several `[Route]` or templated HTTP method attributes (`[HttpGet("a"), HttpGet("b")]`), or several HTTP methods for one template (`[HttpGet, HttpPost, Route("x")]`, `[AcceptVerbs("PUT", "PATCH")]`). ASP.NET Core serves the action under each. The client has one method for the action, for the first route in the order of the attributes that has an HTTP method (ADR 0028); the message names that route and the ones the client does not call. | Nothing, if the other routes are aliases. To call another route from a client, give it an action of its own. |
| `SW2015` | An action that has a route through attribute routing has no HTTP method attribute, for example `[Route("plain")] public Item Get()`, or a public method of a controller with a `[Route]` that has no attribute at all. ASP.NET Core answers every HTTP method there, and nothing says which one a client is to send, so the action is left out of the client. Also reported for an action whose only HTTP methods are ones a generated client does not send (`[AcceptVerbs("TRACE")]`). | Add `[HttpGet]`, `[HttpPost]` or the attribute of the method the action is for. If the method is no action, mark it `[NonAction]` or make it non-public. |
| `SW3001` | A hub method that does not return a stream declares a `CancellationToken`. SignalR injects one only into a method that returns a stream; here the server waits for it as an argument, the client omits it, and the method is uncallable. | Remove the parameter and use `Context.ConnectionAborted`. |
| `SW3002` | A hub method that returns a stream (`IAsyncEnumerable<T>`, `ChannelReader<T>`) is left out of the client: the generated clients cannot call such a method yet. The hub's other methods are generated; a hub with no other method and no receiver gets no client. | Call the method on a SignalR connection: `connection.stream(...)` in TypeScript, `StreamAsync<T>` / `StreamAsChannelAsync<T>` in .NET. The Vue composable, the React hook and the .NET façade do not hand out their connection, so with those it takes one of your own. The item type is not generated for the method's sake: type the item yourself, or mark it `[ClientInclude]`. Accept the warning in a baseline, or mark the method `[ClientExclude]`. |
| `SW3003` | A parameter of a hub method is a stream (`IAsyncEnumerable<T>`, `ChannelReader<T>`). The generated clients have no type for a stream yet, so the parameter is the any-type: TypeScript `unknown`, .NET `object`. | Pass the SignalR client's stream object: a `signalR.Subject` in TypeScript, an `IAsyncEnumerable<T>` or a `ChannelReader<T>` in .NET. An array is not a stream; the server refuses it. |
| `SW4001` | Conflicting `[JsonExtensionData]` members (several on one type, or on a type and its base). | Keep exactly one extension-data member in the hierarchy. |
| `SW4002` | A referenced type is not generated, so the reference falls back to the any-type: TypeScript `unknown`, .NET `object` (System.Text.Json reads a `JsonElement` into it). The message names the referencing member, the missing type, and why it is missing. | A type outside the `include` set (widen the set or exclude the member), or a framework/package type that has no client counterpart (change the contract type). `JsonElement`/`JsonNode` are always the any-type and never warn. |
| `SW4003` | A custom enum converter derives from `JsonStringEnumConverter`, but its naming policy could not be read, so the member names are taken as written. At type level only a parameterless constructor calling `base(JsonNamingPolicy.X)` is understood; at property level a naming policy is not supported. | Use `JsonStringEnumConverter` with `[JsonStringEnumMemberName]`, or a converter subclass of the understood shape. |
| `SW5001` | Unknown key in `signweave.yaml`; it has no effect. The subject is the key path (`serialization.rest.enumNamng`, `targets[web].exclud`), and near misses get a "did you mean". | Fix the typo, or remove the key. Keys are case-sensitive camelCase. |
| `SW5002` | A known key that has no effect: `sourceProject` (the backend comes from `--project` / the `SignWeaveBackend` item) and `targets[].extends`. Both are removed in 1.0.0-beta.1. Also a status in `responses.global[].statuses` that is no error status: a global arm is declared for 400 to 599 only (ADR 0032). | Delete the key, or the status. |
| `SW5003` | A `Targets` string in `[ClientInclude]`, `[ClientExclude]` or `[ClientRename]` names neither a configured consumer (`targets[].name`) nor an adapter (`typescript`, `vue`, `react`, `dotnet`), so it matches nothing. Matching is case-sensitive; near misses get a "did you mean". The subject is the attributed type or member. | Fix the string, or add the consumer to `signweave.yaml`. |
| `SW5004` | A type named in `signweave.yaml` is not a type of the backend, or is a generic type (its name names the definition, without type arguments), so the entry that names it declares nothing. The subject is the key path (`responses.global[0].type`), and near misses get a "did you mean". | Write the type's full name with its namespace (`MyApp.Errors.ApiError`; a nested type as `Outer+Inner`). A generic type cannot be named. |
| `SW9001` | The backend project, or a project it references, could not be loaded completely: its design-time build has an MSBuild error, or the project could not be opened. | Fix what the message names, typically a missing `dotnet restore` or SDK; the extraction may be incomplete. See [Project loading](#project-loading-sw9xxx). |
| `SW9002` | A project-load warning: a project reference that could not be matched to a compiled output, or a referenced assembly that doesn't exist. | Usually harmless; build the backend once. For a multi-targeted library without a reference assembly, set `<ProduceReferenceAssembly>true</ProduceReferenceAssembly>` in it, or accept the warning in a baseline. |

### Retired codes

| Code | Meaning | Retired in |
|---|---|---|
| `SW2002` | The operation returned a file and was left out of the client. | 1.0.0-alpha.4: file responses are binary arms (ADR 0026). |
| `SW2003` | The operation bound form data and was left out of the client. | 1.0.0-alpha.4: form-bound actions send `multipart/form-data` (ADR 0026). |

## Project loading (`SW9xxx`)

SignWeave loads the backend with Roslyn's MSBuildWorkspace, and `SW9xxx` reports what went wrong there. Two things MSBuildWorkspace reports are not load problems, and SignWeave leaves them out:

- **Build warnings.** MSBuildWorkspace reports every MSBuild log entry of a project as a failure, in the same words for a warning and an error. NuGet audit findings (`NU190x`), `NU1510`, `NU1702` and other build warnings would all look like `SW9001`. For a project with such an entry SignWeave runs its design-time build once more (`dotnet msbuild`, about a second per project) and reports `SW9001` only when that build has an error. Build warnings belong to your build output; SignWeave does not repeat them. That build runs with the SDK `dotnet` resolves in the project's directory, which is the newest one installed unless a `global.json` pins another.
- **References to a library without a reference assembly.** A `netstandard2.0`, `netstandard2.1` or .NET Framework library produces no reference assembly, and MSBuildWorkspace warns about every project reference to one although it resolves the reference correctly. That warning is not reported. It stays for a multi-targeted library, where the target MSBuildWorkspace picks can be the wrong one.

A [baseline](#warnings-baseline) can therefore keep `SW9xxx` out entirely: what remains means the extraction may be incomplete.

## Failing CI on warnings

The CLI prints each warning as `warning SW2006: Items.GetImage: …` and exits 0. Two flags make it strict:

```
signweave generate … --warnings-as-errors
signweave generate … --warnings-baseline signweave.warnings-baseline
```

- `--warnings-as-errors`: any warning fails the run (exit 1). Nothing is written.
- `--warnings-baseline <file>`: warnings listed in the file are accepted. Any other warning fails the run (exit 1, nothing is written). Entries that no longer occur are reported but don't fail; remove them, or rewrite the file. An entry also stops occurring when its warning was about a type that is no longer generated because nothing generated references it: such a warning is not reported.
- `--update-warnings-baseline` (together with `--warnings-baseline <file>`): writes the current warnings into the file instead of checking them, then generates as usual.

### Warnings baseline

A text file with one accepted warning per line, `CODE subject`. Blank lines and lines starting with `#` are ignored.

```
# Accepted warnings for this backend.
SW2001 Items.Get
SW2004 Orders.Cancel
```

## MSBuild (`SignWeave.Build`)

The MSBuild task logs the same warnings with their code, so MSBuild's own switches apply to them:

```xml
<PropertyGroup>
  <!-- Fail the build on these warnings. -->
  <MSBuildWarningsAsErrors>$(MSBuildWarningsAsErrors);SW2001;SW2004</MSBuildWarningsAsErrors>
  <!-- Downgrade accepted ones to messages. -->
  <MSBuildWarningsAsMessages>$(MSBuildWarningsAsMessages);SW9002</MSBuildWarningsAsMessages>
</PropertyGroup>
```

The warnings baseline file is a CLI feature.
