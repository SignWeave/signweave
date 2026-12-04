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

## Addendum (2026-12-04): a façade named like a controller's or a hub's client (#313)

The façade is `<Name>Client` with the interface `I<Name>Client`, both in the root namespace. The file that declares them imports the namespaces of the REST clients (`Rest`) and the hub clients (`Hubs`). A controller's client is `<Controller>Client` with `I<Controller>Client`; a hub's is `<Hub>HubClient` with `I<Hub>HubClient`. In that file, a type of the root namespace hides an imported type of the same name, and two imported types of the same name are ambiguous. Each of these cases gave a client that did not compile, and no warning was given:

| Backend | Clash | Error |
|---|---|---|
| `ShopController` in a project `Shop` | the façade `ShopClient` is the controller's client | CS1729, CS1503 |
| `IShopController` in a project `Shop` | the façade's interface `IShopClient` is the controller's client | CS0144 |
| `ShopController` in a project `IShop` | the façade `IShopClient` is the interface of the controller's client | CS0029 |
| hub `ChatHub` in a project `ChatHub` | the façade `ChatHubClient` is the hub's client | CS1503 |
| `ChatHubController` and hub `ChatHub`, any project | the controller's and the hub's clients are both `ChatHubClient` | CS0104 |
| `IChatHubController` and hub `ChatHub`, any project | the controller's client `IChatHubClient` is the interface of the hub's client | CS0104 |

1. **`Api` is added to the façade's root while `<Root>Client` or `I<Root>Client` is the name of a controller's or a hub's client or of its interface:** `ShopApiClient`, `IShopApiClient`, `ShopApiClientOptions`, `ShopApiRestClients`, `ShopApiHubClients`, `AddShopApiClient`. A project `Orders` with an `OrdersController` and an `OrdersApiController` gets `OrdersApiApiClient`. The façade's other names (`<Root>RestClients`, `<Root>HubClients`, `<Root>ClientOptions`, `<Root>ClientServiceCollectionExtensions`) need no check: every client's name ends in `Client`. Names are compared with their case, as C# compares them.
2. **A controller's client and a hub's client that share a name are written with their namespace in the façade's file** (`global::Shop.Client.Rest.IChatHubClient`). The shared name can be the class or the interface of either one. Both are clients, and neither can move aside without renaming a client that callers already use. Only these two are written this way; every other line of the file stays as it was.
3. **The controller's and the hub's clients keep their names** (`ShopClient`, `client.Rest.Shop`). They are what a caller reaches most often, and they follow the backend's names everywhere else.
4. **A `clientName` of the configuration follows the same rule.** A configured name that collides never compiled, so nothing that worked changes; the reference says that `Api` can be added.
5. **Nothing else changes:** a backend without such a name gets the same files, byte for byte (the snapshots of the sample backends). `RootNameCollisionTests` (.NET, TypeScript, Vue, React) generate the clients of one backend under the project names `Shop`, `Orders`, `Basket`, `IShop`, `ChatHub` and others, compile or type-check them, and call every controller and the hub through the .NET façade against the hosted backend.
6. **The TypeScript family's root can differ.** Its entry point (ADR 0037) checks the controllers' and the hubs' names, without their case, because its names become file names. The .NET rule checks the client types' names, with their case. A project `my-shop` with a `MyShopController` gets `createMyshopApiClient` but `myshopClient`, and `clientName` names only the .NET façade.
7. **Still possible, and left to the caller:** a type of the backend's contracts named like the façade (a DTO `ShopApiClient`) lives in the `Contracts` namespace and does not break the client. Code that imports the root namespace and `Contracts` together gets CS0104 where it names that type; it writes the namespace or an alias there. The same holds for code that imports `Rest` and `Hubs` together and names a client the two share (`ChatHubClient`).
8. **Rejected:** renaming the controller's client (`ShopControllerClient`): it would differ from the TypeScript family, and from the name of the property in `Rest`. Writing every client's full name in the façade's file instead of moving the façade aside: code that imports the root namespace and `Rest` would get CS0104 when it names `ShopClient`. A diagnostic without a rename: the generator knows the collision and can avoid it.
