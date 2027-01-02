# ADR 0008: SignalR hubs must use `Hub<TClient>` or be annotated with `[HubReceiver]`

Date: 2026-04-18
Status: Accepted

## Context

SignalR hubs can declare server-to-client events two ways:

1. By inheriting `Hub<TClient>` where `TClient` is an interface defining the receiver methods. The interface is a first-class source artefact — types, parameter names, and refactor-safety are all available.
2. By calling `Clients.X.SendAsync("EventName", payload)` dynamically from the hub body. The event name and payload type only exist as runtime arguments, with no source signature for SignWeave to walk.

The dynamic form is common in older SignalR codebases and in code paths that send heterogeneous payloads. SignWeave needs a stable, walkable signature on every receiver event in order to emit typed handlers in generated clients.

## Decision

SignalR hubs that SignWeave generates clients for must satisfy at least one of:

- **Preferred:** inherit `Hub<TClient>` where `TClient` is an interface declaring all server-to-client methods.
- **Compat:** carry a class-level `[HubReceiver(typeof(IFoo))]` attribute pointing at a manually-declared receiver interface that mirrors the dynamic sends.
- **Per-event escape hatch:** decorate the hub class with `[HubSendEvent("EventName", typeof(Payload))]` for each dynamically-sent event.

`[HubReceiver]` and `[HubSendEvent]` live in the `SignWeave.Attributes` package and are documented as compatibility tools for codebases that genuinely cannot refactor.

Note (state of 1.0.0-alpha.9): the first two paths are implemented. `[HubSendEvent]` is part of `SignWeave.Attributes`, but the extractor does not read it yet (#63). A plain `Hub` without a receiver interface is not refused either: its client is generated with the hub's methods and without events.

## Consequences

- Easier: the extractor and adapters always have a typed surface to walk; clients receive refactor-safe receiver subscriptions; renames in the hub propagate to clients via compile errors instead of runtime silent drops.
- Harder: brownfield codebases with dynamic `Clients.X.SendAsync(...)` calls must do one of: refactor to `Hub<TClient>`, declare an attribute-based receiver interface, or sprinkle `[HubSendEvent]` on the hub class. There is no zero-effort path for purely dynamic hubs.
- Risky: the escape-hatch attributes are themselves a maintenance surface — if the hub adds a new event but the attribute isn't updated, the client misses it silently. Mitigated by treating `Hub<TClient>` as the documented primary path and keeping `[HubSendEvent]` clearly framed as a transitional compatibility tool.

## Addendum (2026-11-25): the name SignalR calls a method by (#174)

`[HubMethodName]` gives a hub method another name on the wire, and the clients invoked the C# name, which the server answers with "Method does not exist". `HubMethodNameRoundTripTests` pins what SignalR does, with a connection of its own against a hosted hub:

| The hub | SignalR |
|---|---|
| `[HubMethodName("ticks")] Task<int> Counter()` | is called as `ticks`; `Counter` does not exist |
| `Task<string> LoadAsync()` | is called as `LoadAsync`; `Load` does not exist (SignalR strips no suffix) |
| `[HubMethodName("tock")] Task Ticked(int n)` on the receiver interface of `Hub<T>` | is sent as `tock`, not as `Ticked` |
| `override Send(string)` of `[HubMethodName("post")] virtual Send(string)` | is called as `post`; with a `[HubMethodName("second")]` of its own, as `second` |
| `Add(int)` and `Add(int, int)` | `MapHub` throws `NotSupportedException` ("Duplicate definitions of 'Add'. Overloading is not supported."): the application does not start |
| `[HubMethodName("echo")] Shout(string)` next to `Echo(string)` | the same: names are compared without regard to case |

1. **`HubMethod.InvocationName` is the name SignalR uses,** where it is not the client's name (`Name`): the `[HubMethodName]` of a hub method or of a method of the receiver interface, else the C# name. The IR is unchanged; the field came with `[ClientRename]` (ADR 0004, addendum), and the two combine: `[ClientRename("Fetch"), HubMethodName("wire")]` is the client method `fetch`/`FetchAsync` that invokes `wire`.
2. **The client method keeps the C# name** (or its rename). A method name is the client's API, and a wire name such as `"ticks"` or `"order-changed"` need not be an identifier.
3. **Two methods of one name, compared as SignalR compares them, are left out, with `SW3004`.** SignalR does not start such a hub, so neither could be called, and two client methods of one name do not compile in TypeScript. The hub's other methods are generated.
4. **A warning that suggests a call of SignalR's own** (`SW3002`) names the method by its invocation name.

## Addendum (2026-11-25): methods of a base hub, events of a base interface (#69)

Only the methods the hub class declared itself were read, and only the receiver interface's own methods, so the methods of a base hub and the events of an interface the receiver interface extends were missing. `HubInheritanceRoundTripTests` pins what SignalR does (`HubReflectionHelper`):

| The hub | SignalR |
|---|---|
| a public instance method of a base class, generic (`BaseHub<T> : Hub<T>`) or abstract | calls it |
| an override (`override Greet()`) | calls the most derived one, under the one name |
| `[ClientExclude]` on a method | calls it: the attribute is the client's |
| static, protected, internal | does not call it |
| an override of `ToString`, `GetHashCode`; `Dispose`, `OnConnectedAsync`, `OnDisconnectedAsync` of `Hub` | does not call it |
| `new Task<string> Hidden()` over a base hub's `Hidden()` | refuses the hub: reflection lists both, "Duplicate definitions of 'Hidden'" |
| an event of `ICommonEvents`, which `IDerivedEvents` of `Hub<IDerivedEvents>` extends | sends it under its name |

1. **The server methods are what SignalR finds:** the public instance methods of the hub class and of its base classes up to `Hub`/`Hub<T>`, an overridden method once in its most derived form, without an override of a method of `object` or of `Hub` and without the implementation of `IDisposable.Dispose`. A method hidden with `new` is a second method of its name, so the rule of `SW3004` (addendum above) leaves both out. The IR is unchanged.
2. **The events are the methods of the receiver interface and of every interface it extends.**
3. **Attributes are read where they stand:** `[ClientRename]`, `[ClientExclude]` and `[HubMethodName]` on a method of a base hub or a base interface apply to it as on the hub's own.
4. **The types of an inherited method's signature are generated** like those of the hub's own methods.
5. **A warning about an inherited method (`SW3001` to `SW3003`) has the generated hub in its subject** (`FirstHub.Wait`, "declared in BaseHub"), so two hubs of one base have warnings of their own in a baseline.

## Addendum (2026-11-25): `[HubSendEvent]` is read, and a hub without events is reported (#63)

`[HubSendEvent]` shipped in `SignWeave.Attributes` and was never read, and a plain `Hub` without a receiver interface got a client without events and without a word. `HubSendEventRoundTripTests` pins what a client receives from a hub's `SendAsync("name", …)`: the name as written, with the arguments in their order, also none.

1. **Each `[HubSendEvent]` is an event of the hub,** on a plain `Hub` and next to a receiver interface, on the hub or on a base hub (the attribute is inherited). It becomes a `HubMethod` of `HubContract.ReceiverMethods`; the IR is unchanged.
2. **An event can have any number of arguments.** The attribute keeps its constructor `(string eventName, Type payloadType)`, which assemblies compiled against a released version call, and gains `(string eventName)` and `(string eventName, Type firstType, Type secondType, params Type[] moreTypes)` with the property `ArgumentTypes` (attribute API addition). A `params Type[]` next to the single `Type` would make `[HubSendEvent("x", null)]` ambiguous (CS0121); with two fixed types in front of it, every earlier call binds as before. `null` and `typeof(void)` as the one type declare an event without arguments, as they did. `SendAsync("userJoined", name, count)` is common, and one payload type could not describe it.
3. **The client's name of an event** is the event name with an upper-case first letter, and each word after a character no identifier has upper-case too (`order-changed` is `OrderChanged`), so that `on…` reads as one name; `InvocationName` keeps the event name. Its parameters are `payload`, or `payload1`, `payload2`, …, and never nullable: `typeof` has no `?`. *(Since #474 one of a nullable value type is: `typeof(int?)` is a type of its own, see the addendum of 2027-01-02 of [ADR 0002](0002-nullability-optionality-orthogonal.md).)*
4. **An event of a name the hub has already is not added again, with `SW3005`:** the receiver interface wins over an attribute, and the first attribute over a later one; names are compared without regard to case, as the TypeScript client of SignalR does. A name that gives no client name (no letter) is `SW3005` too.
5. **A plain `Hub` that declares no events is warning `SW3006`.** Its `SendAsync` calls are not read: a call site is no declaration (ADR 0019's "no call-site inference" holds for hubs as well), and a name or a payload built at run time could not be read anyway. A hub that sends nothing says so with `[HubReceiver]` and an interface without methods.
6. **`[HubReceiver]` on a base hub counts** (the attribute is inherited); the most derived one wins.

The note of the decision above is superseded: all three paths are implemented, and the requirement is reported, not enforced.

## Addendum (2026-11-25): where a hub is mapped (#64)

Only `MapHub<T>("literal")` with one argument was read; every other form fell back to `/hubs/{name}`, and a route group's prefix was dropped, so the .NET façade connected to a wrong URL (404, or an `UriFormatException` for a path without `/`) without a warning. `HubRouteRoundTripTests` connects to a hosted backend at each form:

| `Map(app)` | Served at |
|---|---|
| `MapHub<T>("/rt/literal")`, `MapHub<T>("/rt/options", o => …)` | `/rt/literal`, `/rt/options` |
| `MapHub<T>(Paths.Const)` with `const Const = Root + "/const"` | `/rt/const` |
| `MapHub<T>("rt/slashless")` | `/rt/slashless` |
| `app.MapGroup("/rt").MapHub<T>("/group")` | `/rt/group` |
| `var api = app.MapGroup("/api").WithMetadata(…); var v1 = api.MapGroup("v1/"); v1.MapHub<T>("nested")` | `/api/v1/nested` |
| `app.MapGroup("/grp").MapHelper()` with `MapHelper(this IEndpointRouteBuilder e) => e.MapHub<T>("/inner")` | `/grp/inner` |
| `UsePathBase("/base")` in front of `MapHub<T>("/hubs/based")` | `/hubs/based` and `/base/hubs/based` |
| `app.MapApi().MapHub<T>("/helper")` with `MapApi(this IEndpointRouteBuilder e) => e.MapGroup("/api")` | `/api/helper`, not `/helper` |
| `var g = app.MapGroup("/first"); g = app.MapGroup("/second"); g.MapHub<T>("/r")` | `/second/r`, not `/first/r` |
| `app.Map("/branch", b => { b.UseRouting(); b.UseEndpoints(e => e.MapHub<T>("/b")); })` | `/branch/b`, not `/b` |
| `MapHub<T>("/twice/one")` and `MapHub<T>("/twice/two")` | both |
| `MapHub<T>("/old")` in a method nobody calls | nowhere |

1. **`HubRouteDetector` reads every `MapHub` call that binds to SignalR's `HubEndpointRouteBuilderExtensions.MapHub<THub>`** (by its name where the model cannot bind it), in the backend and in the projects it references, each tree with the semantic model of the compilation that owns it. The pattern is read with `GetConstantValue`, with and without the options lambda, named or positional; the static form of the call too.
2. **The builder is followed back to the application:** a `MapGroup(constant)` adds its prefix, a convention of the group (`RequireAuthorization()`, `WithMetadata(…)`) passes it on, a local variable is followed to its initializer, the parameter of `UseEndpoints(e => …)` is the application, and the parameter of a helper method is followed through the calls of the helper (four helpers deep), as the route groups of `MapControllers()` are read for authorization (ADR 0032, section 8). The parts are joined with one `/`, behind a leading `/`.
3. **A path that cannot be read is null in the IR** (`HubContract.RoutePath` becomes `string?`, IR change), with `SW3007`. The façade then throws when the hub's connection is built, instead of connecting to a URL the hub is not at. A route parameter in the path counts as unreadable: a client does not know its value.
4. **A hub without any `MapHub` call keeps the default `/hubs/{name}`,** now with `SW3008`: the default can be right, and backends rely on it, but nothing said so.
5. **Both warnings are for .NET targets only.** The TypeScript family has the caller pass the URL; a warning about a URL it never uses would fail its runs for nothing. (Note: since [ADR 0037](0037-typescript-client-entry-point.md), decision 5, they are reported for every target, and so is `SW3009`: the entry point of the TypeScript family takes a hub's URL from its route as well.)
6. **Of several calls for one hub, the first in the source whose path is read counts,** and where they map it at different paths `SW3009` names them all. The hub is served at each, so the façade's URL is right; the warning says which one it is, since a deployment may expose only one.
8. **Only the code that runs at startup counts,** found as the service registrations are (ADR 0032, section 9): the program, a class named `…Startup`, the methods they call. A `MapHub` in a method nobody calls mapped nothing, and an earlier one of them won over the call that runs.
9. **A route builder is followed only where that is sound.** A call of the framework that returns the builder it is called on (a convention: `RequireAuthorization()`, `WithMetadata(…)`) passes it on; `MapGroup` of the framework adds its prefix; a helper of the backend is read through its body where that is one returned expression, with the call's arguments for its parameters; any other call is `SW3007`. A local is followed to its initializer only where it is never assigned again. The lambda of `UseEndpoints` stands for the builder it is called on, the lambda of a branch `Map("/path", …)` adds the branch's path; another lambda (`MapWhen`) is `SW3007`.
7. **`UsePathBase` is not read:** the path without the base reaches the hub.

## Addendum (2026-11-25): a hub's URL in the façade's options (#79)

The façade built each hub's URL as `BaseAddress` plus the path that was read, with no way to change it for one hub: a path the detector cannot read (#64), a path from configuration, a hub on another host or behind a reverse proxy's prefix. The TypeScript family has the caller build the connection with the URL (`create<Hub>HubClient(connection)`), or take it as `url` (`use<Hub>Hub`), so it has nothing to add. (Note: since [ADR 0037](0037-typescript-client-entry-point.md) the TypeScript family has an entry point that resolves the hubs' URLs, with `path` and `url` per hub as counterparts of the two options below.)

1. **`HubClientOptions` gains `string? Path` and `Uri? Url`** (generated-output addition). The URL is `Url` (a relative one resolved against `BaseAddress`), else `BaseAddress` and `Path ?? <the path that was read>`, joined with one `/`; a path segment of `BaseAddress` stays. The defaults are null, so a façade without them connects as before. The token and the other per-hub options apply to every URL alike.
2. **A hub whose path was not read (`SW3007`)** throws when its connection is built unless one of the two is set, and the message names them.
3. **Not added:** a hub-to-path key in `signweave.yaml`. The option is set where the client is configured, which is where the URL of a deployment is known.

## Addendum (2026-11-25): parameter names a client cannot write as they are (#173)

A hub method's or an event's parameter was written with its name everywhere. `SendAsync(string event, …)` and `remove(delete: string)` did not compile, `FindAsync(string ct, CancellationToken ct = default)` declared `ct` twice, and a TypeScript parameter `connection` or an event's `handler` hid what the generated method calls. `HubParameterNameRoundTripTests` shows that SignalR passes the arguments by position, so a parameter's name is the client's alone.

1. **.NET:** every parameter is written with `CSharpIdentifier` (a keyword with its `@`, #235). The names the method adds step aside, as in a REST method (#159): the cancellation token is `ct`, else `__ct`; the field `_connection` and the method `EnsureStartedAsync` are reached with `this.` past a parameter of their name. A receiver event's handler is a delegate type and names no parameter.
2. **TypeScript:** a reserved word (strict mode's included, with `await`, `arguments` and `eval`) and a name the generated method uses itself (`connection`; in an event also `handler`) gets a trailing underscore, and more until no other parameter has it, in the interface and in the factory alike. The rule is stable: it depends on the parameter's name only. Reserved words in other positions (a type's name) are #243.
3. **The Vue composable and the React hook** declare no names in the hub client's methods, so nothing is renamed there.

## Addendum (2026-11-25): methods SignalR refuses besides two of one name (#253)

A generic hub method (`Task<T> Echo<T>(T value)`) and one with a parameter passed by reference (`out`, `ref`, `in`, `ref readonly`) were emitted; the clients of a generic one did not compile (`T` unknown). `RefusedHubMethodPremiseTests` hosts such a hub: SignalR refuses it when `MapHub` runs, before any connection, with `NotSupportedException: Method 'Echo' is a generic method which is not supported on a Hub.` or `ArgumentException: Type must not be ByRef`, so the application does not start. A `params` array is an ordinary parameter.

1. **Such a method is left out of the client with `SW3004`,** which now stands for every method SignalR refuses: two of one name, a generic method, a parameter passed by reference. Its message says which and quotes SignalR. The other methods stay, as for two of one name.
2. **Not covered:** a receiver interface's events. SignalR builds the typed client proxy without complaint for a generic event, and fails at the first `Clients` access for one with a parameter passed by reference; the clients still get both.

## Addendum (2026-11-25): events no client can subscribe to (#258)

The addendum for #253 left a receiver interface's events out of its rule, and the clients of a generic event did not compile (TypeScript: `Cannot find name 'T'`; .NET: CS0246). `RefusedReceiverEventPremiseTests` hosts a `Hub<T>` whose interface has such an event; the hub is mapped and connected to in each case:

| The event | SignalR |
|---|---|
| `Task Notify<T>(T value)` | sends `Notify` with the value it is called with: `5` for `Notify(5)`, `"five"` for `Notify("five")` |
| `Task Bump(ref int n)`, `in int`, `ref readonly int` | the typed client throws at the first use of `Clients`: `InvalidOperationException: Cannot generate proxy implementation for 'Backend.IOddEvents.Bump'. Client proxy methods must not have 'ref' parameters.` |
| `Task TryGet(out int n)` | the same, with `'out' parameters` |

1. **Such an event is left out of the client with `SW3004`,** whose title now covers events too. A generic event has no type a client could receive it as, and a client cannot declare a handler that takes a reference; with one by reference, SignalR's typed client sends none of the interface's events, so the warning says so. The other events stay, as the other methods do. The IR is unchanged.
2. **The same holds for the interface of a `[HubReceiver]`,** which has no typed client of SignalR's: it describes what the hub sends, and no client can subscribe to either kind as it is declared.
3. **Not changed:** the types such an event names are still followed into the type graph, as those of a hub method that is left out are.

## Addendum (2026-11-25): an absolute URL as `Path` (#255)

`Path` is a path behind `BaseAddress`, and an absolute URL given there was appended to it (`http://host/http://other/hub`), so the connection failed with an error that did not say why. The façade now throws an `ArgumentException` (parameter `Path`) that names `<Hub>Hub.Url` when it builds the hub's connection, for a `Path` that is no path behind the base address, by a rule that looks at the text only:

- **an absolute URL:** a URI scheme (RFC 3986: a letter, then letters, digits, `+`, `-`, `.`) followed by `://`;
- **a URL without its scheme:** a `Path` that starts with `//` (or `\\`), which a link would read as a host;
- **nothing:** an empty or blank `Path`, which would say the base address itself; null is the path that was read.

Everything else is a path, a `:` in it as well (`/hubs/a:b`, `localhost:5311/hubs/x`, which a URI parser would read as the scheme `localhost`), and one leading `/` is trimmed as before. The helpers are a class of their own (`HubUrls`), not members of the hubs' class, whose members are named after the hubs: a hub called `HubUrl` clashed with the helper of that name (CS0102).

The neighbouring case stays as decided in point 1 of the addendum for #79, and is documented with examples: a relative `Url` is resolved as a link is, so against a base address without a trailing slash it replaces the last segment, and one with a leading `/` replaces the whole path. `HubUrlOptionRoundTripTests` pins both against a hosted hub.
