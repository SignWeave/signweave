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
3. **The client's name of an event** is the event name with an upper-case first letter, and each word after a character no identifier has upper-case too (`order-changed` is `OrderChanged`), so that `on…` reads as one name; `InvocationName` keeps the event name. Its parameters are `payload`, or `payload1`, `payload2`, …, and never nullable: `typeof` has no `?`.
4. **An event of a name the hub has already is not added again, with `SW3005`:** the receiver interface wins over an attribute, and the first attribute over a later one; names are compared without regard to case, as the TypeScript client of SignalR does. A name that gives no client name (no letter) is `SW3005` too.
5. **A plain `Hub` that declares no events is warning `SW3006`.** Its `SendAsync` calls are not read: a call site is no declaration (ADR 0019's "no call-site inference" holds for hubs as well), and a name or a payload built at run time could not be read anyway. A hub that sends nothing says so with `[HubReceiver]` and an interface without methods.
6. **`[HubReceiver]` on a base hub counts** (the attribute is inherited); the most derived one wins.

The note of the decision above is superseded: all three paths are implemented, and the requirement is reported, not enforced.
