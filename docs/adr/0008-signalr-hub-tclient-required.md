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
