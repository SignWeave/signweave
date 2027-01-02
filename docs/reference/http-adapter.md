[Documentation](../README.md) › Reference

# The TypeScript HTTP adapter

For the `typescript`, `vue` and `react` adapters.

The TypeScript clients send every request through an `HttpAdapter` you pass in. SignWeave generates one, built on `fetch`, as `runtime/http-client.ts` (ADR 0034). One adapter serves every client of an application, the anonymous operations included: each request says which operation it belongs to, and the adapter tells a 401 that ends a session from the 401 of a wrong password. An adapter with a bearer token that is renewed after a 401:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#bearer -->
```ts
export function createAuthenticatedClients(baseUrl: string, store: SessionStore) {
    const adapter = createHttpAdapter({
        baseUrl,
        // Asked for every request, and again when a request is repeated.
        headers: () => (store.current ? { Authorization: `Bearer ${store.current.accessToken}` } : {}),
        // Called when a response of an operation that is not anonymous is 401. One call at a time,
        // however many requests failed.
        onUnauthorized: async ({ request }) => {
            const current = store.current;
            if (current === undefined) return false;
            // Renewed since this request was sent, by another tab or another call: send it once more.
            if (request.headers?.["Authorization"] !== `Bearer ${current.accessToken}`) return true;
            // session.refresh is anonymous, so its own 401 does not call this function again.
            const renewed = await session.refresh({ refreshToken: current.refreshToken });
            // Signed out, or in again, meanwhile: the answer is about a session that is gone.
            if (store.current?.accessToken !== current.accessToken) return store.current !== undefined;
            if (renewed.unexpected || renewed.status !== 200) return false;    // the session is over: the caller gets the 401
            store.current = renewed.body;
            return true;                                                        // the request is sent once more
        },
    });
    const session = createSessionClient(adapter);

    // sessionChanged: called where a user signs in and where one signs out.
    return { notes: createNotesClient(adapter), session, sessionChanged: () => adapter.sessionChanged() };
}
```

| Option | What it does |
|---|---|
| `baseUrl` | Stands in front of every path: `https://api.example.com`, `/backend`, or `""` for the page's own origin. A trailing `/` is ignored. A base URL with a query or a fragment is refused with a `TypeError` when the adapter is created. |
| `headers` | A function that returns the headers for a request, or a promise of them. It is called for **every** request, and again for a repeated one, so it reads the token that is current. A header whose value is `undefined` is not sent, so `token ? { Authorization: … } : {}` and `{ Authorization: token && … }` both work. A header the client sets itself (`Content-Type` of a JSON body, the header of a `[FromHeader]` parameter) wins over one of the same name, whatever the case of the two names. It gets [the request it is called for](#the-request-headers-gets) as its argument; a function without the parameter works as well. |
| `credentials` | Passed to `fetch`: `"include"` sends cookies to another origin. |
| `fetch` | The function that sends this adapter's requests in place of the global `fetch`, for example in a test ([A `fetch` of your own](#a-fetch-of-your-own)). Without it, the global `fetch` is looked up at each request. |
| `onUnauthorized` | Called when a response is 401, except for an [anonymous operation](#anonymous-operations). It gets [the context of the 401](#the-context-of-a-401). Resolve to `true` to send the request once more, to `false` to hand the 401 to the caller, to `handled` to hand it on [marked as handled](#handled-responses). A function without parameters works as well. |
| `shouldRefresh` | Whether a 401 takes part in `onUnauthorized`. Asked for each 401, before its request shares a call with others; `false` hands that 401 on at once ([Which 401s take part](#which-401s-take-part)). Without it, every 401 that `onUnauthorized` is there for takes part. |
| `sessionKey` | Which session the page is in: a function that returns a string or a number, or `null` or `undefined` while nobody is signed in. A request is repeated only while it returns what it returned when the request was sent ([Requests of another session](#requests-of-another-session)). It takes the place of calling `sessionChanged()`, and its value is not sent. |
| `onResponse` | Called for every response, after `onUnauthorized` and its repetition ([Every response](#every-response)). Resolve to `handled` to hand it on [marked as handled](#handled-responses), to nothing to hand it on as it is. |

The adapter it returns has `sessionChanged()`. Call it where a user signs in and where one signs out, unless you give it a `sessionKey` ([Requests of another session](#requests-of-another-session)).

## The request `headers` gets

`headers` is called with an `HttpRequest` of `runtime/http-adapter.ts`: the request as the client built it, before the headers of `headers` are added. A header that goes with some requests only, such as one against CSRF on the writing methods, decides on it ([Cookie session with a CSRF header](../guides/authentication.md#cookie-session-with-a-csrf-header)):

| Member | What it is |
|---|---|
| `operation` | The operation the request belongs to, an [`HttpOperation`](#the-context-of-a-401): `controller`, `action`, `anonymous`. |
| `method` | Upper-case, as the generated clients write it: `"GET"`, `"HEAD"`, `"OPTIONS"`, `"POST"`, `"PUT"`, `"PATCH"`, `"DELETE"`. |
| `path`, `query` | The path behind `baseUrl` and the query, as the client builds them. |
| `headers` | The headers the client sets itself (`Content-Type` of a JSON body, the header of a `[FromHeader]` parameter). `undefined` for an operation that has neither and for a request whose optional body is left out, and an empty object where the operation has header parameters, none has a value and there is no JSON body. |
| `body`, `signal` | The JSON string or the `FormData` of a form upload, and the request's `AbortSignal`. |

It is a copy, with headers and a query of its own, the query's collections included: changing them changes nothing that is sent. The body is not copied: it is the one that is sent, a `FormData` too, and is there to be read; a value appended to it would be sent, and appended again for a repetition. The function is called again with the request for the repetition after `onUnauthorized` resolved to `true`. A download and a form upload go through the same call. A hub connection does not use the adapter, nor `headers` ([The hubs under the rule](../guides/authentication.md#the-hubs-under-the-rule)).

Code that calls the option itself, such as a wrapper that adds a header to the options it is given, passes the request on: `headers: async (request) => ({ ...(await options.headers?.(request)), "X-Tenant": tenant })`. Without it, the call does not compile (TS2554) since #357.

## The context of a 401

`onUnauthorized` gets one object, `{ request, response, operation }`, a `ResponseContext` of `runtime/http-client.ts`, which the entry point exports too:

| Member | What it is |
|---|---|
| `operation` | The operation the request belongs to, an `HttpOperation`: the same object as `request.operation`. |
| `request` | The request as it was sent: the client's `HttpRequest`, with the headers of `headers` merged in. `request.headers?.["Authorization"]` is the token that went out; compare it with the current one to notice that the token was replaced meanwhile, as the example above does. |
| `response` | The 401. Read its body from `response.clone()`: the response itself is the caller's when the call resolves to `false` or `handled`, and the client reads its body then, as the 401 arm. |

`onResponse` gets the same object, and there it can have one more member, `repeated` ([Every response](#every-response)).

**The operation** is an `HttpOperation` of `runtime/http-adapter.ts`, `{ readonly controller: string; readonly action: string; readonly anonymous: boolean }`. It names the request by the names of the generated client, so it can be compared with what the code calls:

- `controller` is the client's name under `rest` of [the entry point](typescript-client.md): the controller's client name with a lower-case first letter, as in `rest.notes` and `createNotesClient` (`orderLines` for an `OrderLinesController`, a `[ClientRename]` included).
- `action` is the method's name: `list` for `notes.list(…)`, the name of `[ClientRename]` where the action has one.
- `anonymous` is `true` for an operation that requires no authorization.
- The entry point exports the type `HttpOperation`. Every arm of a result has the operation as `operation`, and so has an `ApiError` ([`ApiError`](responses.md#ok-expectstatus-and-apierror)).

Each generated method passes the same object with every request: a frozen constant of the generated file, which an adapter reads and cannot change.

### Anonymous operations

An operation is anonymous when nothing requires authorization for it: no `[Authorize]` (or another authorization attribute) on the action, its controller or a base class, no `MapControllers().RequireAuthorization(…)`, no `AuthorizeFilter` among MVC's global filters and no fallback policy, or `[AllowAnonymous]` anywhere. It is exactly the operation that has no 401 arm derived from authorization ([401 and 403 from `[Authorize]`](responses.md#401-and-403-from-authorize)); a sign-in action that answers 401 itself is anonymous and has its own 401 arm.

- **Its 401 is the caller's.** The adapter does not call `onUnauthorized` for it: a wrong password reaches the code that signed in as the `{ status: 401 }` arm, and a renewal through the same client cannot call `onUnauthorized` from inside itself.
- **The token is sent along** when `headers` returns one. ASP.NET Core ignores a token on an `[AllowAnonymous]` action that is invalid or expired: authentication fails, nothing challenges, and the action answers.
- **The exception:** a `JwtBearerEvents.OnAuthenticationFailed` of the backend that writes a 401 itself answers every request with such a token, anonymous or not, since it runs before anyone knows that the action is anonymous. The action still runs and fails on the response that has started, and the server aborts it. Set a header there instead (`Token-Expired`), or answer in `OnChallenge`, which runs only where authorization is required.
- **App-wide authorization SignWeave cannot read** (warning `SW2009`: a fallback policy, a convention on the controllers or a global `AuthorizeFilter`) counts as authorization of unknown content: the operations it applies to are not anonymous, have a 401 and a 403 arm, and `onUnauthorized` is called for their 401, as the server answers them with one. `[AllowAnonymous]` still makes an operation anonymous. Set `responses.fallbackAuthorization` or `responses.controllerAuthorization` to say what it requires ([Configuration](configuration.md)). One case of `SW2009` assumes nothing: controllers mapped on a route group that cannot be followed, while no `RequireAuthorization(…)` on a route group is seen. An operation that nothing else requires authorization for stays anonymous there, and `onUnauthorized` is not called for its 401 ([Authorization without an attribute](responses.md#authorization-without-an-attribute)).

**After a 401:**

- **One call at a time,** within one [session](#requests-of-another-session). Requests that are answered with 401 while a call of `onUnauthorized` runs wait for that call; it is not started a second time. A token is renewed once, however many requests were on their way. The call gets the context of the request whose 401 started it.
- **What it decides, it decides for all of them.** The context names an `operation`, but a decision by it inside `onUnauthorized`, such as `({ operation }) => operation.action !== "logoutAll"`, applies to every request on its way: the function runs for the first 401 only, and the requests of other operations take its outcome. With `getMe` and `logoutAll` on their way, both are repeated when the 401 of `getMe` arrives first, and neither when that of `logoutAll` does. Decide per request in [`shouldRefresh`](#which-401s-take-part).
- **A call's outcome is that of every request that was sent before it finished,** also of one whose 401 arrives later. Only a request that was sent after the call finished can start a new one.
  - **`true`:** the request is sent once more, unless [another session](#requests-of-another-session) has begun. `headers` is asked again, so it has the new token.
  - **`false`:** the caller gets the 401 as it is, as the `{ status: 401 }` arm of the result. Three requests on their way when the session ends are one call, not three. Return it also where no session is known yet: with a cookie session, the 401 of a "who am I" operation that requires authorization reaches `onUnauthorized` too, and means "not signed in" ([Who is signed in](../guides/authentication.md#who-is-signed-in)).
  - **`handled`:** as `false`, and the 401 is [marked as handled](#handled-responses): the caller gets `{ status: 401, handled: true }`. Every request the outcome is shared with is marked, so the late 401s of a page that ended its session are silent too. `handled` is a constant of the entry point and of `runtime/http-adapter.ts`: the string `"handled"`, which works as well, except as the only result of an `async` function, where TypeScript reads it as a `string`.
  - **A throw:** the request fails with that error, and nothing is repeated. Return `false` for "the session is over", and throw only for what the caller should see as a failure.
- **Each request is repeated at most once.** If the answer is 401 again, the caller gets it, and `onUnauthorized` is not called for it.
- **A request that starts while a call runs is not held back.** It goes out with the headers of that moment, is answered with 401, and is repeated after the call: one round trip that a queue would have saved, and no request that hangs because a renewal does.
- **An abort ends the wait.** A request whose signal is aborted while `onUnauthorized` runs fails with the abort at once and is not repeated; the call goes on for the others.
- **Without `onUnauthorized`** a 401 is a response like any other.

### Which 401s take part

`shouldRefresh` keeps the 401 of some requests out of `onUnauthorized`, for an operation whose 401 the application deals with itself: `shouldRefresh: ({ operation }) => operation.action !== "logoutAll"`. It gets the same context as `onUnauthorized` and is asked for each 401 that `onUnauthorized` is there for, before the request shares a call with others:

- **`true`:** the request takes part, as it does without the option.
- **`false`:** the request starts no call, waits for none that runs, and takes the outcome of none that finished. It is sent once, and its 401 goes to `onResponse` and to the caller at once, not marked as handled. For the other requests it is as if that 401 had not arrived.
- **It is synchronous.** It decides on the operation, on the request with its headers, and on the status and the headers of the 401. The body can only be read asynchronously, so it is not for this function; a function that returns a promise does not compile.
- **It is not asked** for an [anonymous operation](#anonymous-operations), whose 401 never takes part, for the answer to a repeated request, or without `onUnauthorized`.
- **When it throws,** that request fails with the error. The others are not affected.
- **An operation that is left out and renews the session itself** is not covered by "one call at a time": its renewal and that of `onUnauthorized` could run at once, and a refresh token that can be used once would be spent twice. Let both call one function that hands out the renewal that is running for the same token. And compare the token that went out with the current one first, as `onUnauthorized` does: the 401 may arrive after the session was renewed, and the request then only has to be sent again. The guide has an example: [Which 401s renew the session](../guides/authentication.md#which-401s-renew-the-session).

### Requests of another session

A request that was sent before a sign-out can get its 401 after another user has signed in. Sent once more with the headers of that moment, it would act for the other user. The adapter keeps the two apart when it knows that the session is another one ([ADR 0034](../adr/0034-shipped-http-adapter-options-and-file-response.md), addendum on requests of another session). It learns that in one of two ways:

- **`sessionChanged()`** of the adapter, and of the client the entry point creates: from this call on, another session begins. Call it where a user signs in and where one signs out, not after a renewal, and not when the same user only confirms the password in a dialog of `onUnauthorized`. Another tab does not notice it.
- **`sessionKey`:** a function that says which session there is, by an id of the application's own. Two values are the same session if they are equal; `null` and `undefined` are one value, "nobody is signed in". The type refuses a promise and an object, which would be another one at every call. `sessionChanged()` counts next to it as well.

The guide shows both, and when to use which: [When the session changes](../guides/authentication.md#when-the-session-changes). Without either, everything the adapter sends is one session. The rules:

- **A request belongs to the session there is when it is started,** before `headers` is asked.
- **It is repeated in that session only.** The adapter looks when `onUnauthorized` has resolved to `true`, and once more when `headers` has given the headers of the repetition, which may have waited for a token. If the session is another one by then, the request is not sent again: `onResponse` gets the first 401, without `repeated`, and then the caller, with its body.
- **Its 401 starts no call of `onUnauthorized`** once the session is another one: there is nothing to renew for it.
- **Each session has its own calls.** A request does not wait for a call of another session and does not take its outcome. So a call for the new session can start while one for the session before still runs. Make sure that the late answer of that one does not replace the new session in your store, as the example at the top does. A cookie the browser replaces by itself: let the renewal finish before the sign-in is sent.
- **Within its session, the outcome of a call still counts** after the session has ended: `handled` marks the late 401s of its requests, and a throw fails them. So a hook that ends the session may call `sessionChanged()` itself and return `handled`. Where no call ran in its session, a late 401 is not marked.
- **Not affected:** an [anonymous operation](#anonymous-operations), any other status than 401, and the hubs.
- **A request that has not been sent yet** is sent, with what `headers` returns then, also when the session changes while `headers` waits. Abort what must not go out any more with its `signal`.
- **When `sessionKey` throws,** the request it is asked for fails with that error.

## Handled responses

A hook, or an adapter of yours, can mark a response as **handled**: something has dealt with it already (ended the session, gone to another page), so the caller need not show it. The mark changes nothing else: the caller still gets its arm, typed body included, and `ok()` and `expectStatus()` still throw an `ApiError` for an arm they do not take.

- **Where it comes from:** `onUnauthorized` or `onResponse` resolving to `handled`, or `markHandled(response)` of `runtime/http-adapter.ts` in an adapter of yours. `markHandled` returns the response it is given; it throws a `TypeError` for a response that cannot be extended (a frozen object). The mark is on that response object only: a `clone()` does not carry it.
- **What the caller sees:** the arm with `handled: true`, which every arm type has as an optional member (`if (result.handled) return;`). `isHandled(value)` of the entry point says it for an arm, for an `ApiError` whose arm has it, and for a marked `HttpResponse`; for anything else, a network error included, it is `false`.
- **With `ok()` and TanStack Query:** the thrown `ApiError` has `error.response.handled === true`. An error display skips it with `if (!isHandled(error)) …`, a TanStack `QueryCache.onError` as well ([Use TanStack Query](../guides/tanstack-query.md#handled-errors)).
- **Without a hook that marks,** no arm has the member, and every method returns what it returned before.
- **A marked arm has the headers of its response and its operation** too, as every arm does: `result.headers?.get(…)`, `result.operation?.action`.

A status that is not 2xx is not an error for the adapter. The generated client puts it into an arm of the result. The adapter fails a request only with what `fetch` throws (a network failure, an abort), with what one of your options throws (`headers`, `sessionKey`, `shouldRefresh`, `onUnauthorized`, `onResponse`), and with a `TypeError` for a [`baseUrl` that has a user name or a password](#the-url-of-an-operation).

## Every response

`onResponse` is for an answer the whole application reacts to the same way, whichever call gets it: a 409 whose problem has a code of the backend's own ("the context of this session has changed"), a 403 that sends the user elsewhere. It gets the same context as `onUnauthorized`, a `ResponseContext` (`{ request, response, operation }`):

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#on-response -->
```ts
export function createReloadingClient(baseUrl: string, store: SessionStore, reload: () => void): NotebookClient {
    let reloading = false;
    return createNotebookClient({
        baseUrl,
        accessTokenFactory: () => store.current?.accessToken,
        // Called for every REST response, after onUnauthorized. A 409 with this code says that the
        // context of the session has changed in another tab: load the page again, once.
        onResponse: async ({ response }) => {
            if (response.status !== 409) return;
            const problem = (await response.clone().text().then(JSON.parse).catch(() => undefined)) as { code?: unknown } | undefined;
            if (problem?.code !== "session-context-changed") return;     // another 409: the caller's
            if (!reloading) {
                reloading = true;
                reload();
            }
            return handled;                 // the caller gets its arm, with handled: true
        },
    });
}
```

- **It is called for every response the adapter hands to the client:** a 2xx, any error status, the 401 of an [anonymous operation](#anonymous-operations). After `onUnauthorized`: for a repeated request it gets the response of the repetition, with the headers that went out with it; a 401 that `onUnauthorized` marked arrives marked, and `isHandled(response)` says so.
- **`repeated` is `true`** in the context where the response answers a request that was sent once more, after `onUnauthorized` resolved to `true`; its status can be any. Otherwise the member is not there. It tells a 401 that is left after the request was sent once more from one that was handed on without that: because there is no `onUnauthorized`, because it resolved to `false` or `handled`, because `shouldRefresh` left the 401 out, because [another session](#requests-of-another-session) has begun, or because the operation is anonymous. `onUnauthorized` itself never sees it, since it is not called for the answer to a repeated request.
- **Once per response.** Its calls are not shared, as those of `onUnauthorized` are: a 409 is no session event that ends once. A reaction that must happen once (loading the page again) guards itself, as `reloading` does above. The same holds for ending the session here, for instance at a 401 with `repeated`: three requests that are refused after one renewal are three calls, so end the session only while there is one, and only where the token that was refused is still the current one: the user may have signed in again before the last of them arrives ([example](../guides/authentication.md#which-401s-renew-the-session)). `onUnauthorized` needs no such guard for the requests that share its call.
- **A request started from `onResponse` runs through `onResponse` as well,** as every request of the adapter does, also one started by a reaction of the hook. Its context has that request's own `operation`. A reaction that sends a request which can get the same answer starts itself again: a 403 that triggers a status check, which is answered with 403 itself, triggers another check, and so on while the 403s last. Skip the request of the reaction by its `operation`, or guard the reaction with a flag:

  <!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#on-response-nested -->
  ```ts
  export function createForbiddenClient(baseUrl: string, store: SessionStore, showForbidden: (status: ServiceStatus | undefined) => void): NotebookClient {
      const client: NotebookClient = createNotebookClient({
          baseUrl,
          accessTokenFactory: () => store.current?.accessToken,
          onResponse: async ({ response, operation }) => {
              if (response.status !== 403) return;
              // The status check below runs through this function too, and can be answered with 403
              // itself: that one is its caller's, or every check would start another.
              if (operation.controller === "status" && operation.action === "get") return;
              // A throw here (a network error) would fail the request that got the 403.
              const status = await client.rest.status.get().catch(() => undefined);
              showForbidden(status && !status.unexpected && status.status === 200 ? status.body : undefined);
              return handled;
          },
      });
      return client;
  }
  ```

  Awaited as here, the first response waits for the check, and the check's own 403 reaches the code that started it as its arm. An error the hook throws fails the request it was called for, so a check that fails with a network error would fail the first request too: the example catches it.
- **`handled`** marks the response: the caller gets its arm with `handled: true`, its typed body included, and `ok()` throws an `ApiError` for which `isHandled` is `true`. A marked 2xx is still a success: `ok()` gives its body. Anything else hands the response on as it is. An `async` function whose only result is `"handled"` writes it `"handled" as const`.
- **A throw fails the request** with that error, and the response is let go. An abort of the request's signal ends the wait with the abort's reason; the function itself runs on.
- **Read the body from `response.clone()`,** and only where the decision needs it. The response itself is the caller's. A clone of a download buffers the file, so decide on the status and the headers there; never read a `text/event-stream` to its end.
- **Not for the hubs:** SignalR's negotiation does not go through the adapter. A refused connection is the rejection of `start()`.
- **Next to an adapter of yours** it is refused, like `onUnauthorized`: such an adapter marks a response with `markHandled` itself.

## A `fetch` of your own

The shipped adapter calls the global `fetch`. The option `fetch` puts another function in its place, for the requests of one client only; `headers`, `credentials`, `onUnauthorized` and `onResponse` work as before. A test runs the client with its hooks against prepared answers that way:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/own-fetch.ts#fetch-test -->
```ts
/** For a test: the client with its hooks against prepared answers, without a server and without a global mock. */
export async function accountAfterRenewal() {
    const sent: string[] = [];
    let token = "expired";
    const client = createNotebookClient({
        baseUrl: "",
        accessTokenFactory: () => token,
        onUnauthorized: () => {
            token = "renewed";
            return true;
        },
        // Called for every REST request of this client, the repeated one too.
        fetch: async (url: string, init: RequestInit) => {
            const authorization = new Headers(init.headers).get("Authorization");
            sent.push(`${init.method} ${url} ${authorization}`);
            return authorization === "Bearer renewed" ? Response.json({ user: "ann" }) : new Response(null, { status: 401 });
        },
    });
    const account = await ok(client.rest.account.get());    // { user: "ann" }
    return { account, sent };                               // ["GET /account Bearer expired", "GET /account Bearer renewed"]
}
```

- **What the function gets:** the URL that would be requested, as a string, and the `init` the global `fetch` would get: `method` and `headers`, and `body`, `credentials` and `signal` where the request has them. Its type is `(url: string, init: RequestInit) => Promise<Response>`. That is what the adapter passes, and narrower than `typeof fetch`: a function that takes a string only fits, and so does the platform's own `fetch`.
- **When it is called:** for every request of the client, a request that is repeated after a 401, an upload and a download included. Another client is not affected.
- **What it throws** fails the request, as what `fetch` throws does. To make a call abortable, pass `init.signal` on or react to it: the adapter does not end a call of the function by itself.
- **It is called as a plain function,** without a `this`, so `fetch: window.fetch` works. A method that needs its object is wrapped: `fetch: (url, init) => http.fetch(url, init)`.
- **Without the option,** a global `fetch` that is replaced after the client was created (a mock, an instrumentation) is the one that is called.
- **Not for the hubs:** a hub connection sends its negotiation with SignalR's own HTTP client, which SignalR lets you replace with `httpClient` in the options of `withUrl`.
- **Next to an adapter of yours** it is refused, like the other options of the shipped adapter.

### A request that outlives the page

A browser may cancel the requests of a page that goes away. A request that has to arrive all the same, for instance one that releases a lock while an editor closes, needs `keepalive: true` in the `init` of `fetch`. Create a client of its own for such requests:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/own-fetch.ts#fetch-keepalive -->
```ts
/** A client of its own for what a page sends while it goes away: the browser finishes it without the page. */
export function createLeavingClient(baseUrl: string, store: SessionStore): NotebookClient {
    return createNotebookClient({
        baseUrl,
        // From memory: a token that has to be fetched first comes too late.
        accessTokenFactory: () => store.current?.accessToken,
        fetch: (url, init) => fetch(url, { ...init, keepalive: true }),
        // No onUnauthorized: a page that is gone renews nothing and repeats nothing.
    });
}

/** Deletes the note an editor left empty when its page goes away; page is window. */
export function discardOnLeave(leaving: NotebookClient, page: EventTarget, id: number): void {
    page.addEventListener("pagehide", () => {
        leaving.rest.notes.delete(id).catch(() => undefined);   // nobody is left to look at the answer
    });
}
```

- **What the request needs has to be there already.** `headers` and `accessTokenFactory` are asked for this request as for every other. While the page unloads they may be `async`, but they must not wait for the network: the answer comes too late, and the request is never sent.
- **It is not repeated.** When a 401 arrives, the page that would renew the session and send the request again is gone. That is why this client has no `onUnauthorized`. Its caller does not see the answer either.
- **The body is small:** a browser refuses the request when the bodies of all requests with `keepalive` that are on their way have more than 64 KiB together. `fetch` then rejects with a `TypeError`.

## Aborting a request

Every generated REST method takes `options` as its last parameter:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#abort -->
```ts
export async function listWithTimeout(notes: NotesClient, milliseconds: number) {
    // The options of the call are the last parameter of every method.
    return notes.list({}, { signal: AbortSignal.timeout(milliseconds) });
}
```

`RequestOptions` has `signal` today. It is an object so that a later option needs no new parameter. A route value or a query object that is itself called `options` keeps its name and its place; the generated one is then called `__options`. A query or header value of that name is a member of the method's [params object](typescript-client.md#the-parameters-of-a-method) and needs no other name. The Vue composables and React hooks hand out the client itself, so its methods take the same options.

## One client for the application

A 401 of an operation that requires authorization means that the session has ended; a 401 of the sign-in means a wrong password. The adapter tells them apart, so the client that signs in is the one that sends the token:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#one-client -->
```ts
export function createNotebookClients(baseUrl: string, store: SessionStore, sessionEnded: (operation: HttpOperation) => void) {
    const adapter = createHttpAdapter({
        baseUrl,
        headers: () => (store.current ? { Authorization: `Bearer ${store.current.accessToken}` } : {}),
        // Not called for an anonymous operation: a wrong password is the 401 arm of session.open.
        // Here a 401 means that the session has ended.
        onUnauthorized: ({ request, operation }) => {
            // Signed in again since this request was sent: its 401 is not about the session there is now.
            if (store.current && request.headers?.["Authorization"] !== `Bearer ${store.current.accessToken}`) return false;
            store.current = undefined;
            sessionEnded(operation);        // e.g. "notes.list": go to the sign-in page
            return handled;                 // the caller gets the 401 arm, with handled: true
        },
    });

    // One adapter for every client, the anonymous ones included.
    return { session: createSessionClient(adapter), notes: createNotesClient(adapter) };
}
```

- **`session.open` with a wrong password** returns `{ status: 401 }` to the code that signed in, and `onUnauthorized` is not called.
- **`notes.list` after the session ended** calls `onUnauthorized`, which signs out here, and returns the 401 arm to its caller.
- **A renewal** goes through the same client as well, as in the example at the top: `session.refresh` is anonymous, so its 401 is its own.
- **A token that another tab renewed:** with a store that the tabs share (`localStorage`), the token of a request that was answered with 401 may already be replaced. The example at the top then returns `true` without renewing again: the request goes out once more with the current token, and a refresh token that can be used once is not spent twice. The token can also be that of another user who has signed in in that tab. Where that can happen, give the adapter a `sessionKey` from the same store, or the request goes out once more as that user ([Requests of another session](#requests-of-another-session)).

## Writing your own adapter

For another HTTP library, or for what the shipped adapter does not do (retries, logging, a request timeout), implement the interface from `runtime/http-adapter.ts`. `rest-client.ts` does not import `runtime/http-client.ts`. The entry point `client.ts` does, and creates the shipped adapter unless you give it an `adapter` of yours. Where only the call of `fetch` has to be another one, the option [`fetch`](#a-fetch-of-your-own) of the shipped adapter is enough.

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
- **The client reads each body at most once,** with `text()` for JSON and text, and through `blob()` or `body` for a file. A declared `string` body, or a text body of an operation that declares no type for it, is read through `blob()` where its content type names another charset than UTF-8 ([A `string` response](responses.md#a-string-response)), so an adapter needs a working `blob()` even without a file operation.
- **`clone()`** returns a copy whose body can be read without consuming the response's own (see [Reading a response in a wrapper](#reading-a-response-in-a-wrapper)). A `Response` of `fetch` has it; an adapter of your own returns a second response over the same bytes, as above, or over a copy of a body that can be read once.
- **`body`** is the response as a stream. An adapter that has none leaves it out; a file's `stream()` is then the stream of its `Blob`. The client also cancels it where it reads no body: a success arm declared without one, a body with a content type other than JSON on an error arm declared without a body or with a JSON body, an event stream. That lets go of the connection at once instead of when the response is garbage-collected; without `body` there is nothing to cancel, and nothing else changes.
- **An error arm declared without a body** is read with `text()` where the content type is JSON or missing, for [the problem of the error](responses.md#the-problem-of-an-error) alone, and the call waits for the end of that body. A `text()` that rejects there does not fail the call: the arm arrives without a problem.
- **`headers.get("Content-Type")`** decides whether an error body is parsed (ADR 0027) and whether it is a problem ([The problem of an error](responses.md#the-problem-of-an-error)), so it has to report the response's real content type, or `null`. With `null` for an event stream, a call that gets an error waits for a body that does not end.
- **`headers` is handed on to the caller:** the client puts the response's `headers` object, as it is, into every arm it returns, and an `ApiError` reads it from there ([The arms have names](responses.md#the-arms-have-names)). So `get(name)` answers for every header the caller may ask for, by name in any case, and `null` for one the response does not have; the adapter's contract asks for nothing more than it did. A response whose `headers` is missing at run time (plain JavaScript, a cast) gets arms whose `headers` is `undefined`; a call whose body the client reads by its content type fails there already, as before.
- **`query`** values that are `undefined` are left out, and an array is one pair per value.
- **`headers`** are the headers the client sets itself: `Content-Type` for a JSON body, and one header per [header parameter](routes-and-url-values.md#header-parameters-fromheader) that has a value. Pass them on as they are, and let them win over headers of the same name that the adapter adds. The client has checked each value before it calls the adapter.
- **A `FormData` request body** must be passed on without a `Content-Type` header; the platform adds one with the multipart boundary.
- **`signal`** is the caller's `options.signal`. An adapter that ignores it still works; its requests just cannot be aborted.
- **`operation`** says which operation the request belongs to ([The context of a 401](#the-context-of-a-401)). An adapter may decide on it, for example send a token only where it is needed:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/own-adapter.ts#operation-wrapper -->
```ts
/**
 * Wraps an adapter: adds the bearer token to the requests of operations that are not anonymous.
 * Signing in and renewing the session go out without it.
 */
export function sendingTheToken(inner: HttpAdapter, token: () => string | undefined): HttpAdapter {
    return {
        request(req) {
            const value = token();
            if (req.operation.anonymous || value === undefined) return inner.request(req);
            return inner.request({ ...req, headers: { ...req.headers, Authorization: `Bearer ${value}` } });
        },
    };
}
```

  A request that a test of an adapter builds by hand has an `operation` too: `{ controller: "notes", action: "list", anonymous: false }`.

- **A response your adapter has dealt with itself** (it has shown a message, or gone to another page) is marked with `markHandled(response)` before it is returned; the caller gets its arm with `handled: true` ([Handled responses](#handled-responses)).

- **`sessionChanged`** is an optional member. An adapter that repeats requests itself implements it, so that it does not repeat [a request of another session](#requests-of-another-session). `sessionChanged()` of the entry point's client calls it, and throws a `TypeError` where the adapter has none, since a call without effect would look like a protection that is not there. An adapter that repeats nothing can have an empty one: `sessionChanged() {}`.

To add to the shipped adapter instead of replacing it, wrap it: an `HttpAdapter` that calls `inner.request(…)` is one too. Pass on `inner.url` as well (see below), or the wrapped adapter's URLs lose their base URL, and `inner.sessionChanged`: `sessionChanged: () => inner.sessionChanged()`, where `inner` is what `createHttpAdapter` returned. Around an adapter that has none, leave it out, so that the call on the client still says so.

## The URL of an operation

Every operation of a generated client has [`url`](typescript-client.md#the-url-of-an-operation), which gives the URL a call would request without sending anything. The client builds the path and the query; the adapter decides what stands in front of them, through an optional member:

<!-- illustration: the optional members of HttpAdapter in runtime/http-adapter.ts -->
```ts
export interface HttpAdapter {
    request(input: HttpRequest): Promise<HttpResponse>;
    url?(path: string, query?: HttpRequest["query"]): string;
    sessionChanged?(): void;
}
```

- **The shipped adapter** has it: `baseUrl`, the path and the query, exactly the URL it hands to `fetch`. A `baseUrl` with a user name or a password, absolute (`https://user:secret@host`) or protocol-relative (`//user@host`), is refused with a `TypeError`, by `url` and by a call alike: `fetch` refuses such a URL, and a URL that is handed out must not carry credentials.
- **An adapter without it** still compiles and works. `url` then gives the path and the query alone (`/orders/7?full=true`), which is right for an adapter whose requests go to the page's own origin.
- **An adapter of your own** that sends to another base implements it, so that `url` matches what it sends. It gets the path as the client built it (encoded, with a leading `/`) and the query as `request` gets it: a collection as an array, an `undefined` value to leave out. `queryString(query)` from `runtime/http-adapter.ts` writes the query as the shipped adapter does. It is the only public helper for URLs; how the client builds an operation's URL stays inside `rest-client.ts`.
- **The entry point** passes `url` on, also for an adapter of yours behind `accessTokenFactory`. The token is never part of a URL.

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

## The shipped adapter as `adapter`

The `adapter` of the entry point can be one that `createHttpAdapter` made. Do not give the entry point an `accessTokenFactory` next to an adapter that renews the token itself. The entry point puts the token into the request before the adapter gets it, and [a header of the request wins](#the-typescript-http-adapter) over one of the adapter's `headers`. When `onUnauthorized` of the adapter renews the token and resolves to `true`, the request is therefore sent again with the **old** token, and the caller gets the second 401. The request also counts for the [session](#requests-of-another-session) there is once `accessTokenFactory` has answered, not for the one in which the call was made. Do one of these instead:

- **Give the options to the entry point itself,** without `adapter`: `baseUrl`, `accessTokenFactory`, `onUnauthorized` and the others, `fetch` included. The token is then asked for again when the request is repeated.
- **Leave `accessTokenFactory` out** and let the adapter send the token, in its `headers`, which it asks again for the repetition. A hub then gets its token through its own options: `configure: (builder) => builder.withUrl(url, { accessTokenFactory })`, with the hub's whole URL. Give the entry point `baseUrl` as well, or the hub its `url` (`hubs.<hub>.url`): without either, the hub's `start()` rejects, whatever `configure` sets.
