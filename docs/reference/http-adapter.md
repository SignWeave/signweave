[Documentation](../README.md) › Reference

# The TypeScript HTTP adapter

For the `typescript`, `vue` and `react` adapters.

The TypeScript clients send every request through an `HttpAdapter` you pass in. SignWeave generates one, built on `fetch`, as `runtime/http-client.ts` (ADR 0034). An adapter with a bearer token that is renewed after a 401:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#bearer -->
```ts
export function createAuthenticatedClients(baseUrl: string, current: Session) {
    const anonymous = createHttpAdapter({ baseUrl });
    const session = createSessionClient(anonymous);

    const authenticated = createHttpAdapter({
        baseUrl,
        // Asked for every request, and again when a request is repeated.
        headers: () => ({ Authorization: `Bearer ${current.accessToken}` }),
        // Called when a response is 401. One call at a time, however many requests failed.
        onUnauthorized: async () => {
            const renewed = await session.refresh({ refreshToken: current.refreshToken });
            if (renewed.unexpected || renewed.status !== 200) return false;    // the session is over: the caller gets the 401
            current = renewed.body;
            return true;                                                        // the request is sent once more
        },
    });

    return { notes: createNotesClient(authenticated), session };
}
```

| Option | What it does |
|---|---|
| `baseUrl` | Stands in front of every path: `https://api.example.com`, `/backend`, or `""` for the page's own origin. A trailing `/` is ignored. A base URL with a query or a fragment is refused with a `TypeError` when the adapter is created. |
| `headers` | A function that returns the headers for a request, or a promise of them. It is called for **every** request, and again for a repeated one, so it reads the token that is current. A header whose value is `undefined` is not sent, so `token ? { Authorization: … } : {}` and `{ Authorization: token && … }` both work. A header the client sets itself (`Content-Type` of a JSON body, the header of a `[FromHeader]` parameter) wins over one of the same name, whatever the case of the two names. |
| `credentials` | Passed to `fetch`: `"include"` sends cookies to another origin. |
| `onUnauthorized` | Called when a response is 401. Resolve to `true` to send the request once more, to `false` to hand the 401 to the caller. |

**After a 401:**

- **One call at a time.** Requests that are answered with 401 while a call of `onUnauthorized` runs wait for that call; it is not started a second time. A token is renewed once, however many requests were on their way.
- **A call's outcome is that of every request that was sent before it finished,** also of one whose 401 arrives later. Only a request that was sent after the call finished can start a new one.
  - **`true`:** the request is sent once more. `headers` is asked again, so it has the new token.
  - **`false`:** the caller gets the 401 as it is: as the `{ status: 401 }` arm of a result, or as an `ApiError`. Three requests on their way when the session ends are one call, not three.
  - **A throw:** the request fails with that error, and nothing is repeated. Return `false` for "the session is over", and throw only for what the caller should see as a failure.
- **Each request is repeated at most once.** If the answer is 401 again, the caller gets it, and `onUnauthorized` is not called for it.
- **A request that starts while a call runs is not held back.** It goes out with the headers of that moment, is answered with 401, and is repeated after the call: one round trip that a queue would have saved, and no request that hangs because a renewal does.
- **An abort ends the wait.** A request whose signal is aborted while `onUnauthorized` runs fails with the abort at once and is not repeated; the call goes on for the others.
- **Without `onUnauthorized`** a 401 is a response like any other.

A status that is not 2xx is not an error for the adapter: the generated client decides what it is. The adapter throws only what `fetch` throws, a network failure or an abort.

## Aborting a request

Every generated REST method takes `options` as its last parameter:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#abort -->
```ts
export async function listWithTimeout(notes: NotesClient, milliseconds: number) {
    // The options of the call are the last parameter of every method.
    return notes.list({}, { signal: AbortSignal.timeout(milliseconds) });
}
```

`RequestOptions` has `signal` today. It is an object so that a later option needs no new parameter. An action parameter that is itself called `options` keeps its name and its place; the generated one is then called `__options`. The Vue composables and React hooks hand out the client itself, so its methods take the same options.

## A token for some clients only

A client is created per controller and takes the adapter it sends with. An API with anonymous and authenticated endpoints therefore needs no switch inside one adapter: create two, and give each client the one that fits. The example at the top of this page does: `session` gets the adapter without a token, `notes` the one with it.

The client that renews the token uses the anonymous adapter. On the authenticated one, a 401 from the refresh endpoint would call `onUnauthorized` from inside itself and wait for its own result.

Which operations need a token is in the generated types: an operation behind `[Authorize]` has a `{ status: 401 }` arm, an anonymous one has none (see [401 and 403 from `[Authorize]`](responses.md#401-and-403-from-authorize)). A controller that mixes both takes the authenticated adapter; a token on an anonymous call does no harm.

## Writing your own adapter

For another HTTP library, or for what the shipped adapter does not do (retries, logging, a request timeout), implement the interface from `runtime/http-adapter.ts`. Nothing imports `runtime/http-client.ts` unless you do.

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/own-adapter.ts#own-adapter -->
```ts
import type { HttpAdapter, HttpResponse } from "./generated/runtime/http-adapter";

/** What the HTTP library of this example offers; yours will differ. */
export interface HttpLibrary {
    send(request: {
        method: string;
        url: string;
        params?: Record<string, string | readonly string[] | undefined>;
        headers?: Record<string, string>;
        data?: string | FormData;
        signal?: AbortSignal;
    }): Promise<{ status: number; headers: Record<string, string>; data: Blob }>;
}

export function createLibraryAdapter(http: HttpLibrary): HttpAdapter {
    return {
        async request(req) {
            const answer = await http.send({
                method: req.method,
                url: req.path,
                ...(req.query && { params: req.query }),               // a collection is repeated keys: ?tag=a&tag=b
                ...(req.headers && { headers: req.headers }),
                ...(req.body !== undefined && { data: req.body }),     // a FormData goes out without a Content-Type of yours
                ...(req.signal && { signal: req.signal }),
            });
            const blob = answer.data;
            const response = (): HttpResponse => ({
                status: answer.status,                                 // a 404 is a response, not an exception
                headers: { get: (name) => answer.headers[name.toLowerCase()] ?? null },
                text: () => blob.text(),
                blob: async () => blob,
                clone: response,                                       // a Blob can be read again, so a copy shares it
            });
            return response();
        },
    };
}
```

- **The response** is a structural subset of the fetch API's `Response`: `status`, `headers.get()`, `text()`, `blob()`, `clone()`, and optionally `body`. An adapter built on `fetch` returns the response as it is.
- **The client reads each body exactly once,** with `text()` for JSON, and through `blob()` or `body` for a file.
- **`clone()`** returns a copy whose body can be read without consuming the response's own (see [Reading a response in a wrapper](#reading-a-response-in-a-wrapper)). A `Response` of `fetch` has it; an adapter of your own returns a second response over the same bytes, as above, or over a copy of a body that can be read once.
- **`body`** is the response as a stream. An adapter that has none leaves it out; a file's `stream()` is then the stream of its `Blob`.
- **`headers.get("Content-Type")`** decides whether an error body is parsed (ADR 0027), so it has to report the response's real content type, or `null`.
- **`query`** values that are `undefined` are left out, and an array is one pair per value.
- **`headers`** are the headers the client sets itself: `Content-Type` for a JSON body, and one header per [header parameter](routes-and-url-values.md#header-parameters-fromheader) that has a value. Pass them on as they are, and let them win over headers of the same name that the adapter adds. The client has checked each value before it calls the adapter.
- **A `FormData` request body** must be passed on without a `Content-Type` header; the platform adds one with the multipart boundary.
- **`signal`** is the caller's `options.signal`. An adapter that ignores it still works; its requests just cannot be aborted.

To add to the shipped adapter instead of replacing it, wrap it: an `HttpAdapter` that calls `inner.request(…)` is one too.

## Reading a response in a wrapper

A wrapper that looks at a response's body, for instance to react to a code in a 403, reads a clone and hands the response itself on. The generated client then reads the body as it would without the wrapper:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/own-adapter.ts#clone-wrapper -->
```ts
/**
 * Wraps an adapter: reports the `code` of a 403's JSON body, and hands the response on with its
 * body unread, so the client still reads it as the 403 arm or the catch-all arm.
 */
export function reportingRefusals(inner: HttpAdapter, report: (code: string) => void): HttpAdapter {
    return {
        async request(req) {
            const response = await inner.request(req);
            if (response.status === 403) {
                try {
                    const body = JSON.parse(await response.clone().text()) as { code?: unknown };   // a copy: the original stays unread
                    if (typeof body.code === "string") report(body.code);
                } catch {
                    // Not JSON: nothing to report.
                }
            }
            return response;
        },
    };
}
```

- **Read the clone, return the original.** Reading the response itself would leave the client a body that is used up: `text()` of a `fetch` `Response` throws then.
- **Clone before anything reads the body.** A `fetch` `Response` whose body was read refuses `clone()` with a `TypeError`.
- **Clone only where you read.** A `fetch` response and its clone share one stream, and what one of them has read and the other not yet is buffered; a wrapper that clones a file download it never reads keeps that file in memory.

**One adapter for every client:** the entry point `create<Backend>Client` creates the shipped adapter once from its options (or takes yours as `adapter`) and adds the token of `accessTokenFactory` to each request ([The TypeScript entry point](typescript-client.md)).
