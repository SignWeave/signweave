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

## Addendum (2026-11-25): the HTTP pipeline (#89)

The façade created its `HttpClient` on an `HttpClientHandler` of its own, and `ConfigureHttpClient` could not reach the handler chain: no `DelegatingHandler` (logging, correlation, another authentication scheme, resilience), no primary handler of the caller's (a proxy, client certificates, `SocketsHttpHandler`, a test server), no `IHttpClientFactory`, no `HttpClient` of the caller's. `HttpPipelineRoundTripTests` hosts a backend in memory, which only its own handler reaches, and counts what passes a handler of the test's; `JwtBearerRoundTripTests` sends the token through a caller's client to a JWT backend.

1. **The token is set on each request, by the REST clients** (`RestRequests`, given to them by the façade), not by a `DelegatingHandler`: an `HttpClient` sends a request once (it marks it as sent), so no handler of the façade could stand in front of a client of the caller's, and one path serves both. The provider is asked for each request that has no `Authorization` header of its own (a header parameter); its token wins over a default `Authorization` header of the caller's client, a token of null leaves that header in place. `Auth/BearerTokenDelegatingHandler.cs` is no longer generated (it was internal). `GetAsync`/`DeleteAsync` calls became `SendAsync` of a request, so every request passes there.
2. **`HttpMessageHandler` (`Func<HttpMessageHandler>?`) in the options** (generated-output addition) is the handler the requests go through, asked for when the REST clients are first used, not in the constructor. Each hub connection gets it as SignalR's `HttpConnectionOptions.HttpMessageHandlerFactory`, which SignalR calls whenever the connection connects (start, `RestartAsync`, a reconnect) and whose result it disposes when the connection stops: the negotiation, long polling and server-sent events go through it, WebSockets do not (SignalR builds them from the connection's own options, and tries them first, against the real host). A test server, a proxy or certificates are what a user wants for the hubs too, which is why one option serves both.
3. **Ownership:** a handler belongs to whoever asked for it; the façade hands each out wrapped, and the wrapper's disposal disposes it and takes it off the handlers in use. A function that returns a handler still in use (it would be disposed under its other user) is an `InvalidOperationException` that says so. `DisposeHttpMessageHandlers = false` shares one instead, such as the one `IHttpMessageHandlerFactory.CreateHandler` hands out for its handler lifetime: then none is disposed and none is refused.
4. **`HttpClient` (`HttpClient?`) in the options** is a client of the caller's that the REST clients send with. The façade never changes it: no `BaseAddress` is assigned (a client that has sent requests refuses that); where it has none, the requests get absolute URLs from `BaseAddress` of the options. Its `BaseAddress` and that of the options: both set and different is an `ArgumentException` naming both; the one that is set serves REST and the hubs alike. The façade neither disposes it nor calls `ConfigureHttpClient` on it. The hubs do not use it: SignalR takes a handler, and a client's `Timeout` would end long polling and server-sent events.
5. **Dependency injection** gets no new method. `Add<Name>Client` configures the options with `services.Configure`, and the façade is built from `IOptions<…>`, so `services.AddOptions<…>().Configure<IHttpMessageHandlerFactory>(…)` plugs a named client of the factory in; the generated project takes no dependency on `Microsoft.Extensions.Http`.
6. **Rejected:** registering the façade as a typed client (`AddHttpClient<T>`): typed clients are transient, and one captured by a singleton defeats the factory's handler rotation; a client from the factory per REST call: the REST clients hold one `HttpClient` each. A singleton façade keeps its REST handler for its lifetime; the reference says to give the named client a `SocketsHttpHandler` with `PooledConnectionLifetime` and an infinite handler lifetime for that. Also rejected: a token handler for the façade's own client next to the per-request token for a caller's, two paths for one rule.
7. **Unchanged:** without the options the requests are what they were (netstandard2.0, net8.0, net10.0 alike).
