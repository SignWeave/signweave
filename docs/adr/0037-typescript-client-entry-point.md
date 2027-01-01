# ADR 0037: The TypeScript family gets one entry point, provided to Vue and React

Date: 2026-11-25
Status: Accepted

## Context

ADR 0012 gave the .NET client one entry point: a façade with one options object (base address, token provider, per-hub path or URL, a handler), the REST clients as properties, the hub clients with a shared lifecycle, and a restart after the token changed. The TypeScript family had the parts and no whole (#88):

- **REST:** one factory per controller, `create<Controller>Client(adapter)`, and since ADR 0034 a shipped adapter. Each application created the adapter, passed it to every factory or composable, and put the token into its `headers`.
- **Hubs:** `create<Hub>HubClient(connection)` over a connection the caller built, with the URL and the token, a second time. The Vue composable and the React hook built a connection per component instance: the problem ADR 0012 fixed for .NET (wasted connections, `Clients.Caller` targeting that breaks across navigations).
- **Vue, React:** no place to configure the backend once. An application adopting SignWeave asked for a `provide`/`inject` entry point.

What is read from the backend already covers what such an entry point needs: the controllers and hubs, and since #64 the path of each hub's `MapHub` call.

## Decision

1. **`client.ts` with `create<Root>Client(options)`**, generated when the model has REST clients or hubs. `<Root>` is the backend project's name as an identifier, as for the .NET façade (`SampleBackend`: `createSampleBackendClient`, `SampleBackendClient`, `SampleBackendClientOptions`). The TypeScript files are flat modules and one folder of composables, so where a controller or a hub already has a name the entry point would take (`createOrdersClient` of an `OrdersController` in a backend `Orders`, or `create<Hub>HubClient`), `Api` is appended until none has. The rule depends on the model only, so the name is stable.
2. **What it returns:** `adapter`, the one HTTP adapter of every REST client; `rest.<controller>`, the clients of `rest-client.ts`, created once on it; `hubs.<hub>`, one `SharedHub` per hub; `stop()`, which stops every hub connection it created. Keys exist only for what the backend has: without hubs there is no `hubs`, no hub option and no import of `@microsoft/signalr`; without REST no adapter and no HTTP options.
3. **Options:** `baseUrl` (required, for REST and the hubs), `accessTokenFactory`, the shipped adapter's `headers`, `credentials` and `onUnauthorized`, or an `adapter` of the caller's; per hub `path`, `url`, `autoReconnect` (default true) and `configure(builder)`; `configureHubs(builder)` for all, after the hub's own, as `ConfigureAllHubs` is in .NET.
4. **One token source.** `accessTokenFactory` is asked for every REST request that has no `Authorization` header of its own (a header parameter), and wins over one of `headers`, as `AccessTokenProvider` does in .NET (ADR 0012, addendum, decision 1). *(Note: with the shipped adapter it is asked for a request with such a header as well, and the request's own header is what is sent. Only next to an adapter of the caller's is it not asked for one.)* It is SignalR's `accessTokenFactory` of every hub connection, which asks for it whenever it connects. With an adapter of the caller's it is added to that adapter's requests the same way, and the shipped adapter's options are refused next to it with a `TypeError` instead of being ignored.
5. **Hub URLs as the .NET façade resolves them:** the hub's `url` (a relative one against an absolute `baseUrl`, as a link), else `baseUrl` and the hub's `path`, or the path read from `MapHub`, joined with one `/`. A `path` that is empty, names a host or is an absolute URL is a `TypeError` that names `url`, with the façade's wording. A hub whose path could not be read has none, but it is in `hubs` all the same, so a component that uses it can be created; its `start()` rejects with a `TypeError` that says to set `path` or `url`, and `error` holds it. The warnings about a hub's route (`SW3007` unreadable, `SW3008` assumed at `/hubs/{name}`, `SW3009` mapped twice) are reported for the TypeScript family as well, since its URLs are now resolved from the route too; their texts name the generated client, not the façade alone.
6. **Shared hub connections.** `hubs.<hub>` is created at its first use and is the same object afterwards; nothing connects before `start()`. `start()` is idempotent (a start under way is that start, a connection that is up does nothing) and rejects with the error a start failed with; `stop()` also stops a starting connection, and a start it ends resolves; `restart()` is stop and start, for a changed token, as `RestartAsync`. `state`, `error`, `connectionId` and `onStateChanged(listener)` (unsubscribable) describe it, and `connection` hands out the SignalR connection for what the typed client lacks, such as streams. Start and stop are explicit, as in .NET: a consumer that leaves ends its subscriptions, not the connection. No reference counting.
7. **Vue:** `composables/use<Root>Client.ts` with `<Root>ClientPlugin` (`app.use(plugin, client)`), `provide<Root>Client(client)` for a subtree, `use<Root>Client()`, which throws a clear error outside `setup()`/`app.runWithContext()` and where nothing is provided, and `<Root>ClientKey`. The plugin stops the client's hubs when the application is unmounted (`app.onUnmount`, looked up, Vue 3.5 and later); `{ stopHubsOnUnmount: false }` keeps them for a client several applications share. Code outside a component passes the client on or imports it from the module that creates it. **React:** `hooks/use<Root>Client.ts` with `<Root>ClientProvider`, `use<Root>Client()`, which throws outside a provider, and `<Root>ClientContext`.
8. **The existing composables and hooks take the provided client by default, in a shape of their own.** Each keeps its signature and gains an overload: `use<Controller>Client()` (Vue, React) is `rest.<controller>` of the provided client, `use<Controller>Client({ adapter })` / `use<Controller>Client(adapter)` a client of its own as before; `use<Hub>Hub(options?: UseShared<Hub>HubOptions)` follows `hubs.<hub>`, `use<Hub>Hub(options: Use<Hub>HubOptions)` (with its `url`) builds a connection of its own as before. The shared options have `url?: never` and `accessTokenFactory?: never`, so a token without a URL, a URL that may be `undefined` and an adapter that may be `undefined` stay compile errors instead of switching the mode unnoticed. The wrappers throw an error that names the wrapper where no client is provided.
9. **The client of a shared hub is never null.** The wrapper hands out a view of `hubs.<hub>.client` (`trackedHubClient` in `client.ts`, a `Proxy` that keeps the generated typed `on…` methods): a handler registered through it at any time, before or after the connection is up, lives on the shared connection across reconnects and restarts, and what is still registered through it is removed when the scope ends or the component unmounts; each `on…` still returns its unsubscribe (React: register in an effect and return it). `state` alone tells whether the connection is up; the React hook takes its first `state` from the shared connection, so a component mounted on a connection that is up renders `Connected` at once. The client of a connection of the wrapper's own stays `null` until it is up, as before: its connection is the wrapper's, and a non-null type there would change code that compiled.
10. **No module-level state** in the generated code: the injection key and the React context are constants, every client is created by a call. One per application, on a server one per request.

## Consequences

- An application configures the backend once; the Vue and React samples, and `auth-vue` for its token, now do so.
- A backend that uses none of it gets output that only adds: `client.ts`, `composables/use<Root>Client.ts` or `hooks/use<Root>Client.ts`; the composables and hooks gain imports, an overload and a branch. The output of the `dotnet` adapter is unchanged.
- **`@microsoft/signalr`** stays optional for a backend without hubs: `client.ts` imports it only when there are hubs, as `hub-client.ts` does. With hubs, `client.ts` imports `HubConnectionBuilder` as a value, so a bundle that uses the entry point contains SignalR even where it calls REST only; an application that wants REST alone from a backend with hubs keeps using `create<Controller>Client`, whose module does not import it.
- **The warnings about a hub's route** for TypeScript targets are new warnings in existing runs: breaking for `--warnings-as-errors` and baselines, which the changelog says how to adapt to (map the hub with a constant path, or accept the warning).
- A project that names a controller after itself gets an entry point with `Api` in its name; the documentation says so.
- The names are compared without their case (#313): they become file names, and on a file system that ignores case, `useMyshopClient.ts` of a project `my-shop` and `useMyShopClient.ts` of a `MyShopController` are one file. That project gets `createMyshopApiClient`. A project whose root differed from a controller's name in case only gets `Api` now.
- Since #313 the .NET façade also adds `Api` where it shares a name with a client (ADR 0012, addendum): a project `Shop` with a `ShopController` gets `createShopApiClient` and `ShopApiClient`. The two roots can still differ: the .NET rule compares client type names with their case, and the target option `clientName` names only the .NET façade.

## Rejected

- **A dynamic `import("@microsoft/signalr")`** at the first start, so a REST-only bundle of a backend with hubs would not contain SignalR: subscriptions before the start, which the guides recommend, would need a queue, and neither the typed client nor `connection` could be handed out at once. Revisit with a bundler-specific split if the size matters to someone.
- **Reference-counted starts and stops** across components (the issue's open question): a component that unmounts while another starts would stop or delay the connection, and the .NET façade has no such rule. Explicit `start`/`stop`/`restart` it is.
- **`createClient` without the project's name:** two backends' entry points in one application would clash, and the .NET façade is named after the project.
- **A hard error for a controller named like the project:** it would stop the generation of backends that generated before.
- **Lifecycle members on the hub's typed client itself** (as the .NET hub client has them): `start`, `stop`, `state` would collide with hub methods of those names; the typed client is `SharedHub.client`.
- **Ignoring the shipped adapter's options next to an adapter of the caller's:** a setting without effect, without a word.
- **One options type with an optional `url` and `adapter`:** `useHub({ accessTokenFactory })` compiled, dropped the token and took the shared connection, and threw without a provider.
- **A client of the shared hub that is `null` until it is connected:** a handler attached in a `watch` without `immediate` registered nothing on a connection that was up already, and then did after a restart.

## Addendum (2026-12-09): `baseUrl` next to an adapter of one's own (#360)

Amends decision 3, "`baseUrl` (required, for REST and the hubs)".

**Context.** With an adapter of the caller's, `baseUrl` was only checked for `?` and `#` and not used for REST: the adapter brings its own base URL. A caller passed a placeholder (`baseUrl: "http://unused.invalid"`).

**Decision.** Where the backend has REST controllers (where `adapter` exists), `create<Root>Client` gets one more overload, placed **first**:

```ts
export type SetByYourAdapter = { readonly "set by an adapter of yours": never };

export function create<Root>Client(
    options: Omit<<Root>ClientOptions, "baseUrl" | "adapter" | "headers" | "credentials" | "fetch" | "onUnauthorized" | "shouldRefresh" | "sessionKey" | "onResponse">
        & {
            baseUrl?: string;
            adapter: HttpAdapter;
            headers?: never;
            credentials?: never;
            fetch?: HttpAdapterOptions["fetch"] & SetByYourAdapter;
            onUnauthorized?: HttpAdapterOptions["onUnauthorized"] & SetByYourAdapter;
            shouldRefresh?: HttpAdapterOptions["shouldRefresh"] & SetByYourAdapter;
            sessionKey?: HttpAdapterOptions["sessionKey"] & SetByYourAdapter;
            onResponse?: HttpAdapterOptions["onResponse"] & SetByYourAdapter;
        },
): <Root>Client;
export function create<Root>Client(options: <Root>ClientOptions): <Root>Client;
```

As emitted since ADR 0043 (`onResponse` since #369, `fetch` since #402, `shouldRefresh` since #401, `sessionKey` since #432): the hooks are refused with its own function type and a member no function has, not with `never`, so that a hook such as `() => handled` keeps its literal result type for the second overload. #360 wrote `onUnauthorized?: never`.

- **`<Root>ClientOptions` is unchanged**, `baseUrl: string` included: code that reads `options.baseUrl`, extends the interface or passes a variable typed with it compiles as before.
- **The adapter overload is first,** so `Parameters<typeof create<Root>Client>`, which reads the last overload, is still `[<Root>ClientOptions]`.
- `{ adapter }` compiles; `{}` does not (no overload matches, and the message names both); an adapter that may be `undefined` takes the second overload, as before; `{ baseUrl, adapter, headers }` takes the second overload and throws the `TypeError` it threw before.
- **Hubs without `baseUrl`:** a hub without its `url` is in `hubs` all the same, as one whose path could not be read is (decision 5); its `start()` rejects with `TypeError: The hub <name> has no URL: set baseUrl, or hubs.<name>.url.`, and `error` holds it. An absolute `url` works; a relative one is left to the browser, as with a relative `baseUrl`.
- **A caller without types** that leaves out `baseUrl` and `adapter` gets `TypeError: baseUrl is required unless an adapter of yours is given (adapter).` where it got an unrelated one from `createHttpAdapter` before.
- A backend with hubs only has no adapter, and `baseUrl` stays required.

**Consequences.** Nothing changes for a call that passes `baseUrl`. `typescript-eslint`'s `unified-signatures` reports the two overloads, as it reports those of a REST wrapper (decision 8); the documented exception (`ignoreOverloadsWithDifferentJSDoc`) allows both.

**Rejected.** *A discriminated union of the options:* `<Root>ClientOptions` would change, and code that reads `options.baseUrl`, extends the interface or builds a variable of it would break.
