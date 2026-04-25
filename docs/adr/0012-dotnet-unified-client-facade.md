# ADR 0012 — .NET adapter emits a unified-client façade

## Status
Accepted.

## Context
The .NET adapter today emits one `<Resource>Client` per REST controller and one `<Hub>HubClient` per SignalR hub, and consumers wire them up themselves. This pushes three responsibilities onto consumers:

1. **HubConnection construction.** Consumers must create `HubConnection` via `HubConnectionBuilder`, decide on its lifetime, and pass it into the generated client. Forces them to know the SignalR-client API even when they only want to call typed methods.
2. **DI lifetime.** With the per-client model there is no obvious correct registration. The current Blazor sample uses `AddTransient<Func<IOrderTrackingHubClient>>` which builds a fresh `HubConnection` per page-instance — wasteful, breaks server-side `Clients.Caller`/`Clients.User` targeting consistency across page navigations, and leaks if disposal is missed.
3. **Cross-cutting concerns.** No place to plug auth, JSON-options overrides, or per-hub configuration centrally. The Vue/React adapters already plumb `accessTokenFactory` for hubs; .NET has nothing comparable, and REST has nothing at all.

## Decision
Generate a top-level `<Project>Client` façade exposing `Rest.{Controller}` and `Hubs.{Hub}` groupings. Singleton-friendly DI extension method (`Add<Project>Client`). Lazy-init for sub-clients and HubConnections. Idempotent connect/disconnect via `SemaphoreSlim`-gated `EnsureStartedAsync`. First-class bearer-token auth via `AccessTokenProvider` — REST through a generated `BearerTokenDelegatingHandler`, SignalR through `WithUrl(opts => opts.AccessTokenProvider = ...)`. Mid-session token-rotation supported via `RestartAsync` on each hub wrapper. Drop the `HubConnection Connection { get; }` leak property; expose `ConnectionId`, lifecycle wrapper-methods (`OnReconnecting`/`OnReconnected`/`OnClosed`), `State`, and `StartAsync`/`StopAsync`/`RestartAsync` instead.

## Consequences
- Breaking change in alpha (acceptable, no commitment to backwards compatibility before 1.0). Consumers migrate from `new OrdersClient(http)` + `new OrderTrackingHubClient(connection)` to `services.AddSampleBackendClient(...)` + `Client.Rest.Orders.X` / `Client.Hubs.OrderTracking.X`.
- Auth becomes a one-liner for bearer-token scenarios.
- DI lifetime is correct by default (singleton + lazy connection).
- Per-hub generated clients (`OrderTrackingHubClient`, etc.) remain publicly constructable for tests / advanced scenarios.
- Cookie-auth and API-key remain documented escape hatches (`ConfigureHttpClient` / per-hub `Configure`), not first-class options.
- Streaming (`IAsyncEnumerable<T>` / `ChannelReader<T>`) is the only legitimate use case requiring direct `HubConnection` access today; documented as a known limitation pointing at a post-beta streaming integration item.
