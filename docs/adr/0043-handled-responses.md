# ADR 0043: Answers at the entry point: handled responses and `onResponse`

Date: 2026-12-09
Status: Accepted

Amends ADR 0034, section 5 (what `onUnauthorized` returns), ADR 0037, addendum (the overload for an adapter of one's own), ADR 0040 (the arms and the helpers of the runtime) and ADR 0041 (the guidance for TanStack Query). Applies to the `typescript`, `vue` and `react` targets; the .NET target and the hubs are unchanged.

## Context

A 401 of a signed-in page ends the session: `onUnauthorized` signs out and navigates, once for the 401s that arrive together (#362). The caller still gets the `{ status: 401 }` arm, `ok()` throws an `ApiError`, and TanStack Query shows the error, so each project kept a session state of its own and checked it in its error display, also for the late 401s of the same page. `onUnauthorized` could only resolve to `true` (send again) or `false` (hand the 401 on).

Applications have other central reactions too (#369): a 409 whose problem has a fixed `code` means "the context of this session has changed", and the page should load again without an error message; a 403 asks for the same check. The entry point refuses `headers`, `credentials` and `onUnauthorized` next to an adapter of one's own, so the only way was an adapter that wraps `createHttpAdapter` and inspects the responses.

## Decision

### 1. One mark: handled

A hook, or an adapter of one's own, marks the `HttpResponse` as **handled**; the generated method copies the mark into the arm as `handled: true`. Nothing else changes: the caller gets its arm, its typed body included; `ok()` and `expectStatus()` throw an `ApiError` for an arm they do not take, as before; TanStack Query sees that error. The caller, an error display, a `retry` and a `QueryCache.onError` ask `isHandled(x)` and stay silent.

`runtime/http-adapter.ts`:

```ts
export type ApiResponse<S extends number, B> = { status: S; body: B; unexpected?: false; handled?: true };
// handled?: true on every arm type, UnexpectedResponse and DeclaredResponse included.

export function markHandled<T extends HttpResponse>(response: T): T;
export function isHandled(value: unknown): boolean;
export function handledArm<R extends AnyApiResponse>(response: HttpResponse, arm: R): R;
```

- **The mark** is a property that is not enumerable, under `Symbol.for("SignWeave.handled")`, as the brand of `ApiError` is: no state in a module (ADR 0037, decision 10), the same in two copies of the runtime, invisible to JSON. A clone does not carry it: the clone is the hook's, the original is the client's. `markHandled` throws a `TypeError` for a response that cannot be extended (a frozen one): a `fetch` `Response` and an object literal can be; a frozen response is a mistake of an adapter, to be seen, not hidden.
- **`isHandled`** is `true` for a marked `HttpResponse`, an arm with `handled: true` and an `ApiError` whose arm has it; for anything else, a network error included, `false`. The entry points export it (`client.ts`, `use<Root>Client.ts`), with `handled` (decision 2) and the type `ResponseContext`, so that a hook written on its own imports nothing from the runtime. `markHandled` stays in the runtime, for authors of adapters, who import from it anyway. `HandledOr` is not exported: a hook's own return annotation can say `Promise<typeof handled | undefined>`.
- **`ApiError` gets no member:** `error.response.handled` and `isHandled(error)` say it.
- **The generated method** returns every arm through one exit. The switch that reads the arm moved into a function per operation next to `target$…`, `read$<controller>$<method>(response)`, and the method ends with `return handledArm$(response, await read$…(response));`. `handledArm` returns the arm itself where the response has no mark, so a client without a hook returns exactly what it returned.
- **No name of a backend changes.** `rest-client.ts` imports `handledArm` and the type `HttpResponse` under aliases no C# name can have (`handledArm$`, `HttpResponse$`), as `queries.ts` does with `ok$`: a parameter named `handledArm` keeps its name, and with it the member of its `Variables` type and its query key; a schema type named `HttpResponse` is imported under its own name. The `read$…` functions have a `$` as well. A test compares these names with what the generator wrote before.

### 2. `onUnauthorized` may resolve to `"handled"`, written `handled`

As `false` (no repetition), and the 401 is marked. The outcome is shared as before: every 401 of a request that was sent before the call finished is marked, the late 401s of a page that ended its session included. `"handled"` is tested before the test for `true`, which the string would pass. The context of the call gets a name, `ResponseContext` of `runtime/http-client.ts` (`{ request, response, operation }`), the same shape as before. (Note: `onResponse` also gets `repeated` in it since #401, ADR 0034, addendum of 2026-12-31.)

The value is the string `"handled"`. The runtime and the entry points export a constant of that type, `export const handled = "handled" as const;`, and the documentation, the samples and the examples write `return handled;`: it works in every form of a hook, sync and async, as its only result and as one of several, through `createHttpAdapter` and through both overloads of the entry point. The string works as well, except in one form (the second limit below). Two limits of TypeScript come with a string result:

- **The overload of the entry point for an adapter of one's own** (#360) refused `onUnauthorized` with `never`. TypeScript fixes the return type of a hook without parameters, `() => "handled"`, in the first overload it tries; with no function type to read there it widens `"handled"` to `string`, and the second overload refuses it. The overload refuses the option with the option's own function type, intersected with a member no function has, `SetByYourAdapter` of `client.ts` (`{ readonly "set by an adapter of yours": never }`): the return type stays `"handled"`, and a hook next to an adapter is still refused, with a message that names `SetByYourAdapter`.
- **An `async` function whose only result is `"handled"`** is read as `Promise<string>` against `boolean | "handled" | Promise<boolean | "handled">`: TypeScript keeps a literal of an async function only where the contextual return type is a promise, not a union with one. The constant `handled` has the declared type `"handled"`, which TypeScript does not widen, so `async () => handled` compiles. Other return types of the hook were tried (`Promise<…>` alone, which refuses the synchronous `() => false` that works today, a `PromiseLike`, a named alias, the union in another order): each fails the same way.

### 3. `onResponse`: one hook for every response (#369)

A new option of `createHttpAdapter`, forwarded by the entry point:

```ts
export type HandledOr<Nothing> = Nothing | "handled";
onResponse?: (context: ResponseContext) => HandledOr<void> | Promise<HandledOr<void>>;
```

That is `void | "handled" | Promise<void | "handled">`. `void` is a type argument because the strict preset of typescript-eslint (`no-invalid-void-type`) refuses it in a union and allows it there; `undefined` in its place would refuse a hook typed `(context) => void` and a function that returns `"handled"` on one path only under `noImplicitReturns`.

- **Called for every response the adapter hands to the client,** after `onUnauthorized` and its repetition, with the response the caller would get and the headers that went out with it: a 2xx, any error status, the 401 of an anonymous operation. A 401 `onUnauthorized` marked arrives marked.
- **`handled` marks the response** (decision 1, written `return handled;` as for `onUnauthorized`); any other result hands it on as it is. A throw fails the request with that error and lets the body go; an abort of the request's signal ends the wait with its reason, as for `onUnauthorized`.
- **Once per response, not shared.** A 409 or a 403 is not one event of the session as an ended session is; a reaction that must happen once guards itself, and the guide shows how.
- **Refused next to an adapter of one's own,** like the other options of the shipped adapter: the entry point throws the same `TypeError`, and the overload of #360 refuses it at compile time, with `HttpAdapterOptions["onResponse"] & SetByYourAdapter` as `onUnauthorized` (decision 2). Such an adapter calls `markHandled` itself.
- **No repetition and no replacement response.** The result type can widen later (`"again"`), which is additive for hooks.

### 4. Hubs and .NET

Not changed. SignalR's negotiation does not go through the adapter; a refusal is the rejection of `start()`, `error` and `refusedStatus(error)`. The .NET client has `DelegatingHandler`, which sees every response, and its results are records without such a member.

## Consequences

- No change for a client that sets no hook: the arms have one more optional member, and the output behaves as before at run time (one more call of `handledArm` per method, which returns the arm itself).
- Every `rest-client.ts` changes shape: one `read$…` function per operation, the imports `handledArm as handledArm$` and `type HttpResponse as HttpResponse$`. No name of a backend changes (decision 1).
- **Breaking at compile time, rarely:** code that calls `onUnauthorized` itself and uses its result as a `boolean` (`const again: boolean = await options.onUnauthorized!(context)`) gets TS2322; a type assertion of an arm's exact shape (`Equal<Arm, { status: 200; body: X; unexpected?: false }>`) fails.

## Rejected

- **A promise that never settles for a handled response:** `await` hangs, `isPending` stays true, and the pending calls leak.
- **A rejection with a special error for a direct caller:** call sites that worked would start to throw as soon as an application sets the hook.
- **A replacement response:** it needs a synthetic `HttpResponse`, and the caller would get an arm that never arrived.
- **A member `handled` on `ApiError`:** `isHandled(error)` and `error.response.handled` say it; one surface fewer.
- **Retries skipped for a handled error in the generated options:** a `retry` there would override the application's defaults; the guide's recipe skips them.
