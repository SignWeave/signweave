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
| `q.orders.keys.list({ pageSize: 20 })` | The key of one query: `["sampleBackend", "orders", "list", { pageSize: 20, cursor: undefined }]`. It names every parameter of the action, also one that is not given. |
| `q.orders.queries.list({ pageSize: 20 })` | The options of one query, made with TanStack's `queryOptions`. Pass them to `useQuery`. It takes the parameters of the client method, in the same order: query and header values are in the method's [params object](../reference/typescript-client.md#the-parameters-of-a-method). |
| `q.orders.mutations.cancel()` | The options of one mutation, made with `mutationOptions`. Pass them to `useMutation`. It takes no arguments; `mutate` takes one object with all the values of the method (`{ id, body }`), typed as `OrdersCancelVariables`. A query or header value is a member of that object too, not of a second one inside it. |

- **`data`** is what `ok()` returns: the body of the success answer ([The value or an error](responses.md#the-value-or-an-error)). A query that gets no body has `null` as its `data`, because TanStack does not accept `undefined` there.
- **`error`** has TanStack's default error type: `Error`, or what your application registers (`Register { defaultError: unknown }`, TanStack's strict choice, gives `unknown` for these queries too). It is an **`ApiError`** where the answer had a status that is not a success, and what was thrown otherwise: a `TypeError` for a network failure, a `RangeError` for a value the client refuses, a `SyntaxError` for a success without its declared body, or what a function of yours (`headers`, `accessTokenFactory`) threw. Narrow with `error instanceof ApiError` before you read `error.status` or `error.response`; the other branch is `Error`:

  <!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-error-narrow -->
  ```ts
  onError: (error) => {
      if (error instanceof ApiError) showProblem(error.response); // ApiError
      else showOffline(error);                                    // Error
  },
  ```

  `isErrorOf<typeof client.rest.orders.list>(error)` narrows too, and types `error.response` with the arms of that method. For a message without looking at the arm, read `error.problem?.title` and `error.validationErrors` ([The problem of an error](../reference/responses.md#the-problem-of-an-error)).

  Do not annotate the parameter instead. Next to a query's options, `retry: (count, error: ApiError) => …` or `throwOnError: (error: ApiError) => …` does not compile. Next to a mutation's options, `onError: (error: ApiError) => …` does: TanStack infers the mutation's error type from that handler, and `mutation.error` is `ApiError | null` again, which is not true.
- **The request is aborted** when TanStack cancels the query: the query passes TanStack's abort signal to the client method.
- **No query for files and streams.** An operation that downloads a file, uploads one or streams its answer has no query and no key. An upload, or a download by `POST`, is a mutation like any other: `useMutation(q.files.mutations.upload())`, with `mutate({ form: { file } })`. For a download by `GET`, call the method in `client.rest` directly. A stream has no method to call: open an `EventSource` or a `fetch` on the URL its `url` gives (an `EventSource` sends only a `GET`). If `[ClientQuery]` or `operations.queries` makes such an operation a query although its HTTP method would make it a mutation (a `POST`, for example), it is under neither `queries` nor `mutations`, and you get the warning [`SW2036`](../diagnostics.md#codes).
- **No query for a `GET` that only navigates.** A `GET` whose only answer on success is a redirect, a challenge, a sign-in or a sign-out ([Navigation results](../reference/responses.md#navigation-results), warning `SW2028`) is a mutation by default: as a query it would be sent again on every mount, focus and retry. It is under `mutations` (`useMutation(q.kiosk.mutations.handoff())`, not `useQuery(q.kiosk.queries.handoff({ destination }))`); open its `url` to navigate. A success beside the navigation (`Results<Ok<Item>, RedirectHttpResult>`, a success annotation) keeps the query. A `GET` that redirects to a resource was a query whose data was what the target answered; to keep that, list it in `operations.queries` of `signweave.yaml`, or put `[ClientQuery]` on it. A sign-in by `POST` is a mutation, as every `POST` is.
- **Mutations invalidate nothing by themselves.** Only your application knows which data a write changes. Say it in `onSuccess`, as below.
- `create<Backend>Queries(client)` does the same as `use<Backend>Queries()` with a client you pass, for code outside a component.

## Vue

`use<Backend>Queries()` takes the client that SignWeave's plugin provides: it calls `use<Backend>Client()`. Without the plugin (or `provide<Backend>Client(client)` in a parent component), it throws `useSampleBackendClient() found no SampleBackendClient: install one with app.use(…)`. So install both plugins, SignWeave's and TanStack's, before `app.mount`:

<!-- snippet: samples/frontends/vue/src/main.ts#vue-entry -->
```ts
import { createApp } from "vue";
import { createSampleBackendClient } from "./generated/client";
import { SampleBackendClientPlugin } from "./generated/composables/useSampleBackendClient";
import App from "./App.vue";
import router from "./router";
import "./styles.css";

const app = createApp(App).use(router);
// One client for the application, on the page's own origin (the dev server proxies to the
// backend). The composables take it when they are called without an adapter or a URL.
app.use(SampleBackendClientPlugin, createSampleBackendClient({ baseUrl: "" }));
```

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
const orders = useQuery(() => q.orders.queries.list({ pageSize: 20 }));

const cancel = useMutation({
    ...q.orders.mutations.cancel(),
    // Every query of the orders controller is stale now: the list loads again.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
});

function cancelOrder(id: string): void {
    cancel.mutate({ id, body: { reason: "Customer request" } });
}
```

`useSampleBackendQueries` is imported from `generated/client`, `useQuery`, `useMutation` and `useQueryClient` from `@tanstack/vue-query`. The types of the backend, such as `OrderStatus`, come from `generated/schema`: `client.ts` exports the runtime's types (`ApiError`, the arms), not the backend's, so a page that uses both imports from two paths ([Generated output](../reference/generated-output.md#the-files)).

### Trap 1: the forgotten getter

Pass a **getter** (`() => q.items.queries.get(props.id)`), not the options themselves.

- `useQuery(q.items.queries.get(props.id))` reads `props.id` once, when the component is set up. When the prop changes later, the query keeps loading the old item. Nothing warns you.
- With the getter, Vue tracks the props and refs that the getter reads, and the query follows them. That holds for a params object you keep as well: with `const params = reactive({ page: 1 })`, the query of `() => q.kiosks.queries.list(params)` follows `params.page`.

### Trap 2: `select` with a spread

To add your own options such as `select`, spread the generated options **inside the getter**:

<!-- snippet: samples/frontends/vue/src/views/Orders.vue#vue-query-select -->
```ts
// With select, keep the getter: the result's data has the type that select returns (a number).
const openCount = useQuery(() => ({
    ...q.orders.queries.list({ pageSize: 20 }),
    select: page => page.items.filter(order => isCancellable(order.status)).length,
}));
```

Two forms that look the same go wrong:

- **Without a getter,** `useQuery({ ...q.orders.queries.list({ pageSize: 20 }), select })` compiles, but it is not reactive: the same problem as trap 1.
- **With `computed`,** `useQuery(computed(() => ({ ...q.orders.queries.list({ pageSize: 20 }), select: page => page.items.length })))` follows refs, but it does not compile: TypeScript types the parameter of `select` as `never`. It compiles only where that parameter has a type of its own. Use the getter instead of `computed`.

The next examples use a backend `Harbor` with a `LanternsController` (`list`, `get(id)`, `update(id, body)`). `useHarborQueries` and `isHandled` come from `generated/client`, `useQuery`, `useMutation` and `useQueryClient` from `@tanstack/vue-query`, `watch`, `reactive` and `ref` from `vue`.

### Showing a query's error

A query has no `onError` in TanStack Query 5. `useQuery({ …, onError })` does not compile, but in a getter, `useQuery(() => ({ …, onError }))`, TypeScript does not notice the extra option when the handler has no parameter or a typed one: it compiles and is never called. For one place in the whole application, use the `onError` of the `QueryCache` ([Handled errors](#handled-errors)). For a component that shows its own query's error, watch `error`:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-error -->
```ts
const lantern = useQuery(() => q.lanterns.queries.get(props.id));

// A query takes no onError in TanStack Query 5: watch its error. It is set once the last
// try has failed; a refetch that fails again sets a new one.
watch(lantern.error, (error) => {
    if (error && !isHandled(error)) showError(error);
});
```

- **`error` has TanStack's default error type,** `DefaultError` (`Error` unless you register another). Narrow with `error instanceof ApiError` before you read `error.response` ([What you get](#what-you-get)).
- **Skip an error that `isHandled`:** a hook (`onUnauthorized`, `onResponse`) that returned `handled` has dealt with it already ([Handled errors](#handled-errors)).
- **A query without data has no `error` while TanStack tries again.** With the default `retry` of 3, it is set after the fourth request, about 7 seconds after the first ([Retries](#retries)). A query that has data keeps its last `error` during the next fetch, until that fetch succeeds or fails anew. `failureReason` has the error of the latest failed try; it is reset when a fetch starts.

### A form filled from a query

An edit form starts with the values of the query, and then the user changes them. The trap is filling the form from `data` as soon as there is any. After an invalidation (another page saved the item), or when a component mounts on stale data, the cache still has the old values while the new ones load: `data` is set and `isFetching` is `true`. A form filled at that moment starts with the old values, and the new ones that arrive a moment later do not reach it.

Fill the form once, when there is `data` and nothing is loading, and again for another id:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-form -->
```ts
const lantern = useQuery(() => q.lanterns.queries.get(props.id));
const form = reactive({ name: "", brightness: 0 });
const filled = ref(false);

// Another lantern in the same component (vue-router reuses it for /lanterns/:id): fill again.
watch(() => props.id, () => { filled.value = false; });
// Fill the form once, from data that is not loading again. After an invalidation the cache
// still has the old lantern while the new one loads (isFetching), and a form filled at once
// would start with it.
watch([lantern.data, lantern.isFetching], ([data, fetching]) => {
    if (filled.value || !data || fetching) return;
    form.name = data.name;
    form.brightness = data.brightness;
    filled.value = true;
}, { immediate: true });
```

- Show the form with `v-if="filled"`, and a loading state before.
- `filled` keeps a reload later on (a window focus, an invalidation) from overwriting what the user typed.
- **Another id in the same component:** vue-router reuses the component of `/lanterns/:id` when only the id changes. The `watch` on `props.id` sets `filled` back, so the form fills with the new lantern. Without it the form keeps the old one. A `key` on the view (`<RouterView :key="$route.fullPath" />`) does the same by creating a new component.
- **"Nothing is loading" does not mean the data is current.** When the reload fails, after its retries, `isFetching` is `false` again and the form fills from the old data in the cache. Without any data and with an error, `filled` stays `false` and the loading state stays. Offline, the fetch is paused (`fetchStatus` is `"paused"`), `isFetching` is `false`, and the form fills from the cache. Check `lantern.error` too, and show it ([Showing a query's error](#showing-a-querys-error)).
- **`error` is also set after the form is filled.** TanStack loads a stale query again in the background when the window gets the focus and when the network comes back (`refetchOnWindowFocus`, `refetchOnReconnect`; with the default `staleTime` of 0 a query is stale at once), and another mutation's invalidation that reaches `keys.all()` loads it as well. When that reload fails, after its retries, `error` is set and `data` keeps the old values. `status` is then `"error"`, `isError` is `true` and `isSuccess` is `false`, although `data` is set. A page that leaves on a load error then loses what the user typed. Once `filled` is `true`, show the error at most, and do not navigate. Keep the form on `filled`, not on `isError` or `isSuccess`.
- **A query that a form reads once** needs no reload on focus. Spread the generated options inside the getter and turn it off, as for `select` in [trap 2](#trap-2-select-with-a-spread). `refetchOnReconnect: false` does the same for a reconnect.

  <!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-form-once -->
  ```ts
  // A query the form reads once: no reload when the window gets the focus again.
  const lantern = useQuery(() => ({
      ...q.lanterns.queries.get(props.id),
      refetchOnWindowFocus: false,
  }));
  ```

### Reload first, then navigate

After a save, a page often goes back to a list. If it navigates at once, the list can show the old data until its reload is done. Return the promise of the reload from the mutation's `onSuccess`: TanStack waits for it, so the mutation stays pending until the reload is done. The `onSuccess` that `mutate` takes runs after it.

Which call reloads the list depends on where the list is. **On the same page** (the list next to the editor, the editor in a dialog over the list, a list kept by `<KeepAlive>`), a component observes the list's query, and `invalidateQueries` loads it again:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-save -->
```ts
const save = useMutation({
    ...q.lanterns.mutations.update(),
    // The list is on this page, so its query is observed and invalidateQueries loads it
    // again. Returned, the promise keeps the mutation pending until that is done.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.lanterns.keys.all() }),
});

function submit(): void {
    save.mutate({ id: props.id, body: { ...form } }, {
        // Runs after the onSuccess above, so after the reload.
        onSuccess: () => router.push("/lanterns"),
    });
}
```

**On another route,** the list page has been left. Its query is still in the cache, but no component observes it, and `invalidateQueries` only marks it stale: its promise resolves at once, the page navigates, and the list shows the old data until it has loaded again. Load it with `refetchQueries`, which also fetches a query that no component observes:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-save-route -->
```ts
const save = useMutation({
    ...q.lanterns.mutations.update(),
    // The list is on another page: no component observes its query now, and
    // invalidateQueries would only mark it stale. refetchQueries loads it, observed or
    // not; returned, it keeps the mutation pending until the list has loaded again.
    onSuccess: () => queryClient.refetchQueries({ queryKey: q.lanterns.keys.list() }),
});

function submit(): void {
    save.mutate({ id: props.id, body: { ...form } }, {
        // Runs after the onSuccess above: the list page starts with the new data.
        onSuccess: () => router.push("/lanterns"),
    });
}
```

- **The arrow function returns the promise.** With braces and no `return` (`onSuccess: () => { queryClient.invalidateQueries(…); }`) the reload is started and not waited for: `mutate`'s `onSuccess` runs at once, and the list shows the old data first.
- **`invalidateQueries` reloads only queries with an enabled observer** (TanStack's `refetchType: "active"`). A component that `<KeepAlive>` has deactivated still counts; a query with `enabled: false` does not. The others are marked stale and load when a component uses them next.
- **`refetchQueries` reloads every query in the cache under the key,** observed or not, except one that has never been fetched, one that components observe only with `enabled: false` and one that a component observes with `staleTime: "static"`. Once no component observes such a query any more, it is reloaded too, if it has been fetched before. A list that is no longer in the cache (TanStack drops a query 5 minutes after its last observer, `gcTime`) loads when its page mounts. `invalidateQueries({ queryKey: q.lanterns.keys.all(), refetchType: "all" })` also reloads every cached query of the controller, each lantern included; `refetchQueries` with the list's key reloads only the list.
- **`mutate`'s `onSuccess` runs only while the component is mounted,** and only for the last call of `mutate`. For a step that must run in any case, use the `onSuccess` of `useMutation`, or `await save.mutateAsync(…)`.
- `save.isPending` is `true` until the reload is done: disable the submit button with it. In a Vue template that is `save.isPending.value`: the result of `useMutation` is an object of refs, which a template does not unwrap.
- **A `cancelQueries` on the same query ends the reload early.** Another mutation that [writes its answer into the query](#writing-an-answer-into-a-query) cancels it: the returned `refetchQueries` or `invalidateQueries` resolves with the old data, and the page navigates to it before the new reload is done. A new fetch of the query does not end it early: an `invalidateQueries` or `refetchQueries` with the default `cancelRefetch: true` replaces the reload under way, and the returned promise resolves after the new one.

### A list with parameters

Here `Harbor` has a `KiosksController` as well, whose `list({ page, pageSize, search })` loads a page at a time. Such a list has the request in its key: `q.kiosks.keys.list({ page: 1, pageSize: 20 })` is `["harbor", "kiosks", "list", { page: 1, pageSize: 20, search: undefined }]`. The cache holds an entry for every page and search the user has opened. Before navigating to the list, load the one the list page starts with, and mark the others stale:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-save-page -->
```ts
const save = useMutation({
    ...q.kiosks.mutations.update(),
    onSuccess: async () => {
        // Every cached kiosk query is stale now, and none of them loads.
        await queryClient.invalidateQueries({ queryKey: q.kiosks.keys.all(), refetchType: "none" });
        // Then the query the list page starts with (page 1 of 20, no search) loads,
        // which clears its stale mark; the mutation stays pending until it has.
        await queryClient.refetchQueries({ queryKey: q.kiosks.keys.list({ page: 1, pageSize: 20 }) });
    },
});
```

- **The key to reload has exactly the values the list page passes** to `queries.list(…)`. Only that query is requested before the navigation. `list()` and `list({ page: 1, pageSize: 20 })` are two cache entries, although the server answers the same, and `keys.list({ page: 1, pageSize: 20 })` does not reach the entry of `list()`: `refetchQueries` then loads nothing, resolves at once, and the page navigates to the old data. `list({ page: 1, pageSize: 20, search: null })` is a third entry. `keys.list()` is no prefix either: it reaches only `list()`. For every page use `[...q.kiosks.keys.all(), "list"]`.
- **A generated key names every parameter of the action, also one that is not given** (`search: undefined`), so with plain values it reaches one request. TanStack matches the object in a key member by member. `undefined` in the filter matches a member that is `undefined` or absent, not `null` and not a value: `keys.list({ page: 1, pageSize: 20 })` reaches the page without a search, not the one with `search: "Tide"`, and not page 2. `exact: true` changes nothing for it. (`{ page: 1 }` and `{ page: 1, search: undefined }` are one entry.) A key you write with fewer members reaches more: `[...q.kiosks.keys.all(), "list", { page: 1, pageSize: 20 }]` every search of that page.
- **An object from the query (`[FromQuery]`) is in the key as it was given,** and its members are matched one by one too: a key with fewer members reaches the requests with more. For `filtered([FromQuery] KioskFilter filter, int page = 1)`, `keys.filtered({ open: true }, { page: 1 })` also reaches `filtered({ name: "Tide", open: true }, { page: 1 })`.
- **The other pages are marked stale and not loaded** (`refetchType: "none"`). Each loads when the user opens it. With the default `staleTime` of 0 they are stale anyway; the invalidation matters where you set a `staleTime`.
- **The invalidation comes first.** The reload clears the stale mark of the page it loads. The other way round, page 1 stays marked, and with a `staleTime` it loads again when the list page mounts.
- **Reloading every cached page costs a request for each,** and the mutation stays pending until the last one has settled. A page that fails holds it through its retries: with the default `retry` of 3, four requests and about 7 seconds before the navigation.

### What a mutation keeps

A mutation keeps its `variables` and its answer (`data`), in the result of `useMutation` and in TanStack's mutation cache. While a component observes the mutation, both stay, also past its `gcTime`. The `gcTime` counts from the moment no component observes it any more, and is 5 minutes by default in a browser. A form that sends a password or personal data and stays on screen keeps them all that time. Here `Harbor` has a `VaultsController` as well, whose `unlock(id, body)` sends a passphrase. Drop the mutation from the cache with `gcTime: 0`, and call `reset()` once the answer is handled:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-forget -->
```ts
const unlock = useMutation({
    ...q.vaults.mutations.unlock(),
    // Out of the mutation cache as soon as no component observes the mutation.
    gcTime: 0,
});

function submit(passphrase: string): void {
    unlock.mutate({ id: 1, body: { passphrase } }, {
        onSuccess: (key) => showKey(key),
        // The answer is handled: the result of useMutation forgets variables and data,
        // and the mutation leaves the cache.
        onSettled: () => unlock.reset(),
    });
}
```

- **Both are needed.** `reset()` alone empties the result of `useMutation`, but the mutation stays in the cache for its `gcTime`, with `variables` and `data`. `gcTime: 0` alone removes it only when the component is gone or the next `mutate` starts.
- **With `mutateAsync`,** call `reset()` in `finally`: `try { return await unlock.mutateAsync(…); } finally { unlock.reset(); }`.
- **Not in the callbacks of `useMutation`.** They run first: `onSuccess` and `onSettled` of `useMutation`, then `onSuccess` and `onSettled` of `mutate`. A `reset()` in the `onSuccess` or `onSettled` of `useMutation` detaches the component from the mutation, and the callbacks of `mutate` do not run at all. `mutateAsync` still resolves with the answer.
- **When the page is left before the answer,** the callbacks of `mutate` do not run, so neither does `reset()`. With `gcTime: 0` the mutation leaves the cache all the same once it has settled.

### Writing an answer into a query

A mutation that returns the new version of an object can write it into the object's query, so that the page shows it without loading it again. Two things get in the way:

- **A query that is not there.** The `onSuccess` of `useMutation` runs also after the page has been left; the one of `mutate` does not. `setQueryData` on a key that has no query creates one, with the `gcTime` of the `QueryClient`'s defaults (5 minutes in a browser unless you set another), not with that of the page. Data that the page kept no longer than itself (`gcTime: 0`) is in the cache again. Write with an updater that returns `undefined` where there is no data, `setQueryData(queryKey, (current) => (current === undefined ? undefined : lantern))`: it writes nothing then, and creates no query. Test for `undefined` itself: `current && lantern` would also write nothing where the cached data is `null`, `0`, `""` or `false`.
- **A reload under way.** A reload of the same query that started before the answer arrived (an invalidation, a window focus) overwrites what was written when it resolves. If it read the object before the mutation wrote it, the page shows the old version.

`cancelQueries` before the write stops that reload, but it is not enough on its own. The query goes back to its state before the reload: the old data, still marked invalidated, and `setQueryData` then clears the mark. The reload that was due does not happen. Where it had read another write that came after the mutation, the answer lacks that write, and the page keeps showing it without it. Waiting for the reload and writing afterwards (`refetchQueries` with `cancelRefetch: false`) leaves the same gap. Cancel, write, and invalidate again:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-write-answer -->
```ts
const save = useMutation({
    ...q.lanterns.mutations.update(),
    // Here and not in mutate's options: this runs also when the page has been left.
    onSuccess: async (lantern) => {
        const { queryKey } = q.lanterns.queries.get(lantern.id);
        // A reload of the lantern under way would overwrite the answer when it arrives.
        await queryClient.cancelQueries({ queryKey });
        // Only into a query that exists: undefined writes nothing and creates no query.
        queryClient.setQueryData(queryKey, (current) => (current === undefined ? undefined : lantern));
        // The cancelled reload was due, and the answer may lack another write: load it
        // again where a component shows it, mark it stale elsewhere.
        await queryClient.invalidateQueries({ queryKey });
    },
});
```

- **Right whichever came first.** The new reload starts after the answer, so it has the mutation and any write before it. Until it is done, the page shows the answer.
- **Where a component shows the lantern, this costs one request** after every save. Where none does, the query is only marked stale, and loads when a page uses it next. A query with `enabled: false` or `staleTime: "static"` is not loaded by `invalidateQueries` either: it stays marked, sends no request, and a static one keeps the written answer without a later reload.
- **Whoever waits on the cancelled reload gets the old data.** `cancelQueries` ends that reload for every caller: a `fetchQuery` or `refetchQueries` that waits on it resolves with the data from before the reload, not with the answer and not with the new reload. The cache has the right data after the new reload. A page that [reloads first, then navigates](#reload-first-then-navigate) with such a call while this mutation runs navigates to the old data. A reload that a new fetch replaces is different: whoever waits on it follows the new fetch and resolves with its data. `ensureQueryData` waits on no reload while the query has data: it answers from the cache at once.
- **During the first load the waiters are rejected.** While the query has no data yet, `cancelQueries` puts it back to no data: a `fetchQuery` or `ensureQueryData` that waits on the first load rejects with a `CancelledError` (`isCancelledError(error)` from `@tanstack/vue-query` says so). Where a component observes the query, the closing `invalidateQueries` loads it with the new version. Where none does, nothing loads it: the query stays pending without data until a component uses it. A loader that catches the `CancelledError` and calls `ensureQueryData` once more ends with the new version.
- **The typed key** comes from the query options, `q.lanterns.queries.get(id).queryKey`, so `current` and `lantern` are a `Lantern` ([Reading and writing the cache](#reading-and-writing-the-cache)).
- Awaited, the reload keeps the mutation pending until it is done, as in [Reload first, then navigate](#reload-first-then-navigate).

**Invalidate, then write** is a second form. It is right only where a component observes the query, the query has data, and the component still observes it when the new reload lands:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-invalidate-write -->
```ts
const save = useMutation({
    ...q.lanterns.mutations.update(),
    onSuccess: async (lantern) => {
        const { queryKey } = q.lanterns.queries.get(lantern.id);
        // Replaces a reload under way by a new one, sent after this answer. Not awaited:
        // the write has to come before the new reload lands.
        const reload = queryClient.invalidateQueries({ queryKey });
        queryClient.setQueryData(queryKey, (current) => (current === undefined ? undefined : lantern));
        await reload;
    },
});
```

- **Why it works there.** `invalidateQueries`, with its default `cancelRefetch: true`, ends a reload under way without a trace and starts a new one, sent after the answer. The write comes before the new reload lands. Until then the page shows the answer, fetching; then the new reload replaces it. Right in both orders, with one request, also where several components show the lantern, and where a second answer arrives during the new reload.
- **Whoever waits follows the new reload.** A `fetchQuery` or `refetchQueries` that waits on the replaced reload, and the invalidation that started it, resolve after the new reload, `fetchQuery` with its data, not before it with the old data as after `cancelQueries`.
- **The invalidation is not awaited before the write.** `await queryClient.invalidateQueries(…)` first and `setQueryData` after it: the write lands after the new reload, and where that reload has read another write after the mutation, the page shows the answer without it, and nothing loads it again.
- **Not without an active observer.** Where no component observes the query, where every component that does has `enabled: false`, or where one of them has `staleTime: "static"` (that makes the query static, also next to an enabled one), the invalidation replaces nothing: a reload under way lands after the write with what it read, the old version if it read before the mutation. Where none is under way, the write clears the mark of the invalidation (`isInvalidated` is `false`), which the recipe leaves set.
- **Not during the first load.** While the query has no data yet, the invalidation joins the load under way instead of replacing it, the write writes nothing, and the load lands with what it read, the old version if it read before the mutation. `placeholderData` is no data: a query that shows it is still in its first load.
- **Not when the page is left during the new reload.** The last component that observes the query cancels the reload when it unmounts, and the query goes back to the written answer, not marked invalidated. Where the reload had read a write that came after the mutation, that write is lost, and with a `staleTime` a page that shows the lantern again does not load it. The recipe keeps the mark, and the page loads it again.
- **Prefer the recipe above.** The data it leaves in the cache is right with and without an observer, during the first load and when the page is left; only a waiter on a first load is rejected. Whether a component observes the query is not decided where the mutation is written: the page may have been left, or the query disabled for a while.

**An answer that is not the stored state.** Some mutations answer with something the server does not store: here `check(id)` answers with the lantern as a check found it. Written into the query as above, the answer is shown until the closing reload lands, and then the stored lantern replaces it: the page shows the check's outcome for a moment at most. Such an answer does not belong in the query. Keep it apart, the simplest way in the mutation's `data`:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-check -->
```ts
const lantern = useQuery(() => q.lanterns.queries.get(props.id));
// What the check found is not what the server stores: it stays in the mutation's data
// (check.data), and the query keeps the stored lantern.
const check = useMutation(q.lanterns.mutations.check());
// The outcome is that of the lantern it was asked for: forget it when the id changes.
watch(() => props.id, () => check.reset());
```

- **Show `check.data`** next to the query's data. The query keeps the stored lantern, also after a reload.
- **`check.data` is the last check's outcome.** It is empty while the next check runs and after one that fails, and it is gone with the component. It belongs to no id: the `watch` forgets it with `check.reset()` when the id changes. The mutation cache keeps it for the mutation's `gcTime` ([What a mutation keeps](#what-a-mutation-keeps)). Where the outcome has to outlive the component, keep it in the page's own state, or in a query of its own under [a key of its own](#a-key-of-your-own).
- **Writing it without the closing invalidation** (cancel and write, or wait for the reload and write) keeps it in view, but as measured above, the query then shows the answer in place of the stored lantern until it loads again, without any write that came after the mutation.

### A header of the answer

A generated query hands on the body, as `ok()` does; the headers of the answer stay behind. Where a page needs one, write the query function yourself: call the client method, read the header from the result's arm ([`headers`](../reference/responses.md#the-arms-have-names)), and keep the generated key. Here the `Date` header gives the offset of the server's clock:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/VueQueryPatternsTests.cs#tanstack-vue-header -->
```ts
// The server's clock minus this one, from the Date header of the last answer.
const clockOffset = ref(0);
const lantern = useQuery(() => {
    const id = props.id; // one id for the key and the request, whatever props.id is later
    return {
        // The generated key: the entry of q.lanterns.queries.get(id), so its data is
        // the body as well, and invalidating q.lanterns.keys.all() reaches it.
        queryKey: q.lanterns.keys.get(id),
        queryFn: async ({ signal }) => {
            const result = await client.rest.lanterns.get(id, { signal });
            const date = result.headers?.get("Date");
            if (date) clockOffset.value = Date.parse(date) - Date.now();
            // What ok() does: the body of the success, an ApiError for every other arm.
            if (result.unexpected || result.status !== 200) throw new ApiError(result);
            return result.body;
        },
    };
});
```

- `client` is `useHarborClient()`, `q` is `useHarborQueries()`; `ApiError` comes from `generated/client`.
- **The data stays the body,** because the key is the generated one: the entry is the one `q.lanterns.queries.get(id)` reads and writes. A query function that returned the whole result under that key would put another shape into the same entry.
- **The header comes with the answer that loaded the data.** An answer from the cache sends no request, so `clockOffset` keeps the value of the last request.
- **Read the header in the query function, and return what you need of it as a value** (here the body; where the page needs both, an object such as `{ body, date }` under [a key of its own](#a-key-of-your-own)). Do not return the arm as the data: `headers` is not enumerable, so TanStack's structural sharing does not see it. A refetch with an equal answer keeps the earlier object, with the headers of the first answer; a changed answer is copied without them, and `headers` is `undefined`.
- **Across origins** a browser shows only the headers CORS lets through: `Date` is not among them unless the server names it in `Access-Control-Expose-Headers`. Otherwise `get` gives `null`.

## React

`use<Backend>Queries()` takes the client of `<Backend>ClientProvider`, as `use<Backend>Client()` does, and throws without one ([getting started](../getting-started.md#react)). Render your application inside that provider and inside a `QueryClientProvider`, with one `QueryClient` that is created once:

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

const orders = useQuery(q.orders.queries.list({ pageSize: 20 }));

const cancel = useMutation({
    ...q.orders.mutations.cancel(),
    // Every query of the orders controller is stale now: the list loads again.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: q.orders.keys.all() }),
});

const cancelOrder = (id: string) => cancel.mutate({ id, body: { reason: "Customer request" } });
```

- React has no getter: a component renders again when its props change, and the new key loads the new data.
- `select` and other options can be spread next to the generated ones, `useQuery({ ...q.orders.queries.list({ pageSize: 20 }), select })`. The type of `data` follows `select`.
- `useSampleBackendQueries()` keeps the same object as long as the provided client stays the same, so it is safe in the dependencies of `useEffect` or `useMemo`.
- What the Vue section says about [a query's error](#showing-a-querys-error) and about [reloading before navigating](#reload-first-then-navigate) is TanStack's behaviour, not Vue's, and holds in React as well: no `onError` on a query, `QueryCache.onError` or the rendered `error` with `!isHandled(error)`, and a returned reload (`invalidateQueries` for a list on the page, `refetchQueries` for one on another route) before the `onSuccess` of `mutate`. So does what it says about [a list with parameters](#a-list-with-parameters), about the error of a reload after [a form is filled](#a-form-filled-from-a-query), about [what a mutation keeps](#what-a-mutation-keeps) and about [writing an answer into a query](#writing-an-answer-into-a-query); in React the options are spread without a getter, `useQuery({ ...q.lanterns.queries.get(id), refetchOnWindowFocus: false })`.

## Keys in detail

- A key has four parts: the backend, the controller, the action and an object with the values of the call (`{}` when there are none).
- That object is flat. It has one member per value, whether the method takes it as a parameter or in its [params object](../reference/typescript-client.md#the-parameters-of-a-method): for a method `items(id, { page })` the members are `id` and `page`. A member has the name of the action's parameter, also where TypeScript reserves the word (`default`).
- **A query sends the values its key was made with.** `queries.list(params)` copies the params object, so changing `params` afterwards does not reach a query that exists already. Otherwise the next fetch would store the answer to the new values under the key of the old ones. A collection inside it and a query object are not copied: replace them instead of changing them.
- TanStack compares keys by value and ignores the order of an object's members. A parameter that is `undefined` is not part of the key; one that is `null` is.
- Header values are part of the key, so two values of a header are two cache entries.
- A mutation has a key too, `[backend, controller, action]`, which `useIsMutating` and `useMutationState` can filter by.

TanStack matches a key in a filter as a **prefix**. `keys.all()` (two parts) reaches every query of a controller. The object of parameters is matched member by member, and a generated key names every parameter of the action, so with plain values it reaches one request. An object from the query (`[FromQuery]`) is in the key as it was given, and its members are matched one by one too: a key with fewer members reaches the requests with more ([A list with parameters](#a-list-with-parameters)). Three parts reach every query of one action:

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
const typed = queryClient.getQueryData(q.items.queries.get(1, { tenant: null }).queryKey); // Item | undefined
const untyped = queryClient.getQueryData(q.items.keys.get(1, { tenant: null }));          // unknown
```

Both name the same cache entry. Use `keys` for filters (`invalidateQueries`, `cancelQueries`), and `queries.….queryKey` where you read or write data. For the answer of a mutation, see [Writing an answer into a query](#writing-an-answer-into-a-query).

## A key of your own

The generated keys are fixed ([ADR 0041](../adr/0041-tanstack-query-building-blocks.md)): they start with the backend and the controller. An application may want keys by what it shows instead, for example everything about one lantern under `["lantern", id, …]`, although two controllers answer. A generated query does not take another key: `{ ...q.lanterns.queries.get(id), queryKey: ["lantern", id] }` does not compile (TS2769), because the generated options fix the type of the key. Write the options with TanStack's `queryOptions` and call the client method yourself:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/OwnKeyCases.cs#tanstack-own-key -->
```ts
/** What we show about one lantern, whichever controller answers, under ["lantern", id, …]. */
export function lanternQueries(client: HarborClient) {
    return {
        details: (id: number) => queryOptions({
            queryKey: ["lantern", id, "details"],
            queryFn: ({ signal }) => ok(client.rest.lanterns.get(id, { signal })),
        }),
        keepers: (id: number, page: number) => queryOptions({
            queryKey: ["lantern", id, "keepers", { page }],
            queryFn: ({ signal }) => ok(client.rest.keepers.list({ lanternId: id, page }, { signal })),
        }),
        // The server answers 204 where there was no inspection, and ok() gives undefined then.
        inspection: (id: number) => queryOptions({
            queryKey: ["lantern", id, "inspection"],
            queryFn: async ({ signal }) => (await ok(client.rest.lanterns.inspection(id, { signal }))) ?? null,
        }),
    };
}
```

In a Vue component, with the getter:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/OwnKeyTests.cs#tanstack-vue-own-key -->
```ts
const about = lanternQueries(useHarborClient());

const details = useQuery(() => about.details(props.id));
const keepers = useQuery(() => about.keepers(props.id, page.value));
```

In a React component:

<!-- snippet: tests/SignWeave.Generators.React.Tests/TanStack/OwnKeyTests.cs#tanstack-react-own-key -->
```tsx
const about = lanternQueries(useHarborClient());

const details = useQuery(about.details(id));
const keepers = useQuery(about.keepers(id, page));
```

`queryOptions` comes from `@tanstack/vue-query` or `@tanstack/react-query`, `ok` and `HarborClient` from `generated/client`. The generated function does four things that are yours to do here:

- **Pass `signal` on,** so that a cancelled query ends its request.
- **Make `undefined` into `null`** where the answer may have no body (a 204, an optional body). TanStack does not take `undefined` as data: the query would fail with "data is undefined".
- **Put every value of the request into the key.** Two requests that differ only in a value the key lacks share one entry, and one page shows the other's answer.
- **Send the values the key was made with.** Take them as parameters, as above. A query function that reads `props.id` itself reads it when it runs, and may store another lantern under the key.

The type of `data` comes from the client method, also for `getQueryData(about.details(id).queryKey)`.

**What it costs:** a key of your own is an entry of its own.

- `q.lanterns.queries.get(1)` and `about.details(1)` send one request each and hold the lantern twice. After a change one can show the old state while the other shows the new one. Use one of the two for an operation, in the whole application.
- **`q.lanterns.keys.all()` does not reach it.** Where a mutation changes a lantern, invalidate `["lantern", id]` as well. Or let your key start with the generated one, `[...q.lanterns.keys.all(), …]`, as [an infinite query](#infinite-queries) does: then the controller's invalidation reaches it.
- Apart from that, do not start a key with the backend's name (`"harbor"`), so that it cannot meet a generated one.

### Everything about one resource

You do not need keys of your own to load everything about one resource again. The values of a call are the fourth part of a generated key, so a filter can look at them:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/OwnKeyCases.cs#tanstack-one-resource -->
```ts
/** Marks everything about one lantern stale. What a page shows of it loads again at once. */
export async function lanternChanged(queryClient: QueryClient, q: HarborQueries, id: number): Promise<void> {
    await Promise.all([
        // The queries of its controller, except those about another lantern. A list has no id.
        queryClient.invalidateQueries({
            queryKey: q.lanterns.keys.all(),
            predicate: ({ queryKey }) => {
                const values = queryKey[3] as { id?: number } | undefined;
                return values?.id === undefined || values.id === id;
            },
        }),
        // One action of another controller, by the name the value has there: every page of it.
        queryClient.invalidateQueries({ queryKey: [...q.keepers.keys.all(), "list", { lanternId: id }] }),
        // The keys of our own.
        queryClient.invalidateQueries({ queryKey: ["lantern", id] }),
    ]);
}
```

- **`predicate` is asked for the entries that `queryKey` reaches.** With the controller's prefix it chooses by the values, whatever the action: here `get` and `inspection` of this lantern, and the lists, which show it too. A key of your own under the prefix may have something else in that place or nothing, hence `| undefined` and `?.`.
- **For one action no `predicate` is needed.** TanStack matches the object member by member, so `{ lanternId: id }` reaches every page of the keepers' list.
- **The names are not checked.** After a parameter is renamed in the backend, `id` or `lanternId` in a filter still compiles, and reaches nothing or too much. Keep such a function in one place.
- **A query on the page loads again at once,** the others the next time a page shows them. To load those before a navigation as well, see [Reload first, then navigate](#reload-first-then-navigate).

A mutation calls the function in its `onSuccess`. A hub event that names the resource calls it for what others change:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/OwnKeyCases.cs#tanstack-one-resource-hub -->
```ts
/** Call it once, where you make the client and the QueryClient, not in a component. */
export function followLanterns(client: HarborClient, queryClient: QueryClient): () => void {
    const q = createHarborQueries(client);
    return client.hubs.harbor.client.onLanternChanged((id) => void lanternChanged(queryClient, q, id));
}
```

- `client.hubs.harbor.client` is the typed client of the shared connection ([Subscribe to a hub](hubs.md)). The subscription does not start the connection: call `client.hubs.harbor.start()`, or use the composable or the hook of the hub, which does.
- **An event sent while the connection is down does not come later.** If that matters, mark the queries stale when the connection is up again: `client.hubs.harbor.onStateChanged(…)` calls you with each new state.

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
- **Every try is a request of its own.** With the default `retry`, a query that fails sends its request up to four times, and the client's [`onResponse`](../reference/http-adapter.md#every-response) runs for each answer. A hook that reacts once guards itself. Mutations are not tried again by default.
- **A mutation started offline waits.** With TanStack's default `networkMode: "online"` it is paused while TanStack knows the browser is offline, after the window's `offline` event: `isPending` and `isPaused` are `true`, and no request is sent. Its `onMutate` runs at once all the same, so an optimistic update applies while the request waits. TanStack starts as online and changes only on the window's `online` and `offline` events; it does not read `navigator.onLine`. A page loaded offline, or a server that is down, sends the request, and the mutation fails with a `TypeError`. The paused one is sent when the network comes back, also when the user has gone to another route in the same tab. After a reload of the page or a closed tab it is gone. When it is sent, the `onSuccess` of `useMutation` runs in any case. The one `mutate` takes runs only if the component is still mounted, and only for the last call of `mutate` ([Reload first, then navigate](#reload-first-then-navigate)). For a write that must not arrive later, set `networkMode: "always"`, on the mutation or as `defaultOptions.mutations.networkMode`: the request is sent at once, and offline the mutation fails with the network error (`TypeError`), which the page can show.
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

- What to show does not depend on the query: an `ApiError` has the title, the detail and the messages per field of a problem as `error.problem` and `error.validationErrors` ([One error display for the whole application](responses.md#one-error-display-for-the-whole-application) has a function for `showError`).
- A component that shows `error` itself asks the same. In a Vue template: `v-if="query.error.value && !isHandled(query.error.value)"`. The result of `useQuery` is an object of refs, which a template does not unwrap; a destructured `const { error } = useQuery(…)` needs no `.value` there. In React: `{query.error && !isHandled(query.error) && …}`.
- `throwOnError: (error) => !isHandled(error)` keeps a handled error away from an error boundary.
- A mutation's `onError` gets the same error; a `MutationCache` takes the same `onError`.

## Infinite queries

`queries.list(…)` is made for `useQuery`. **Do not spread it into `useInfiniteQuery`:** its query function ignores `pageParam`, so every page would load the first page again. Write the options yourself, with a key under the controller's prefix and a query function that passes the page on. Here `client.rest.items.list({ page, search }, options)` is the generated client method:

<!-- snippet: tests/SignWeave.Generators.Vue.Tests/TanStack/TanStackQueryCases.cs#tanstack-infinite -->
```ts
// A key of its own, under the controller's prefix, and a queryFn that passes pageParam on.
return infiniteQueryOptions({
    queryKey: [...q.items.keys.all(), "list", "infinite", { search }] as const,
    queryFn: ({ pageParam, signal }) => ok(client.rest.items.list({ page: pageParam, search }, { signal })),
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

The Vue and React snippets are from the sample frontends, [`samples/frontends/vue`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vue/README.md) and [`samples/frontends/react`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/react/README.md). Their end-to-end tests cancel an order on the orders page. The examples for keys, the cache, retries and infinite queries come from the tests of `queries.ts`. Those tests type-check the examples against `@tanstack/vue-query` and `@tanstack/react-query`, and run them with a real `QueryClient`. So do the tests of the examples for a key of your own, against a backend that runs in the test, with its hub. The examples for a query's error, the form, the save, the list with parameters, what a mutation keeps, writing an answer into a query and the header of the answer come from a test of the Vue target that runs them with Vue, `VueQueryPlugin`, the generated plugin and a stand-in for `fetch`. The test treats the runtime as a browser, so TanStack's default `retry` of 3 applies; it sets the retry delay to 0. For a reload under way, its stand-in holds the answer of a request until the test lets it go, and checks both orders: the reload reads the object before the mutation writes it, or after another write that follows the mutation. The tests run with `@tanstack/vue-query` and `@tanstack/react-query` 5.108.4.
