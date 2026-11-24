# ADR 0012: The .NET adapter emits a unified-client façade

Date: 2026-04-25
Status: Accepted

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

## Disposal protocol (added in alpha.2 hardening)

Hub-client disposal must coordinate with concurrent `EnsureStartedAsync` / `RestartAsync` callers so that the underlying `HubConnection` and the `SemaphoreSlim` gate are not torn down underneath an in-flight server-method invocation. The generated `DisposeAsync`:

1. Early-returns if `_disposed` is already set (idempotent).
2. Sets `_disposed = true` immediately. Subsequent gate-callers re-check this flag both at the fast path AND after acquiring the gate, and throw `ObjectDisposedException` cleanly.
3. Acquires the gate (`WaitAsync()` without `CancellationToken`) before stopping the connection — this drains any caller already past the fast-path so the connection is stopped only once everyone has released.
4. Stops + disposes the underlying `HubConnection` while holding the gate.
5. Releases the gate, then disposes the gate. `EnsureStartedAsync.finally` defensively wraps `_connectGate.Release()` in `try { … } catch (ObjectDisposedException) { }` to absorb the last-caller race where dispose has already torn the gate down.

`RestartAsync` likewise holds the gate around its stop→start sequence (using the low-level `_connection.StopAsync` / `_connection.StartAsync` directly to avoid re-entering the gate via the wrapper methods), so a concurrent `InvokeAsync` cannot observe a `Connected` state between stop and start. The two wrapper methods `StartAsync` and `StopAsync` themselves remain plain entry points for direct consumer use; their idempotency comes from `EnsureStartedAsync` (Start) and an explicit `Disconnected` early-return (Stop).

`ObjectDisposedException` uses `GetType().FullName` so the same emitter shape works for every generated hub class without per-hub substitution.
