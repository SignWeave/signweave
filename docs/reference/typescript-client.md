[Documentation](../README.md) › Reference

# The TypeScript entry point

`client.ts` has one function that creates every client of the backend from one set of options: `create<Backend>Client(options)`. It is the counterpart to the .NET façade ([ADR 0037](../adr/0037-typescript-client-entry-point.md), after [ADR 0012](../adr/0012-dotnet-unified-client-facade.md)). The Vue and React adapters add a plugin and a context provider on top of it. The per-controller and per-hub factories stay as they are, and the entry point is built from them.

## Names

The names follow the backend project, as the .NET façade's do: the project `SampleBackend` gets `createSampleBackendClient`, `SampleBackendClient` and `SampleBackendClientOptions`. A character that is no letter, digit or `_` is dropped (`My.Shop` is `MyShop`), and the first letter is upper case.

Where a controller or a hub already has the name the entry point would take, `Api` is appended until none has: a backend `Orders` with an `OrdersController` gets `createOrdersApiClient`, since `createOrdersClient` and `composables/useOrdersClient.ts` are the controller's. The names are compared without their case, because they become file names: a project `my-shop` with a `MyShopController` gets `createMyshopApiClient`, so its `useMyshopApiClient.ts` is not the controller's `useMyShopClient.ts` on Windows or macOS. The .NET façade can have a different root, since it compares C# type names, which keep their case (see the .NET client reference).

A method gets a trailing underscore where its plain name would break the client (#270, #287). Its doc comment says why, so searching for the plain name in the editor finds it. The request is unchanged.

- An action or a hub method `Then` becomes `then_`. A `then` method makes an object a "thenable": `await` would call it, and an `async` function that returns the client would never finish.
- A hub method named like an event's subscription (`OnGot` next to the event `Got`) becomes `onGot_`.
- If the new name is taken too (an action `Then_` next to `Then`), more underscores are added. The method that already had the name keeps it.

## The options

| Option | Meaning |
|---|---|
| `baseUrl` | What stands in front of every path, for REST and the hubs: `"https://api.example.com"`, `"/backend"`, or `""` for the page's own origin. No query, no fragment. Required, except next to `adapter`, which brings its own: it is then only for the hubs, and a hub without it needs its `url` (its `start()` rejects otherwise). |
| `accessTokenFactory` | The bearer token, or `null`, `undefined` or `""` for none. Asked for every REST request, and by a hub connection whenever it connects. An `Authorization` header of the request itself (a header parameter) wins over the token, and the token wins over one of `headers`. Next to an `adapter` of yours it is not asked for a request that has such a header. |
| `headers`, `credentials`, `onUnauthorized`, `shouldRefresh`, `sessionKey`, `onResponse` | As in [`createHttpAdapter`](http-adapter.md), for the REST requests. `headers` gets the request it is asked for, with its method and operation ([The request `headers` gets](http-adapter.md#the-request-headers-gets)); its result is added before the token of `accessTokenFactory`, which wins over an `Authorization` of it. The `request` that `onUnauthorized`, `shouldRefresh` and `onResponse` get has the token of `accessTokenFactory` that went out. `onUnauthorized` and `onResponse` may resolve to `handled` ([Handled responses](http-adapter.md#handled-responses)); `shouldRefresh` says which 401s take part in `onUnauthorized` ([Which 401s take part](http-adapter.md#which-401s-take-part)), and `sessionKey` which session the page is in ([Requests of another session](http-adapter.md#requests-of-another-session)). |
| `fetch` | The function that sends the REST requests in place of the global `fetch`, as in `createHttpAdapter`: for a test with prepared answers, or for a request that outlives the page ([A `fetch` of your own](http-adapter.md#a-fetch-of-your-own)). The hub connections do not use it. |
| `adapter` | An [HTTP adapter of yours](http-adapter.md#writing-your-own-adapter) in place of the shipped one. The token is added to its requests; `headers`, `credentials`, `fetch`, `onUnauthorized`, `shouldRefresh`, `sessionKey` and `onResponse` are refused next to it with a `TypeError`, since they are the adapter's business. With it, `baseUrl` may be left out: `create<Backend>Client({ adapter })`. An adapter that renews the token itself is used without `accessTokenFactory`, or it repeats a request with the old token ([The shipped adapter as `adapter`](http-adapter.md#the-shipped-adapter-as-adapter)). |
| `hubs` | Per hub, by its name in `hubs`: `path`, `url`, `autoReconnect`, `configure`; see below. Only when the backend has hubs. |
| `configureHubs` | Changes the builder of every hub's connection, after the hub's own `configure`: logging, the protocol, the transport. |

The keys are only there where the backend has what they are for: without hubs `hubs`, `configureHubs` and the hub types are left out, and `client.ts` does not import `@microsoft/signalr`; without REST, the HTTP options are left out.

**The bundle:** where the backend has hubs, `client.ts` imports `HubConnectionBuilder` from `@microsoft/signalr`, so an application that uses the entry point has SignalR in its bundle even if it only calls REST. An application that wants REST alone from such a backend creates its clients with `create<Controller>Client(createHttpAdapter(…))` of `rest-client.ts` and `runtime/http-client.ts`, which import nothing of SignalR.

## What it returns

<!-- illustration: an excerpt of the generated client.ts of the sample backend -->
```ts
export interface SampleBackendClient {
    readonly adapter: HttpAdapter;
    readonly rest: {
        readonly orders: restClients.OrdersClientWithUrls;
        readonly restaurants: restClients.RestaurantsClientWithUrls;
        // … one per controller
    };
    sessionChanged(): void;
    readonly hubs: {
        readonly orderTracking: SharedHub<hubClients.OrderTrackingHubClient>;
    };
    stop(): Promise<void>;
}
```

- **`adapter`** is the HTTP adapter every REST client sends through, with the token; for a client you create yourself with `create<Controller>Client(client.adapter)`.
- **`rest`** has one client per controller, by its name with a lower-case first letter. They are the clients of `rest-client.ts`, created once, and each operation has its [URL](#the-url-of-an-operation).
- **`sessionChanged()`** says that another session begins. Call it where a user signs in and where one signs out: a request that was sent before is then not repeated after a 401 as the user who is signed in now ([When the session changes](../guides/authentication.md#when-the-session-changes)). It restarts no hub connection. Next to an `adapter` of yours it calls the one of that adapter, and throws a `TypeError` where it has none.
- **`hubs`** has one connection per hub, created when the hub is first used and the same object for every later use. Nothing connects before `start()`.
- **`stop()`** stops every hub connection the client has created. They can be started again.

As with the options, a member is only there where the backend has what it is for: without hubs there is no `hubs` and no `stop()`, without REST no `adapter`, `rest` and `sessionChanged()`.

There is no singleton: two calls create two clients with nothing in common. Create one per application, and on a server one per request.

## The helpers it exports

Every REST method returns a result: the response arms of its operation and the catch-all arm. Where the backend has REST, `client.ts` also exports what takes such a result apart, so one import is enough:

- **`ok(call)`** gives the body of a success, or throws an `ApiError`.
- **`expectStatus(call, ...statuses)`** gives the arms of the statuses named, or throws an `ApiError`.
- **`ApiError`** and **`isErrorOf`**, the error and its guard, and the types of what an error says: **`HttpOperation`**, [the operation](http-adapter.md#the-context-of-a-401) that was called, and **`ApiProblem`**, [the problem](responses.md#the-problem-of-an-error) the server answered with.
- **`isHandled`**, whether an arm, an `ApiError` or a response was [marked as handled](http-adapter.md#handled-responses); **`handled`**, what a hook returns to mark it; and the type **`ResponseContext`**, what a hook gets, for a hook written on its own.
- The types of the arms (`ApiResponse`, `UnexpectedResponse`, …) and `ResponseOf`.

The Vue and React entry files (`composables/use<Backend>Client.ts`, `hooks/use<Backend>Client.ts`) export the same. None of them exports the backend's own types: import those from `schema.ts` ([Generated output](generated-output.md#the-files)). [Taking a result apart](responses.md#taking-a-result-apart-typescript) describes each, and [ADR 0040](../adr/0040-results-and-helpers-typescript.md) the decision.

## The parameters of a method

A generated method takes the query values and the header values of its action as **one object with a member per value**, the params object ([ADR 0044](../adr/0044-params-object.md)). A route value, the body or the form, and an object of the backend's own are parameters. For this action

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#params-action -->
```csharp
/// <summary>Adds copies of a note.</summary>
/// <param name="id">The note to copy.</param>
/// <param name="count">How many copies to add.</param>
/// <param name="title">The title of the copies. Without one they have the note's.</param>
/// <param name="key">A key that was sent before adds nothing and gives the copies of then.</param>
[HttpPost("{id:int}/copies")]
public Results<Ok<Note[]>, NotFound<ProblemDetails>> Copy(
    int id, int count = 1, string? title = null, [FromHeader(Name = "Idempotency-Key")] string? key = null)
    => notes.Get(id) is { } note
        ? TypedResults.Ok(notes.Copy(note, count, title ?? note.Title, key))
        : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });
```

a call is

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/params.ts#params -->
```ts
export async function copyTwice(notes: NotesClient, id: number, key: string, signal: AbortSignal): Promise<Note[]> {
    // POST /notes/7/copies?count=2 with the header Idempotency-Key. title is left out, so the
    // server uses its default.
    return ok(notes.copy(id, { count: 2, key }, { signal }));
}
```

| The action's parameter | In the method |
|---|---|
| A route value | A parameter |
| A [query object](routes-and-url-values.md#query-objects-fromquery-on-an-object) | A parameter |
| The body, or the fields of a form | One parameter, `body` or `form` |
| An object without a source attribute, on a controller without `[ApiController]` ([Where a parameter is read from](routes-and-url-values.md#where-a-parameter-is-read-from)) | A parameter with its own name, in the place of a query object, also where its members are sent as form fields: `up(meta, form)` for `Up(IFormFile file, Meta meta)`. `url` does not take it then. An object with an `IFormFile` among its members is in `form` instead: `up(form)` for `Up(Upload upload)`. |
| Any other query value: a value, a collection, a [dictionary](routes-and-url-values.md#dictionaries-in-a-query-or-a-form) | A member of `params` |
| A [header value](routes-and-url-values.md#header-parameters-fromheader) | A member of `params` |

- **One value is in an object too:** `list({ page: 2 })`. There is no other form and no option for one. A second value in the backend then adds a member and does not change the calls.
- **The order** is: required route values, required query objects, the body or the form, `params` if it is required, optional route values, optional query objects, `params` if it is optional, and `options` ([Aborting a request](http-adapter.md#aborting-a-request)) as the last parameter.
- **A body the server does not need** is `body?: NoteDraft | null`, and has the same place ([which bodies](routes-and-url-values.md#where-a-parameter-is-read-from)). TypeScript allows no `?` in front of a required parameter, so before a required `params` it is `body: NoteDraft | null | undefined`.
- **`params` is required if one of its members is.** Otherwise leave it out, or pass `undefined` to reach `options`: `notes.copy(id, undefined, { signal })`.
- **A member has the name of the action's parameter,** in the order of the action. That holds for a word TypeScript reserves (`{ default: 1 }`) and for a value with another name in the request: `[FromQuery(Name = "q")] string? search` is the member `search`, and `key` above is the header `Idempotency-Key`.
- **An optional member** can be left out or be `undefined`, and `null` where the action's parameter may be null. It is not sent then, except for a dictionary, which is sent as an empty one ([Dictionaries](routes-and-url-values.md#dictionaries-in-a-query-or-a-form)). With `exactOptionalPropertyTypes` an explicit `undefined` is allowed as well.
- **The type is exported** as `<Controller><Action>Params`, by `rest-client.ts` and by `client.ts`, for code of yours that passes the values on. The text of a `<param>` element is the comment of its member, so an editor shows it:

  <!-- illustration: an excerpt of the generated rest-client.ts -->
  ```ts
  /** The query and header values client.rest.notes.copy takes. */
  export interface NotesCopyParams {
      /** How many copies to add. */
      count?: number | undefined;
      /** The title of the copies. Without one they have the note's. */
      title?: string | null | undefined;
      /** A key that was sent before adds nothing and gives the copies of then. */
      key?: string | null | undefined;
  }
  ```

- **A route value or a query object called `params` or `options`** keeps its name, and the generated parameter is `__params` or `__options`. Where the type's name is taken, see [Names a client cannot write as they are](configuration.md#names-a-client-cannot-write-as-they-are).

**What a change in the backend does to a call.** A call names each query and header value, so the compiler finds what no longer fits:

| The backend | The calls after the next run |
|---|---|
| adds an optional value, wherever it stands among the others | Compile, and send what they sent. Only a dictionary is sent by calls that leave it out, as an empty one (`map=`, [Dictionaries](routes-and-url-values.md#dictionaries-in-a-query-or-a-form)). |
| adds the first query or header value, an optional one | Compile, and send what they sent (a dictionary as above), except for a call that passes `options`: a compile error until it has `undefined` or `{}` before them. |
| changes the order of the values | Compile, and send what they sent. |
| removes or renames a value | A compile error in each call that uses it. |
| adds a required value, or makes one required | A compile error in each call without it. |

An object you keep in a variable is checked for a member that is gone only where the variable has the type: `const params: NotesCopyParams = { … }`. TypeScript accepts a member too many in a variable without one.

Route values and query objects are passed by position, in the order of the action's parameters: two of the same type that change places there are not noticed. In .NET, name the arguments to get the same: `CopyAsync(id, count: 2, key: key)`.

## The URL of an operation

Every operation has `url`, on the operation's own member. It builds the URL a call would request and sends nothing:

<!-- illustration: calls of a generated client -->
```ts
await client.rest.documents.export(id, { format: "pdf" });   // the call, as before
client.rest.documents.export.url(id, { format: "pdf" });     // "https://api.example.com/documents/7/export?format=pdf"
```

Use it for a download link, an `EventSource`, a prefetch hint, or a `fetch` of your own.

- **What it takes:** the route values, the query objects and the [params object](#the-parameters-of-a-method), in the order the method has them. No body, no form, no `options`, and no header values: the type of the object is `Omit<NotesCopyParams, "key">` where there are some. Without query values `url` has no such parameter.
- **The object of a call fits** where its variable has the type `<Controller><Action>Params`, or where it has at least one query value: it can be passed to both, and `url` does not read the header values. A variable without that type that holds header values alone is a compile error where the query values are optional, and so is a header value written into the call of `url`.
- **The same rules as a call.** The method and `url` use one generated function per operation for the path and the query. So values are encoded the same way (enums, dates, collections, query objects, catch-all segments, `lowercaseUrls`), and `url` refuses what a call refuses, with the same error: an empty path value, or an empty collection the server needs.
- **The query is form-encoded,** with `URLSearchParams`, in the request the shipped adapter sends and in `url` with the shipped adapter or with an adapter of your own that has no `url` member (an adapter's own `url` builds the URL itself): a space is `+`, and `!'()~` are percent-encoded, where `encodeURIComponent` writes `%20` and leaves them as they are. In the query, ASP.NET Core's model binding reads both spellings as the same value; a `+` in a value is sent as `%2B`. A path value is percent-encoded with `encodeURIComponent`, not form-encoded ([Path parameters](routes-and-url-values.md#path-parameters)).
- **The base:** with the shipped adapter, the full URL with its `baseUrl` (`""` gives `/documents/7/export?format=pdf`). With an adapter of your own, the path and the query alone, unless the adapter has the optional [`url` member](http-adapter.md#the-url-of-an-operation).
- **Never credentials:** the token of `accessTokenFactory` and the headers are not in it.

**Streaming operations.** An action that streams its response (server-sent events, warning `SW2019`) has a member with `url` only. It is not callable, since the client cannot read a stream: `client.rest.orders.events.url(id)` works, and `client.rest.orders.events(id)` does not compile. Open an `EventSource` or a `fetch` on the URL ([Streams](responses.md#streams)).

### The type with `url`

`rest-client.ts` has two types per controller:

<!-- illustration: an excerpt of the generated rest-client.ts -->
```ts
export interface OrdersClient {
    get(id: string, options?: RequestOptions): Promise<ApiResponse<200, Order> | UnexpectedResponse>;
}

export interface OrdersClientWithUrls extends OrdersClient {
    get: OrdersClient["get"] & { url(id: string): string };
    events: { url(id: string): string };    // streams: url only
}
```

- **`<Controller>Client`** is unchanged: the methods as plain functions, without the streaming operations. Type a hand-written fake with it.
- **`<Controller>ClientWithUrls`** is what you get: from `create<Controller>Client`, from `rest.<controller>` of the entry point, from `use<Controller>Client()` in Vue (`Ref<…WithUrls>`) and React.
- **The wider type goes wherever the narrow one is expected:** a function with a `url` property is still a function. Passing a method as a callback, destructuring it, and `ReturnType` or `Parameters` of it work as before.
- **A fake typed as the narrow interface is not the wider type.** Code that takes `OrdersClientWithUrls` needs a fake with `url` on each member. The simplest one is the real client on a fake adapter. Or add `url` yourself, next to a function that gives a response arm: `get: Object.assign(async () => ({ status: 200 as const, body: order }), { url: () => "/orders/7" })`.
- **In an editor** a method shows as a property: `(property) OrdersClientWithUrls.get: (id: string, options?: RequestOptions) => Promise<ApiResponse<200, Order> | UnexpectedResponse>`, with its doc comment. Before, it was `(method) OrdersClient.get(…)`.

### Spies and mocks

A test that should run the client itself, with its hooks, its headers and its reading of the answers, replaces what is under it instead of a member: the option `fetch` with prepared answers ([A `fetch` of your own](http-adapter.md#a-fetch-of-your-own)). For a member that is replaced:

- **Vitest:** `vi.spyOn(client.rest.orders, "get")` keeps `url` (vitest copies the function's own properties to the spy), also after `mockResolvedValue`. `mockRestore()` puts the original back, with its `url`.
- **Jest:** `jest.spyOn(client.rest.orders, "get")` drops `url`: code under test that calls `get.url(…)` throws `TypeError: … url is not a function`. Copy it onto the spy:

  <!-- illustration: a Jest spy that keeps url -->
  ```ts
  const { url } = client.rest.orders.get;
  Object.assign(jest.spyOn(client.rest.orders, "get"), { url });
  ```

- **A plain mock assigned over a member** (`client.rest.orders.get = vi.fn()`) has no `url` in either: assign `Object.assign(vi.fn(), { url: client.rest.orders.get.url })`.
- **`vi.spyOn(client.rest.orders.get, "url")`** spies on the URL itself.
- **Automocking the module** (`vi.mock("./generated/rest-client")`, `jest.mock(…)`) replaces `create<Controller>Client` with a function that returns `undefined`, as before; there is no client and no `url`. Vitest's `vi.mock(…, { spy: true })` keeps the real client, with `url`.

## Hubs

`client.hubs.<hub>` is a `SharedHub` ([Subscribe to a hub](../guides/hubs.md#typescript)):

| Member | Meaning |
|---|---|
| `client` | The typed client of the hub on the shared connection. Subscribe at any time; invoke once the connection is up. |
| `connection` | The SignalR connection, for what the typed client has no member for, such as a [stream](hub-clients.md#streams). Start and stop it through the `SharedHub`. |
| `state`, `error`, `connectionId` | The connection's `HubConnectionState` (`Connecting` from the call of `start()` until it is up), what it last failed to start or closed with, and its id while it is up. A connection that closes because every automatic reconnect failed has no `error`. |
| `start()` | Connects, asking for the token now. A start while one is under way is that start; a start of a connection that is up or reconnects does nothing and resolves at once. It rejects with the error the connection failed with, and resolves when `stop()` ends it. |
| `stop()` | Stops the connection, also one that is starting, for every consumer. |
| `restart()` | `stop()` and `start()`: connects with the current token. |
| `onStateChanged(listener)` | Calls the listener with the state and the error whenever either changes; returns the function that ends it. |

The URL of the connection is found as the .NET façade finds it:

- `url` of the hub's options, if it is set. A relative one is resolved against `baseUrl` where that is an absolute URL, as a link is; otherwise the browser resolves it against the page.
- Else `baseUrl` and the hub's `path`, or the path read from the backend's `MapHub` call ([The route](hub-clients.md#what-is-read-from-a-hub)), joined with one `/`. A `path` that is empty, names a host (`//host/…`) or is an absolute URL is refused with a `TypeError` that says to set `url` instead.
- A hub whose path could not be read (warning `SW3007`) has none. It is in `hubs` all the same, so a component that uses it can be created; its `start()` rejects with a `TypeError` that says to set `hubs.<hub>.path` or `.url`, and `error` holds it. A hub without a `MapHub` call is assumed at `/hubs/{name}` (warning `SW3008`), and of several calls the first counts (`SW3009`), as for the .NET façade.

The connection reconnects by itself unless `autoReconnect` is `false`: SignalR makes four attempts, after waits of 0, 2, 10 and 30 seconds. If all of them fail, `state` is `Disconnected` until you call `start()`; for other waits see [Subscribe to a hub](../guides/hubs.md#typescript). `configure` changes its builder before it is built.

## Two modes, two shapes

Each composable and hook has the shape it had before the entry point, and a second one for the provided client. They are overloads, so an option that belongs to one mode is a compile error in the other, instead of being dropped:

<!-- illustration: the signatures of the generated Vue composables of a hub and a controller -->
```ts
export interface UseOrderTrackingHubOptions { url: string; accessTokenFactory?: () => string | Promise<string>; autoConnect?: boolean }
export interface UseSharedOrderTrackingHubOptions { autoConnect?: boolean; url?: never; accessTokenFactory?: never }
export function useOrderTrackingHub(options?: UseSharedOrderTrackingHubOptions): UseOrderTrackingHubResult<OrderTrackingHubClient>;
export function useOrderTrackingHub(options: UseOrderTrackingHubOptions): UseOrderTrackingHubResult<OrderTrackingHubClient | null>;

export function useOrdersClient(): { client: Ref<OrdersClientWithUrls> };
export function useOrdersClient(options: UseOrdersClientOptions): { client: Ref<OrdersClientWithUrls> };   // { adapter: HttpAdapter }
```

- `useOrderTrackingHub({ accessTokenFactory })` without a `url`, `useOrderTrackingHub({ url: maybeUndefined })` and `useOrdersClient({ adapter: maybeUndefined })` do not compile, as before the entry point; the shared connection takes the token of the client's options.
- **The client of the shared connection is never `null`.** It is a view of `hubs.<hub>.client` (`trackedHubClient` of `client.ts`): its `on…` methods register on the shared connection, where a handler stays across reconnects and restarts, and every handler still registered through it is removed when the component goes. `state` alone says whether the connection is up. The client of a connection of the wrapper's own stays `null` until it is up, as before.
- React has the same overloads with `useOrderTrackingHub(…)` returning `{ state, error, client, start, stop }` as values, and `useOrdersClient()` / `useOrdersClient(adapter)`.

## Vue

The `vue` adapter adds `composables/use<Backend>Client.ts`:

| Export | Meaning |
|---|---|
| `<Backend>ClientPlugin` | `app.use(<Backend>ClientPlugin, create<Backend>Client(…))` provides the client to the whole application. A third argument `{ stopHubsOnUnmount: false }` keeps its hub connections running when the application is unmounted, for a client that several applications share; by default `app.unmount()` stops them (with `app.onUnmount`, Vue 3.5 and later; with an older Vue call `client.stop()` after `app.unmount()`). The third argument is only there where the backend has hubs. |
| `provide<Backend>Client(client)` | Provides it to the component that calls it in `setup()`, and to its descendants. |
| `use<Backend>Client()` | The provided client. Throws when it is called outside `setup()` (and outside `app.runWithContext()`), and when none is provided. |
| `<Backend>ClientKey` | The injection key. |

- `use<Controller>Client()` returns `{ client }`, a `Ref` of `rest.<controller>` of the provided client; `use<Controller>Client({ adapter })` creates a client of its own, as before, and returns it the same way. In the script the call goes through `.value`: `client.value.get(id)`.
- `use<Hub>Hub()` follows `hubs.<hub>`: its state and its error, and `start()` and `stop()` are the shared connection's. When the component's scope ends, its handlers are removed and the connection stays. `use<Hub>Hub({ url })` builds a connection of its own, as before.
- Without a provided client these composables throw an error that names the composable that was called.
- **Outside a component** (an action of a Pinia option store, a router guard, a module of its own) there is no injection context, so `use<Backend>Client()` throws there. Pass the client in, call it inside `app.runWithContext(() => …)`, or import the client from the module that creates it (`main.ts`, where it is given to the plugin): one module that creates the client per application is no singleton of the generated code.

The Vue sample installs the plugin in [`main.ts`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vue/src/main.ts) ([getting started](../getting-started.md#vue)).

## React

The `react` adapter adds `hooks/use<Backend>Client.ts`:

| Export | Meaning |
|---|---|
| `<Backend>ClientProvider` | `<Backend>ClientProvider client={…}` provides the client to the components inside it. Create the client once, not in a render. |
| `use<Backend>Client()` | The client of the nearest provider. Throws when there is none. |
| `<Backend>ClientContext` | The context, `null` outside a provider. |

- `use<Controller>Client()` returns `rest.<controller>` of the provided client; `use<Controller>Client(adapter)` creates a client of its own, memoised on the adapter, as before.
- `use<Hub>Hub()` follows `hubs.<hub>`, as in Vue. Its `state` is the connection's from the first render, also on a connection that is up already. Register a handler in an effect and return what `on…` returns as the cleanup; what is left is removed when the component unmounts, and the connection stays. `use<Hub>Hub({ url })` builds a connection of its own, as before.
- Without a provider these hooks throw an error that names the hook that was called.

The React sample renders its application inside the provider in [`main.tsx`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/react/src/main.tsx) ([getting started](../getting-started.md#react)).

## See also

- [Sign in and send a bearer token](../guides/authentication.md#one-token-for-rest-and-the-hubs): `accessTokenFactory` and `onUnauthorized` together.
- [The .NET client](dotnet-client.md): the façade this entry point mirrors.
