# ADR 0041: TanStack Query building blocks for Vue and React

Date: 2026-12-03
Status: Accepted

Builds on ADR 0037 (the entry point), ADR 0039 (queries and mutations) and ADR 0040 (`ok()` and `ApiError`). Applies to the `vue` and `react` targets.

## Context

The clients classify every REST operation as a query or a mutation (ADR 0039), every operation has its URL, and `ok()` turns a call into "the body, or an `ApiError`" (ADR 0040). With TanStack Query, each project still writes the same pieces by hand for every operation: a cache key (TanStack's query key), a `queryFn` that passes the abort signal on, the options for a mutation, and the types of `data` and `error` (#296).

The maintainer settled the frame in the issue: factories bound to a client, three groups per controller (`keys`, `queries`, `mutations`), the shape of a key, how parameters are passed, what `data` and `error` are, which operations get no query, that mutations invalidate nothing, the option `tanstackQuery: true`, a file `queries.ts`, and TanStack Query v5. This record writes that frame down and decides what it left open.

## Decision

### 1. The option and the file

- **`tanstackQuery: true`** is a target option of the `vue` and `react` adapters, default `false`. With `false` the output is byte for byte what it was.
- On the `typescript` adapter it is a configuration error, as `restWrappers` is on `dotnet` (ADR 0022): that adapter takes no options, so the file fails to load with "the typescript adapter takes no options". The plain TypeScript target has no framework package to import `queryOptions` from.
- **With the option,** and where the backend has REST controllers, the target writes **`queries.ts`** next to `client.ts`, and `client.ts` gets one more line: `export * from "./queries";`. Without REST controllers nothing is written and nothing is exported: there is nothing to query.
- **Only `queries.ts` imports TanStack** (`@tanstack/vue-query` or `@tanstack/react-query`). Through the line in `client.ts`, an application that imports the entry point imports TanStack too; that application asked for it with the option.

### 2. Factories bound to a client

```ts
const q = createSampleBackendQueries(client); // anywhere
const q = useSampleBackendQueries();          // in a component: the provided client
```

- **`create<Root>Queries(client)`** takes a `<Root>Client` (ADR 0037) and returns one object with a member per controller, named as in `client.rest` (`q.items`).
- **`use<Root>Queries()`** takes the provided client, as `use<Root>Client()` does. Vue: `create<Root>Queries(use<Root>Client())`, a new object per call (it holds only functions). React: the same, memoised on the client with `useMemo`.
- **`<Root>Queries`** is the type of the object.
- No module-level state: the keys are module-level functions without state; everything that uses the client is created by the factory.

### 3. Three groups per controller

```ts
q.items.keys.all()            // ["sampleBackend", "items"]
q.items.keys.get(id)          // ["sampleBackend", "items", "get", { id }]
q.items.queries.get(id)       // queryOptions(...) of @tanstack/vue-query or @tanstack/react-query
q.items.mutations.create()    // mutationOptions(...)
```

Every controller has all three groups; a group may be empty (a controller without queries has `queries: {}`).

### 4. Keys

- **A query's key is `[root, controller, action, parameters]`**, a readonly tuple (`as const`).
  - `root`: the entry point's root name in camelCase (`SampleBackend`: `"sampleBackend"`).
  - `controller` and `action`: the strings of `HttpRequest.operation` (`"items"`, `"get"`), so a key and a request name an operation the same way.
  - `parameters`: one object with a member per parameter of the client method, named as the method names them: path, query, header, body and form parameters. The per-call options are not part of it.
- **Decided: the object is always there,** also for an operation without parameters (`{}`). Every key of an operation has four parts, and a prefix of three (`[...q.items.keys.all(), "get"]`) matches every key of that operation.
- **`keys.all()`** is `[root, controller]`, the prefix of every key of the controller. `invalidateQueries({ queryKey: q.items.keys.all() })` marks every query of the controller stale: TanStack matches a filter's key as a prefix.
- **Decided: an action named `all`** has its key under `all_` in `keys` (more `_` until the name is free), so `keys.all()` stays the controller's prefix. Its query is `queries.all`, as the client method is.
- **`undefined` is no part of a key.** TanStack hashes a key with `JSON.stringify` and sorts an object's members by name (`hashKey`); `JSON.stringify` leaves out a member whose value is `undefined`. So `{ id: 1, cursor: undefined }` and `{ id: 1 }` are the same key, and the order of the members does not matter. `null` is a value: `{ cursor: null }` is another key than `{}`, although the client sends the same request for both (it leaves out `null` and `undefined` alike). Two cache entries for one request are harmless; making `null` disappear would make the key differ from what the caller passed.
- **Header parameters are part of the key**, so two values of a header are two entries.

### 5. Queries

- **Which operations:** those ADR 0039 classifies as queries, minus those whose answer is a file (a success arm with `FileResponse`) or a stream, and those that take a file (a form field of type `IFormFile` or a collection of them, or a whole `IFormCollection`). Such an operation has no entry under `queries` and none under `keys`: a cache of `Blob`s is rarely wanted, and a `File` in a key cannot be hashed. Its method in `client.rest` is unchanged.
- **The factory takes the client method's parameters, in its order** (without the per-call options), and returns the framework's own **`queryOptions(...)`**, so `useQuery`, `useQueries`, `queryClient.fetchQuery`, `prefetchQuery` and `ensureQueryData` take it as it is, and `queryClient.getQueryData(options.queryKey)` is typed by the key's data tag.
- **`queryFn`** calls the client method with the parameters and `{ signal }` from TanStack's query function context, the per-call option every generated method takes (ADR 0034). TanStack aborts the request when the query is cancelled or no longer used.
- **`data` is what `ok()` returns** for the operation: the body of the success arm, the union of the bodies of several, `unknown` for an action that says nothing about its success (ADR 0040, 7).
- **Decided: `undefined` becomes `null` in a query.** TanStack refuses a query whose function resolves to `undefined` (the query fails with "data is undefined"). `ok()` gives `undefined` for a success without a body (204) and for an optional body that is missing. The query function gives `null` instead, and the type says so: where `ok()` is typed `T | undefined`, `data` is `T | null`. A mutation keeps `undefined`, which TanStack allows there.
- **`error` is `ApiError`** (superseded by the addendum below: it is TanStack's `DefaultError`). The options are made with the type arguments `queryOptions<TData, ApiError, TData, TKey>`, so `error` is `ApiError | null` in `useQuery` and the key's data tag carries it. Generated code does not augment TanStack's global `Register` interface: that would change the error type of every query of the application, also of those that do not call this backend.
- **What `ApiError` does not cover:** a network failure (`TypeError`), a refused value (`RangeError`, ADR 0030) or a body that breaks its declared shape still reject the query with what they are. The type says `ApiError` because a status is what a caller handles; the guide says to check `instanceof ApiError` where the difference matters.

### 6. Mutations

- **Which operations:** every operation ADR 0039 classifies as a mutation, except one that streams its response (it has no method). A file upload or download is a mutation like any other.
- **`mutations.<action>()`** takes nothing and returns the framework's **`mutationOptions(...)`** with `mutationKey` `[root, controller, action]` and `mutationFn`.
- **`mutationFn` takes one object**, of a generated type **`<Controller><Action>Variables`** (`ItemsCreateVariables`), with a member per parameter of the client method, named as the method names them, also for a single parameter. It calls the method with the members in the method's order. An optional parameter is an optional member that also takes `undefined` (`cursor?: string | null | undefined`), so it can be passed on under `exactOptionalPropertyTypes`.
- **Decided: an operation without parameters has no Variables type;** its `mutationFn` takes `void`, so `mutate()` is called without an argument.
- **Decided: a `mutationKey`.** It costs nothing and lets `useIsMutating` and `useMutationState` find the mutations of a controller or an action by the same prefix as the queries' keys.
- **`data` is what `ok()` returns, `error` is `ApiError`,** as for a query (superseded by the addendum below: `DefaultError`).
- **Mutations invalidate nothing.** The generated code never touches a `QueryClient`. Which queries a mutation makes stale is the application's knowledge; the guide shows `onSuccess` with `invalidateQueries({ queryKey: q.items.keys.all() })`.

### 7. Names

- **The groups are members of the controller's object,** so a controller named `Keys`, `Queries` or `Mutations` is `q.keys.keys`, `q.queries.queries`: no collision. An action named `keys`, `queries` or `mutations` is a member of a group. `all` is the one name a group reserves (section 4).
- **What the file declares** has a `$` in its name where a parameter could otherwise hide it (`ok as ok$`, `queryOptions as queryOptions$`, `rest$`, `query$`): no C# name has a `$`. The parameters of a query factory have the names of the client method's parameters, which avoid TypeScript's reserved words already (#162).
- **A schema type with a name the file uses** (a DTO named `ItemsCreateVariables`, `ApiError`, `<Root>Client`) is imported into `queries.ts` under an alias (`ItemsCreateVariables as $ItemsCreateVariables`), as `rest-client.ts` does for globals (#243). The generated Variables type keeps its name.
- **Decided: two Variables names that come out the same** (a controller `A` with an action `BC`, a controller `AB` with an action `C`) are told apart with a trailing `_` on the later one, in the order of the model.

### 8. Vue: plain values and a getter

The factories take plain values. A component passes a getter, so the query follows its props and refs:

```ts
const item = useQuery(() => q.items.queries.get(props.id));
```

`useQuery(q.items.queries.get(props.id))` reads `props.id` once and never follows it. The guide names this trap. Making the factories take refs would make every parameter `MaybeRefOrGetter<T>`, complicate the key's type and differ from React; the getter does the same with one arrow.

### 9. Minimum versions

**Decided: `@tanstack/vue-query` 5.100.11 and `@tanstack/react-query` 5.100.11.** Measured by installing each version, then type-checking and running a consumer:

- `useQuery(() => options)` follows the getter at run time already in 5.80.0. Its types accept a getter that returns `queryOptions(...)` from vue-query 5.91.0.
- vue-query exports `mutationOptions` from 5.99.0. react-query has had it longer.
- **Up to vue-query 5.100.10,** two things do not compile:
  - the generated helper, which passes a key of a generic type to `queryOptions`;
  - a getter that spreads options and adds one, `useQuery(() => ({ ...options, enabled }))`. This fails for hand-written options too, not only for generated ones.

  Both compile from 5.100.11. The second is a pattern every Vue page needs, so 5.100.11 is the minimum, not an older version with a cast in the generated code.
- One number for both packages keeps the documentation simple. The type tests and the runtime tests of the generated code pass on 5.100.11, and on the version the repository installs (5.108.4).

## Consequences

- An application with TanStack Query gets its keys, query options and mutation options from the generator and writes only the invalidations.
- **No change without the option**: the output of every target is byte for byte what it was. With it, `queries.ts` is added and `client.ts` has one more line.
- A new warning, **`SW2036`**: an operation that `[ClientQuery]` or a pattern of `operations.queries` explicitly classifies as a query **against the default** of its HTTP method (a `POST`, `PUT`, `PATCH` or `DELETE`), and that has no query because it answers with a file or a stream or takes a file. It is reported only for a `vue` or `react` target with `tanstackQuery: true`.
  - A `GET` that downloads a file is a query by default and gets no query silently: nothing says it was meant to be cached.
  - **Decided:** the same holds where an attribute or a pattern only repeats the default (`[ClientQuery]` on a `GET`). `SW2034` and `SW5005` already say to remove it, and removing it must not change what `SW2036` says.
  - For a stream, the message points to the operation's URL and an `EventSource`, as `SW2019` does: a stream has no method to call. For a file it points to the client method.
- `@tanstack/vue-query` and `@tanstack/react-query` are development dependencies of `tests/TypeScriptCheck` and of the Vue and React sample frontends.

## Open points

- **Cache identity per server and per user.** A key holds the root name, not the base URL and not the signed-in user. Two clients of one root against different servers that share one `QueryClient` share entries: the second server's query is answered from the first one's cache (measured). For now the guide says to use one `QueryClient` per server and to call `queryClient.clear()` on sign-out or a change of user. Whether the keys should get a prefix of the application's choice (an option of `create<Root>Queries`, for example) is left to the maintainer: it would change the shape of every key.

## Rejected

- **Factories that take refs (Vue):** see section 8.
- **Generated invalidation per mutation:** the generator does not know which reads a write changes; a guess would be wrong silently.
- **Augmenting `Register`:** it changes the error type of queries that are not this client's.
- **A key without the parameters object for an operation without parameters:** keys of one operation would have different lengths.
- **Keeping `undefined` as a query's data:** TanStack fails such a query at run time.
- **Queries for file downloads:** a cache of `Blob`s by default, and a `File` parameter cannot be part of a key.
- **Module-level keys exported on their own:** they are reachable as `q.<controller>.keys`, and one place to find them is enough.

## Addendum (2026-12-09): `error` is TanStack's `DefaultError` (#371)

Supersedes "`error` is `ApiError`" in sections 5 and 6. The rejection of augmenting `Register` stands.

**Context.** With `ApiError` as the error type, the advice of the guide, `if (error instanceof ApiError) … else …`, left `never` in the other branch, so the type did not help where a general message is shown, and did not report a mistake there. But much more than `ApiError` reaches a query's `error`, because the query function is `ok(client.rest.….…(…))`:

| Thrown | Where |
|---|---|
| `ApiError` | `ok()`, for every arm that is not a declared success (the catch-all arm included) |
| `TypeError` | `fetch` (a network failure, CORS, an invalid URL); a base URL with a user name or a password; a body already read or a connection broken while it is read |
| an `AbortError` `DOMException`, or any abort reason | the request's signal; TanStack's own cancel reverts the query, so its abort does not normally land in `error` |
| anything | a function of the application: `headers`, `accessTokenFactory`, `onUnauthorized` |
| `RangeError` | a refused path value (ADR 0030), a refused header value, an empty collection where one is required, a refused dictionary key |
| `SyntaxError` | a success without its declared body, or JSON that does not parse |
| `TypeError` | JSON `null` or the wrong kind of JSON where the body is not nullable |

The tests of `queries.ts` measure five of these with a real `QueryClient`, in Vue and React: `ApiError` (404), `TypeError` (a closed port), `RangeError` (an empty path value), `SyntaxError` (a 200 without the body) and the `Error` a `headers` function throws.

**Decision.** The options are made with TanStack's own default error type:

```ts
queryOptions$<QueryData$<TData>, DefaultError, QueryData$<TData>, TKey>(…)
mutationOptions$<TData, DefaultError, TVariables>(…)
```

- `DefaultError` is `Error`, unless the application registers another type (`Register { defaultError: unknown }`, TanStack's strict choice), and then that type. So the generated queries have the same error type as every other query of the application, as `QueryCache.onError`, `defaultOptions.retry`, hand-written infinite queries and `useQueries` have it.
- `error instanceof ApiError` narrows to `ApiError` (through `ApiError`'s `Symbol.hasInstance` predicate, ADR 0040); the other branch is `Error`. `isErrorOf<F>(error)` narrows with the arms of one method.
- Generated code still does not augment `Register`: it reads the application's declaration, it does not make one.
- `DefaultError` is exported by `@tanstack/query-core` and re-exported by both packages in every version from 5.0, so the minimum versions of section 9 stand.

**Rejected.**

- *`ApiError | Error`:* it is `Error` with a longer hover, and it ignores a registered `unknown`.
- *Keeping `ApiError` and showing `Register` in the guide:* the type would keep saying something false, and changing it after `1.0.0` would break callers.

**Consequences.** A break at compile time for the `vue` and `react` targets with `tanstackQuery: true`, nothing at run time: code that reads `error.status` or `error.response` without narrowing, `retry` or `throwOnError` typed `(error: ApiError) => …` next to the options of a query, and assignments of `query.error` to `ApiError | null` no longer compile. Narrow with `instanceof ApiError` or `isErrorOf`. A mutation's `onError` typed `(error: ApiError) => …` still compiles: TanStack infers the mutation's error type from that handler again, so `mutation.error` is `ApiError | null` there, the old type and as untrue as before. The guide says not to annotate; a test pins both behaviours.

`DefaultError` is imported into `queries.ts` as `DefaultError$`, so a schema type named `DefaultError` is imported under its own name.

## Addendum (2026-12-31): the values of a params object (#413)

ADR 0044 collects the query and header values of a client method in one object, `params`. What this record says about the parameters of a method reads as follows since then:

- **Keys (section 4):** the parameters object of a key stays flat, with one member per route value, query object, body and form, and one per value of `params`. `q.items.keys.list({ page: 2 })` is `["sampleBackend", "items", "list", { page: 2 }]`, as `q.items.keys.list(2)` was.
- **Queries (section 5):** the factory still takes the method's parameters in its order, so it takes `params` too. It copies the object, so the query sends the values its key was made with.
- **Mutations (section 6):** the Variables object stays flat in the same way. The generated function makes the method's arguments of it, `params` included. Its members are in the order of the method, so the body is before the query and header values.
- **Names (section 7):** a member of a key or of a Variables type has the name of the action's parameter also where that is a word TypeScript reserves, `default` and not `default_`. Only a parameter of a function has to avoid such a word. `queries.ts` imports the `<Controller><Action>Params` types from `rest-client.ts`, and a schema type of such a name gets an alias in both files.
