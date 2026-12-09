[Documentation](../README.md) › Guides

# Use TanStack Query

[TanStack Query](https://tanstack.com/query/latest) caches what a page loads, loads it again when it is stale, and runs writes as mutations. With one option, the Vue and React targets generate the pieces it needs for every REST operation: the cache keys (TanStack calls them query keys), the query options and the mutation options. You write only what is specific to your application, such as which queries a mutation makes stale.

This page is for the `vue` and `react` targets. The decisions behind it are in [ADR 0041](../adr/0041-tanstack-query-building-blocks.md).

## Switch it on

Set `tanstackQuery: true` on the target in `signweave.yaml`:

```yaml
targets:
  - name: vue
    options:
      tanstackQuery: true
```

- The target then writes **`queries.ts`** next to `client.ts`, and `client.ts` exports it. Without the option nothing changes.
- **The option can only be set in `signweave.yaml`.** There is no CLI flag and no MSBuild item metadata for it: `signweave generate --target vue` without a config file that sets it writes no `queries.ts`.
- Install the package of your framework: **`@tanstack/vue-query` or `@tanstack/react-query`, version 5.100.11 or later.** Only `queries.ts` imports it.
- **With an older vue-query,** the type check fails inside the generated file: `queries.ts(…): error TS2769: No overload matches this call`, at the `queryOptions$` call. Update the package; the generated code is right.
- The option is not available on the `typescript` target, which has no framework package.

## What you get

`use<Backend>Queries()` returns one object with a member per controller, named as in `client.rest`. Each controller has three groups:

| Member | What it is |
|---|---|
| `q.orders.keys.all()` | The start of every key of the controller: `["sampleBackend", "orders"]`. Pass it to `invalidateQueries` to mark all of the controller's queries stale. |
| `q.orders.keys.list(20)` | The key of one query: `["sampleBackend", "orders", "list", { pageSize: 20 }]`. |
| `q.orders.queries.list(20)` | The options of one query, made with TanStack's `queryOptions`. Pass them to `useQuery`. It takes the parameters of the client method, in the same order. |
| `q.orders.mutations.cancel()` | The options of one mutation, made with `mutationOptions`. Pass them to `useMutation`. It takes no arguments; `mutate` takes one object with the method's parameters (`{ id, body }`), typed as `OrdersCancelVariables`. |

- **`data`** is what `ok()` returns: the body of the success answer ([The value or an error](responses.md#the-value-or-an-error)). A query that gets no body has `null` as its `data`, because TanStack does not accept `undefined` there.
- **`error`** has TanStack's default error type: `Error`, or what your application registers (`Register { defaultError: unknown }`, TanStack's strict choice, gives `unknown` for these queries too). It is an **`ApiError`** where the answer had a status that is not a success, and what was thrown otherwise: a `TypeError` for a network failure, a `RangeError` for a value the client refuses, a `SyntaxError` for a success without its declared body, or what a function of yours (`headers`, `accessTokenFactory`) threw. Narrow with `error instanceof ApiError` before you read `error.status` or `error.response`; the other branch is `Error`:

  <!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-error-narrow -->
  ```ts
  onError: (error) => {
      if (error instanceof ApiError) showProblem(error.response); // ApiError
      else showOffline(error);                                    // Error
  },
  ```

  `isErrorOf<typeof client.rest.orders.list>(error)` narrows too, and types `error.response` with the arms of that method.

  Do not annotate the parameter instead. Next to a query's options, `retry: (count, error: ApiError) => …` or `throwOnError: (error: ApiError) => …` does not compile. Next to a mutation's options, `onError: (error: ApiError) => …` does: TanStack infers the mutation's error type from that handler, and `mutation.error` is `ApiError | null` again, which is not true.
- **The request is aborted** when TanStack cancels the query: the query passes TanStack's abort signal to the client method.
- **No query for files and streams.** An operation that downloads a file, uploads one or streams its answer has no query and no key. Call a file operation's method in `client.rest` directly. A stream has no method to call: open an `EventSource` on the URL its `url` gives. If `[ClientQuery]` or `operations.queries` makes such an operation a query although its HTTP method would make it a mutation (a `POST`, for example), you get the warning [`SW2036`](../diagnostics.md#codes).
- **No query for a `GET` that only navigates.** A `GET` whose only answer on success is a redirect, a challenge, a sign-in or a sign-out ([Navigation results](../reference/responses.md#navigation-results), warning `SW2028`) is a mutation by default: as a query it would be sent again on every mount, focus and retry. It is under `mutations` (`useMutation(q.kiosk.mutations.handoff())`, not `useQuery(q.kiosk.queries.handoff(destination))`); open its `url` to navigate. A success beside the navigation (`Results<Ok<Item>, RedirectHttpResult>`, a success annotation) keeps the query. A `GET` that redirects to a resource was a query whose data was what the target answered; to keep that, list it in `operations.queries` of `signweave.yaml`, or put `[ClientQuery]` on it. A sign-in by `POST` is a mutation, as every `POST` is.
- **Mutations invalidate nothing by themselves.** Only your application knows which data a write changes. Say it in `onSuccess`, as below.
- `create<Backend>Queries(client)` does the same as `use<Backend>Queries()` with a client you pass, for code outside a component.

## Vue

Install TanStack's plugin next to SignWeave's, before `app.mount`:

<!-- snippet: samples/frontends/vue/src/main.ts#vue-query-plugin -->
```ts
// TanStack Query: one QueryClient for the application, which useQuery and useMutation take.
app.use(VueQueryPlugin);
```

`VueQueryPlugin` comes from `@tanstack/vue-query`. In a component, the orders page of the Vue sample loads the list, cancels an order and then loads the list again:

<!-- snippet: samples/frontends/vue/src/views/Orders.vue#vue-query -->
```ts
const q = useSampleBackendQueries();
const queryClient = useQueryClient();

// A getter: useQuery reads it again when a ref it uses changes.
const orders = useQuery(() => q.orders.queries.list(20));

const cancel = useMutation({
    ...q.orders.mutations.cancel(),
    // Every query of the orders controller is stale now: the list loads again.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
});

function cancelOrder(id: string): void {
    cancel.mutate({ id, body: { reason: "Customer request" } });
}
```

`useSampleBackendQueries` is imported from `generated/client`, `useQuery`, `useMutation` and `useQueryClient` from `@tanstack/vue-query`.

### Trap 1: the forgotten getter

Pass a **getter** (`() => q.items.queries.get(props.id)`), not the options themselves.

- `useQuery(q.items.queries.get(props.id))` reads `props.id` once, when the component is set up. When the prop changes later, the query keeps loading the old item. Nothing warns you.
- With the getter, Vue tracks the props and refs that the getter reads, and the query follows them.

### Trap 2: `select` with a spread

To add your own options such as `select`, spread the generated options **inside the getter**:

<!-- snippet: samples/frontends/vue/src/views/Orders.vue#vue-query-select -->
```ts
// With select, keep the getter: the result's data has the type that select returns (a number).
const openCount = useQuery(() => ({
    ...q.orders.queries.list(20),
    select: page => page.items.filter(order => isCancellable(order.status)).length,
}));
```

Two forms that look the same go wrong:

- **Without a getter,** `useQuery({ ...q.orders.queries.list(20), select })` compiles, but it is not reactive: the same problem as trap 1.
- **With `computed`,** `useQuery(computed(() => ({ ...q.orders.queries.list(20), select })))` follows refs, but it does not compile: TypeScript types the parameter of `select` as `never`. Use the getter instead of `computed`.

## React

Render your application inside a `QueryClientProvider`, with one `QueryClient` that is created once:

<!-- snippet: samples/frontends/react/src/App.tsx#react-query-provider -->
```tsx
// TanStack Query: one QueryClient for the application, created once and not in a render.
const queryClient = new QueryClient();
```

The React sample wraps its routes in `<QueryClientProvider client={queryClient}>`. Its orders page does the same as the Vue one:

<!-- snippet: samples/frontends/react/src/pages/Orders.tsx#react-query -->
```tsx
const q = useSampleBackendQueries();
const queryClient = useQueryClient();

const orders = useQuery(q.orders.queries.list(20));

const cancel = useMutation({
    ...q.orders.mutations.cancel(),
    // Every query of the orders controller is stale now: the list loads again.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
});

const cancelOrder = (id: string) => cancel.mutate({ id, body: { reason: "Customer request" } });
```

- React has no getter: a component renders again when its props change, and the new key loads the new data.
- `select` and other options can be spread next to the generated ones, `useQuery({ ...q.orders.queries.list(20), select })`. The type of `data` follows `select`.
- `useSampleBackendQueries()` keeps the same object as long as the provided client stays the same, so it is safe in the dependencies of `useEffect` or `useMemo`.

## Keys in detail

- A key has four parts: the backend, the controller, the action and an object with the parameters (`{}` when there are none). The names are the ones the client method uses.
- TanStack compares keys by value and ignores the order of an object's members. A parameter that is `undefined` is not part of the key; one that is `null` is.
- Header parameters are part of the key, so two values of a header are two cache entries.
- A mutation has a key too, `[backend, controller, action]`, which `useIsMutating` and `useMutationState` can filter by.

TanStack matches a key in a filter as a **prefix**. `keys.all()` (two parts) reaches every query of a controller. Three parts reach every query of one action:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-action-prefix -->
```ts
// Every query of the action get, whatever its parameters: a prefix of three parts.
await queryClient.invalidateQueries({ queryKey: [...q.items.keys.all(), "get"] });
```

**Names that would clash get a `_`.** An action named `all` has its key under `keys.all_`, so that `keys.all()` stays the controller's prefix; its query is still `queries.all`. If `all_` is taken as well, the name gets one more `_` (`all__`), and so on. Two Variables types that come out with the same name get the same treatment: the controller `Item` with the action `SetPrice` and the controller `ItemSet` with the action `Price` both give `ItemSetPriceVariables`, so the second one is `ItemSetPriceVariables_`.

## Reading and writing the cache

`getQueryData` and `setQueryData` know the type of the data only through the key of the **query options**. That key carries a type tag. The key from `keys` is a plain tuple, and gives `unknown`:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-cache-typed -->
```ts
const typed = queryClient.getQueryData(q.items.queries.get(1, null).queryKey); // Item | undefined
const untyped = queryClient.getQueryData(q.items.keys.get(1, null));          // unknown
```

Both name the same cache entry. Use `keys` for filters (`invalidateQueries`, `cancelQueries`), and `queries.….queryKey` where you read or write data.

## Retries

In a browser, TanStack tries a failed query **3 more times** by default, with waits of 1, 2 and 4 seconds. It does that for every error, also for a 404: the page shows the error only after about 7 seconds and 4 requests. An answer of the backend below 500 will not change on the next try. Set this as a default of your `QueryClient`:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-retry -->
```ts
const queryClient = new QueryClient({
    defaultOptions: {
        queries: {
            // An answer below 500 (404, 403, 400) will not change on the next try, and one
            // marked as handled has been dealt with: retry only the others, up to 3 times.
            retry: (count, error) => !(isHandled(error) || (error instanceof ApiError && error.response.status < 500)) && count < 3,
        },
    },
});
```

- `ApiError` and `isHandled` come from `generated/client`. `error.response.status` is there for every answer, also for one the operation does not declare.
- An error whose response was [marked as handled](#handled-errors) is not tried again: the hook that marked it has dealt with it, and would deal with it on every try.
- A network error is no `ApiError`, so it is still tried again, as is a 5xx answer.
- In Vue, pass the same options to the plugin: `app.use(VueQueryPlugin, { queryClientConfig: { defaultOptions: { … } } })`.

## Handled errors

A hook of the client (`onUnauthorized`, `onResponse`) or an adapter of yours can mark a response as handled: it has ended the session or loads the page again, so no page should show an error for it ([Handled responses](../reference/http-adapter.md#handled-responses)). The query still fails, with the `ApiError` of that response, and `isHandled(error)` is `true` for it. Generated options set no `retry` and no `throwOnError` of their own, so your defaults apply. Skip such errors in one place, the `QueryCache` of your `QueryClient`:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-handled -->
```ts
const queryClient = new QueryClient({
    queryCache: new QueryCache({
        // An error whose response a hook marked as handled (the session has ended, the
        // page loads again) is shown by nobody.
        onError: (error) => {
            if (!isHandled(error)) showError(error);
        },
    }),
});
```

- A component that shows `error` itself asks the same: `v-if="query.error && !isHandled(query.error)"`, `{query.error && !isHandled(query.error) && …}`.
- `throwOnError: (error) => !isHandled(error)` keeps a handled error away from an error boundary.
- A mutation's `onError` gets the same error; a `MutationCache` takes the same `onError`.

## Infinite queries

`queries.list(…)` is made for `useQuery`. **Do not spread it into `useInfiniteQuery`:** its query function ignores `pageParam`, so every page would load the first page again. Write the options yourself, with a key under the controller's prefix and a query function that passes the page on. Here `client.rest.items.list(page, search, options)` is the generated client method:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-infinite -->
```ts
// A key of its own, under the controller's prefix, and a queryFn that passes pageParam on.
return infiniteQueryOptions({
    queryKey: [...q.items.keys.all(), "list", "infinite", { search }] as const,
    queryFn: ({ pageParam, signal }) => ok(client.rest.items.list(pageParam, search, { signal })),
    initialPageParam: 1,
    getNextPageParam: (lastPage, allPages) => (lastPage.length === 0 ? undefined : allPages.length + 1),
});
```

- `ok` and `client` are the same as for the generated queries: `ok` from `generated/client`, `client` the entry point (`useSampleBackendClient()` in a component).
- Passing `signal` on lets TanStack abort the request.
- Because the key starts with `keys.all()`, invalidating the controller reaches the infinite query too.

## One cache per server and per user

A key holds the backend's name, not its address and not the signed-in user. So TanStack cannot tell apart two answers that differ only by server or by user:

- **Two clients of the same backend against different servers** (a test and a live server, two regions) share entries if they share one `QueryClient`: the second server's query is answered from the first one's cache. Give each server its own `QueryClient`.
- **After a sign-out or a change of user,** the cache still holds the last user's data. Call `queryClient.clear()` there, so the next user does not see it.

## Where these examples come from

The Vue and React snippets are from the sample frontends, [`samples/frontends/vue`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vue/README.md) and [`samples/frontends/react`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/react/README.md). Their end-to-end tests cancel an order on the orders page. The examples for keys, the cache, retries and infinite queries come from the tests of `queries.ts`. Those tests type-check the examples against `@tanstack/vue-query` and `@tanstack/react-query`, and run them with a real `QueryClient`.
