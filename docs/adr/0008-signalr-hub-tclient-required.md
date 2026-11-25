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
