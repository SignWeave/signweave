# ADR 0034: A shipped HTTP adapter, per-call options and `FileResponse` for downloads

Date: 2026-11-24
Status: Accepted

Amends ADR 0026 (decision 3: downloads in TypeScript).

## Context

The TypeScript clients send every request through an `HttpAdapter` the project writes itself (ADR 0026). Three things were wrong with that (#219):

- **Every project wrote the same adapter.** Base URL, query string, a header with the token, and what to do after a 401: 50 to 80 lines, and each sample frontend had its own copy. The part after a 401 is the one that is easy to get wrong: several requests fail at once, and the token must be renewed once, not once per request.
- **A generated method took no per-call options,** so a request could not be aborted. A parameter cannot be added to every method later without breaking the callers whose action has a parameter of that name, and an implementation of a client interface (a test double) either.
- **A download was a `Blob`** (`readFile`). A `Blob` is in memory as a whole, and it says nothing about the file's size; its name was there only where the platform has `File`. A return type cannot change later without breaking every caller.

The last two change the shape of generated methods. They had to be settled before the first beta, which is why they come with the adapter and not after it.

## Decision

1. **The adapter contract grows additively.**
   - `HttpRequest` gains `signal?: AbortSignal`.
   - `HttpResponse` gains `readonly body?: ReadableStream<Uint8Array> | null`.
   - Both are optional: an adapter written against ADR 0026 still is an `HttpAdapter`, and a `fetch` `Response` still is an `HttpResponse`.
2. **Every generated REST method takes `options?: RequestOptions` as its last parameter.**
   - `RequestOptions` is `{ signal?: AbortSignal }`. It is an object, so a later option is a member and not another parameter.
   - *(Note, #413: it is still the last one. The query and header values before it are one object since ADR 0044, so a caller without any passes `undefined` once.)*
   - The method passes the signal to the adapter. Without one the request has no `signal` member.
   - A parameter of the action that is itself called `options` keeps its name; the generated one steps aside (`__options`), like the method's other names (#162).
   - The Vue composables and the React hooks hand out the client, so they need no change.
3. **A download is a `FileResponse`,** not a `Blob`.
   - `fileName` (from `Content-Disposition`), `contentType`, `size` (from `Content-Length`), `stream()` and `blob()`.
   - `fileName` is `filename*` before `filename`, read from the header's parameters with their quoting, and of either only the last path segment, for `/` and `\` alike (RFC 6266, section 4.3): the server names the file, not the place.
   - `size` is `undefined` when the response has a `Content-Encoding` other than `identity`, because `Content-Length` then counts the compressed bytes, and for a length above `Number.MAX_SAFE_INTEGER`.
   - The method returns when the headers are there. The body is read by `stream()` or `blob()`, once; a second read throws a `TypeError`.
   - `stream()` is the adapter's `body` when it has one. Otherwise it is the stream of the `Blob`, read when the stream is first read.
   - `blob()` is what `readFile` returned: a `File` with the name where the response has one and the platform has `File`.
   - A file arm of a multi-status result is `{ status: 200; body: FileResponse }`.
   - `fileResponse(response)` of the runtime replaces `readFile`.
4. **SignWeave ships an adapter:** `createHttpAdapter(options)` in `runtime/http-client.ts`, built on `fetch`.
   - `baseUrl` stands in front of every path, and a path without a leading `/` gets one. A base URL with a query or a fragment is refused with a `TypeError` when the adapter is created: the path would be appended behind it. A query value that is an array is one pair per value.
   - `headers` may be async and is called for every request, and again for a repeated one. Its type is `Record<string, string | undefined>`, and an `undefined` value is no header: `token ? { Authorization: … } : {}` has that type for the compiler, with and without `exactOptionalPropertyTypes`, and `Record<string, string>` refused it.
   - A header of the request wins over one of the same name, compared without case. Otherwise `content-type` and `Content-Type` would both reach `fetch`, which joins them.
   - `credentials` is passed to `fetch`.
   - A `FormData` body is sent without a `Content-Type`, whoever set one.
   - The `fetch` response is returned as it is. A status that is not 2xx is a response; the adapter throws only what `fetch` throws.
   - It is a file of its own. `runtime/http-adapter.ts` stays the contract, without a dependency on `fetch`, and a project with its own adapter never loads the shipped one.
5. **`onUnauthorized` is called when a response is 401.**
   - **One call at a time.** While a call runs, every further 401 waits for it. The call is not started again.
   - **A call's outcome is that of every request that was sent before the call finished,** whenever its 401 arrives. A request whose 401 arrives while a call runs waits for that call, also when an earlier one finished since the request was sent. A request whose 401 arrives when none runs takes the outcome of the last call, if that finished after the request was sent. Only a request sent after the last call finished starts a new one.
     - **`true`** repeats the request once, with fresh headers.
     - **`false`** hands it its 401. Requests on their way when a session ends therefore cost one call, not one each.
     - **A throw** fails it with that error, and nothing is repeated. A failed renewal is not tried again for a request that was already on its way. We considered treating a throw as `false`. That would hide a failed renewal (the network is down) behind a 401, and "the session is over" already has a way to be said.
   - **At most once per request.** The answer to the repeated request is the caller's, also a second 401, and `onUnauthorized` is not called for it.
   - **An abort ends the wait.** A request whose signal is aborted while the call runs fails with the signal's abort reason at once, whatever the call then resolves to, and is not repeated. The call itself goes on for the other requests.
   - **A request that starts while a call runs is sent at once,** with the headers of that moment, and is repeated after the call. Holding it back until the call is over would save that round trip. It would also make every request wait on `onUnauthorized`, including those that need no token and those of a call that never returns. The wasted round trip is the known cost.
   - Every body the contract allows (`string`, `FormData`) can be sent again, so every request can be repeated.
6. **`FileResponse` and `RequestOptions` are reserved names** in REST signatures of the TypeScript family (#54): `rest-client.ts` imports both next to the schema types. `RequestOptions` is reserved for every client, `FileResponse` once the client has files or forms. `Blob` stays reserved for uploads.
7. **The .NET client is unchanged.** Its facade takes an `HttpClient` (ADR 0012), its methods have a `CancellationToken`, and its downloads are a `FileResponse` already (ADR 0026).

### Left to other issues

- **#185:** upload progress (which needs `XMLHttpRequest`), raw uploads (`body: Blob`), and the guided layer for large files. With raw bodies comes the request whose body cannot be sent again; it will not be repeated after a 401.
- **#88:** one entry point for all clients, a Vue plugin with `provide`/`inject`, shared hub connections. Until then a client is created per controller and takes its adapter, so an API with anonymous and authenticated endpoints uses two adapters. (Note: done in ADR 0037.)
- **Hub connections** do not use the adapter. A hub's token still comes from its `accessTokenFactory`.

## Consequences

- **Breaking for the TypeScript family:**
  - a download is a `FileResponse`; code that used the `Blob` calls `await file.blob()`;
  - `readFile` is gone from the runtime; `fileResponse` replaces it;
  - a class or object that implements a generated client interface keeps compiling, since a method with fewer parameters is assignable, but it ignores the options;
  - a type called `FileResponse` or `RequestOptions` in a REST signature has to be renamed for these targets.
- **A project needs no adapter of its own.** The sample frontends lost theirs.
- **A download no longer has to fit into memory,** as long as the adapter has a stream. With an adapter without `body`, `stream()` still works and still buffers.
- **A download method resolves when the headers are in.** A failure while the body arrives (a broken connection, an abort) comes from `blob()` or from reading the stream, where it came from the method before.
- **A download that is never read holds its connection** until the response is collected. The method cannot know whether the caller will read it; `stream().cancel()` lets go of it.
- **`size` is not known for a compressed download,** and a cross-origin page cannot tell that a download is compressed unless the backend exposes `Content-Encoding`.
- **The shipped adapter needs `fetch`, `AbortSignal.throwIfAborted` and `ReadableStream`:** current browsers and Node 18 or later.
- **The output has one more file,** also for a consumer that writes its own adapter. A bundler drops it when nothing imports it.
- **`onUnauthorized` on the adapter that the renewing client uses is a deadlock:** a 401 from the refresh endpoint waits for the call that is waiting for it. The documentation shows the two-adapter pattern ([A token for some clients only](../reference/http-adapter.md#a-token-for-some-clients-only)).

## Addendum (2026-11-30): `HttpResponse` has a required `clone()` (#263)

A wrapper around an adapter could not look at a response's body: reading it used up what the generated client reads next, and a response cannot be rebuilt in general (a file's stream, headers the adapter keeps to itself). The fetch API answers this with `Response.clone()`.

- **`clone(): HttpResponse` is a required member** of `HttpResponse` in `runtime/http-adapter.ts`: a copy whose body can be read without consuming the response's own. A `fetch` `Response` has it, so the shipped adapter, and every adapter that returns a `Response`, is unchanged.
- **Required, not optional:** a wrapper is written against the interface, not against one adapter. With an optional member every wrapper would need a fallback for an adapter without it, and there is none that keeps the body for the client.
- **Breaking** for a hand-written adapter that builds its responses: it adds `clone()`, typically a function that builds a second response over the same bytes (a `Blob` and a string can be read again). Contrary to section 1, the contract did not grow additively here; `AdapterContractCheck` now holds an adapter with `clone()` to the contract, and refuses a response without it.
- **The generated client does not call `clone()`.** It reads each body once, as before; the member is there for code between the client and the adapter.
- `docs/reference/http-adapter.md` shows a wrapper that reads a cloned 403 body and passes the original on; the documentation example runs it against an adapter on `fetch` and one of its own.

## Addendum (2026-12-08): `headers` gets the request (#357)

A backend with a cookie session and a rule against cross-site request forgery wants a header on `POST`, `PUT`, `PATCH` and `DELETE` and none on `GET`, `HEAD` and `OPTIONS`. `headers` was called without arguments, so it could not tell the requests apart, and such a project wrapped the shipped adapter in one of its own.

- **`headers?: (request: HttpRequest) => …`** of `createHttpAdapter`, and so of the entry point, which forwards `HttpAdapterOptions["headers"]` and calls it with the request it is given.
- **What it receives:** a shallow copy of the request as the client built it, before the adapter's own headers are added: `operation`, `method`, `path`, `query`, `body`, `signal` and the client's own `headers` (`Content-Type` of a JSON body, `[FromHeader]` parameters). `method` is upper-case: the emitter writes `RestMethod` with `ToUpperInvariant()`. The copy's `headers` and `query`, the query's collections included, are its own, so changing them changes nothing that is sent, neither now nor for a repetition. The body is shared: a `FormData` is the one that is sent, and it is for reading only. A copy is the cheaper promise to keep than a readonly type, whose members TypeScript makes readonly one level deep only.
- **When it is called:** for every send, the repetition after `onUnauthorized` resolved to `true` included, and for downloads and form uploads, which go through the same `send`. Not for the `url` of an operation that streams its response (there is no call), and not for hub connections, which do not use the adapter.
- **The merge order is unchanged:** a header the client sets itself wins over one of `headers`, whatever the case of the names; at the entry point the token of `accessTokenFactory` wins over an `Authorization` of `headers`.
- **Compatibility:** a function without the parameter (`() => …`) compiles and behaves as before. Code that calls the option itself, a wrapper around the options or a call of `headers?.()` on the client options, must pass the request on (TS2554 otherwise): breaking for those callers, which the CHANGELOG says. The parameter is not optional: a caller that forgets it would hand the function `undefined`, and a function that reads `request.method` would fail at run time instead of at compile time.
- **Rejected:** a `method` or a query/mutation flag on `HttpOperation`. Since #335 a `GET` that navigates is a mutation, so the classification is not the HTTP method a rule asks about, and a flag gives neither the path nor the body. A dedicated option for CSRF: one special case per pattern (a fixed header, an antiforgery token from a cookie, a header per path), where the request covers them all.
- **Hubs:** under such a rule the negotiation of a hub, a `POST` of SignalR's own, is refused. The guide shows both remedies, tested against a hosted backend: the hubs' paths out of the rule, or the header through `configure` and SignalR's `withUrl(url, { headers })`, which takes the URL again and merges its options into those the entry point set (`{ ...before, ...given }` since SignalR 6), so `accessTokenFactory` stays.
- **.NET** is unchanged: a `DelegatingHandler` in `HttpMessageHandler` of the options sees every request with its method, the hub connections' negotiation included.

## Addendum (2026-12-31): an injectable `fetch` (#402)

The shipped adapter called the global `fetch`. Whoever wanted another function under it replaced `globalThis.fetch` for every client of the process, or wrote an `HttpAdapter` and lost `headers`, `credentials`, the shared handling of a 401 and `onResponse`. Two uses came up: a test that runs the client with its hooks against prepared answers, and a request that has to outlive the page (`keepalive`), such as one that releases a lock while an editor closes.

- **`fetch?: (url: string, init: RequestInit) => Promise<Response>`** of `createHttpAdapter`, and of the entry point, which forwards it. The type is what the adapter passes, not `typeof fetch`: a mock written for `(url: string, init: RequestInit)` is no `typeof fetch`, whose first parameter may also be a `URL` or a `Request`, while the global `fetch` fits the narrow type.
- **It sends every request of its client,** the one that is repeated after `onUnauthorized` included, and no request of another client. It gets the same `init` as the global `fetch`: method, merged headers, body, credentials and signal.
- **It is called as a plain function,** not as `options.fetch(…)`: a platform's `fetch` refuses a `this` that is not its own with "Illegal invocation", so `fetch: window.fetch` would fail at the first request.
- **Without the option the global `fetch` is looked up at each request,** as before, not when the adapter is created. Tests and instrumentations replace the global after an application has created its client.
- **No option per call.** `RequestOptions` is an object (section 2), so a member such as `keepalive` can be added later. Until a second need shows up, a client of its own whose `fetch` sets `keepalive` is enough. Such a client asks `headers` and `accessTokenFactory` while the page unloads, so they must not wait for the network, and it repeats nothing once the page is gone. Both were tried with a headless Chromium, whose pages sent the requests from `pagehide`.
- **Refused next to an adapter of one's own,** as the other options of the shipped adapter are: the same `TypeError`, and in the first overload `HttpAdapterOptions["fetch"] & SetByYourAdapter` (ADR 0043, decision 2). With `never` in its place, `fetch: () => new Promise((resolve) => …)` did not compile through the entry point: TypeScript took its result as `Promise<unknown>` from the first overload.
- **Hub connections are not covered:** SignalR sends with an HTTP client of its own, which `withUrl` takes as `httpClient`.
- **A shipped adapter passed as `adapter` next to `accessTokenFactory`** is documented, not changed. The entry point adds the token to the request's own headers (ADR 0037, decision 4), and those win over the adapter's `headers` (section 4), so after `onUnauthorized` of that adapter the request is repeated with the old token. The entry point cannot tell a shipped adapter from another one, and a header of the request has to win, or a header parameter would lose. The ways out are the options at the entry point itself, or the token in the adapter's `headers` without `accessTokenFactory`; `ClientEntryRuntimeTests` holds all three.
- **.NET** has the counterpart already: `HttpMessageHandler` in the options of the façade, for the REST clients and the hubs' HTTP alike.

## Addendum (2026-12-31): which 401s take part in `onUnauthorized`, and `repeated` (#401)

Extends section 5, the addendum of #266 to ADR 0018 (point 4: the context with the operation, anonymous operations left out) and ADR 0043 (`ResponseContext`, `onResponse`).

**Context.** Concurrent 401s share one call of `onUnauthorized`, and its outcome is that of every request that was sent before it finished. Since #266 the hook gets the operation, so it looks as if it could decide per operation. It cannot: it runs for the first 401 only. An application with a cookie session lets `getMe` renew the session after a 401 and deals with the 401 of `logoutAll` itself. Both are authorized, so the exclusion of anonymous operations does not help. With `onUnauthorized: ({ operation }) => operation.action !== "logoutAll"` and both requests on their way:

| First 401 | The hook returns | Requests sent, `getMe` / `logoutAll` | Wanted |
|---|---|---|---|
| `getMe` | `true` | 2 / 2 | 2 / 1 |
| `logoutAll` | `false` | 1 / 1 | 2 / 1 |

A 401 that arrives after the call finished takes its outcome too. And `onResponse` could not tell a 401 that was handed on at once from the 401 of a repeated request.

**Decision.**

- **`shouldRefresh?: (context: ResponseContext) => boolean`** of `createHttpAdapter`, forwarded by the entry point and refused there next to an adapter of one's own, as the other options are (ADR 0043, decision 2, for the type of the refusal). It is asked where the rules of section 5 would begin: the response is 401, the operation is not anonymous and `onUnauthorized` is set. Without it nothing changes.
- **`false` keeps the request out of everything the requests share.** It starts no call, does not wait for the one that runs, does not take the outcome of the last one, and changes nothing for the others. Its 401 goes on to `onResponse` and the caller at once, unmarked. The decision comes before the call is shared, so the order in which the 401s arrive no longer matters; the table above gives 2 / 1 in both rows.
- **Synchronous.** An asynchronous predicate would have to say what happens to 401s and to calls that come and go while it runs. It can decide on the operation, the request as it was sent and the status and headers of the response, which is what the uses need; it cannot read a body. Its type refuses a promise, which would always count as true.
- **A throw fails that request only,** and its response is let go, as for a hook that throws. Nothing shared has begun at that moment.
- **Not asked for the answer to a repeated request:** a request is repeated at most once (section 5), so there is nothing to decide.
- **`repeated?: true` on `ResponseContext`,** present only where the response answers a request that was really sent a second time, in the form of `handled?: true` (ADR 0043, decision 1). `onResponse` sees it; `onUnauthorized` and `shouldRefresh` never do. An arm does not carry it: the reaction to a session that a renewal did not save is the application's, not the caller's.

**Consequences.**

- An operation that is left out and renews the session itself runs outside "one call at a time". The documentation asks for one function that both it and `onUnauthorized` call, and its example does so.
- Ending the session in `onResponse` (at a 401 with `repeated`) happens once per response, not once per call, so the reaction guards itself (ADR 0043, decision 3).
- **.NET is unchanged.** It has no counterpart to `onUnauthorized` (ADR 0018, addendum of #266, point 5): a 401 is an arm, and a `DelegatingHandler` that renews a token sees each request and decides on it alone.

**Rejected.**

- **One call per operation, or an outcome per operation:** the renewal is one for the whole session, and two at a time would spend a refresh token twice. That is what the shared call is for.
- **Another result of `onUnauthorized`** ("only for this one"): the hook would have to be called for every 401, and the requests that wait would not know for whom they wait.
- **A list of operations** instead of a function: a function covers it, and the token that was sent as well.
- **A mark in the backend's source,** such as an attribute: what an application does with a 401 is its own business, and two applications on one backend may differ.
