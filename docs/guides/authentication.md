[Documentation](../README.md) › Guides

# Sign in and send a bearer token

SignWeave does not sign anyone in: where a token comes from is your backend's business. The generated clients do three things with it. They send the token you give them, they tell you in the types which operations need one, and the TypeScript adapter can renew it when a request is answered with 401. One client does all of it, signing in included.

The backend of the examples has two anonymous operations that hand out a session:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#session-controller -->
```csharp
[ApiController, Route("session")]
public sealed class SessionController(TokenStore tokens) : ControllerBase
{
    [HttpPost]
    public Results<Ok<Session>, UnauthorizedHttpResult> Open(Credentials credentials)
        => credentials.Password == "secret" ? TypedResults.Ok(tokens.Open(credentials.User)) : TypedResults.Unauthorized();

    [HttpPost("refresh")]
    public Results<Ok<Session>, UnauthorizedHttpResult> Refresh(RefreshRequest request)
        => tokens.Refresh(request.RefreshToken) is { } session ? TypedResults.Ok(session) : TypedResults.Unauthorized();
}
```

Its controllers for the notes and the account are under `[Authorize]`. Every operation behind an authentication requirement has a 401 arm in the client; an anonymous one has none, unless it answers 401 itself, as these two do.

## TypeScript, Vue, React

Signing in is an ordinary call, with the client the application uses for everything else:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#sign-in -->
```ts
export async function signIn(session: SessionClient, user: string, password: string): Promise<Session | undefined> {
    const result = await session.open({ user, password });
    return !result.unexpected && result.status === 200 ? result.body : undefined;      // 401: wrong password
}
```

The token is a matter of the HTTP adapter. `headers` is asked for every request, and `onUnauthorized` is called when a response of an operation that requires authorization is 401:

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

- **One adapter for every client.** A request says which operation it belongs to, and `onUnauthorized` is not called for an anonymous one: a wrong password on `session.open` is the 401 arm of the result, and the 401 of `session.refresh` is its own, so renewing through the same client calls nothing from inside itself ([Anonymous operations](../reference/http-adapter.md#anonymous-operations)).
- **Authorization without attributes that SignWeave cannot read** (a fallback policy built in a variable, a filter from a method: warning `SW2009`) counts as authorization of unknown content: the operations it guards are not anonymous, so `onUnauthorized` is called for their 401, and the sign-in still needs `[AllowAnonymous]`, as the server does. Set `responses.fallbackAuthorization` or `responses.controllerAuthorization` to say what it requires ([Authorization without an attribute](../reference/responses.md#authorization-without-an-attribute)).
- **The context of the 401.** `onUnauthorized` gets the request as it was sent, the 401 and the operation. The example compares the token that went out with the current one: when another tab or another call has renewed the session meanwhile, it sends the request once more without renewing again.
- **A renewal must not bring back a session that is gone.** The user can sign out, or sign in again, while the renewal is on its way. So the example looks at the store before it saves the answer: if the session it renewed is no longer there, the answer is dropped. Without that check the store would have a valid token again after the sign-out.
- **A sign-in and a sign-out are told to the adapter,** with `sessionChanged()`. Otherwise a request of the user who was signed in before can be sent once more as the one who is signed in now ([When the session changes](#when-the-session-changes)).
- **One renewal, however many requests failed.** Requests that are answered with 401 while `onUnauthorized` runs wait for that call. When it resolves to `true`, each of them is sent once more, with the headers asked again.
- **`false` hands the 401 to the caller,** as the 401 arm of the result. Return it when the session is over. Throw only for what the caller should see as a failure.
- **`handled` hands it on marked as handled:** `handled` is a constant of the entry point (and of `runtime/http-adapter.ts`), the string `"handled"`. The caller gets the same 401 arm, with `handled: true`, and `ok()` throws an `ApiError` for which `isHandled(error)` is `true`. Return it where the hook has ended the session and gone to the sign-in page itself, so that the pages show no error for it, also not for the late 401s of requests that were on their way: the outcome is theirs as well ([Handled responses](../reference/http-adapter.md#handled-responses)).
- **A request is repeated at most once.**
- **To test it without a server,** give the client prepared answers with the option `fetch`: an expired token, its renewal and the repeated request in one test ([A `fetch` of your own](../reference/http-adapter.md#a-fetch-of-your-own)).

Where nothing can be renewed, `onUnauthorized` ends the session and marks the 401 as handled, and the code that signed in still sees a wrong password as its 401 arm:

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

### When the session changes

A 401 can arrive late. Ann saves a note and signs out, and Bob signs in before the answer is there. The token of her request is not the current one any more, so the `onUnauthorized` of the first example, the one that renews the session, resolves to `true`, and her note is saved with Bob's token. The adapter cannot notice that by itself: a sign-in, a sign-out and a renewal are requests like any other, and a cookie it does not even see. So say it where it happens, with `sessionChanged()` of the client:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#session-changed -->
```ts
export async function openSession(client: NotebookClient, store: SessionStore, user: string, password: string): Promise<boolean> {
    const session = await signIn(client.rest.session, user, password);
    if (session === undefined) return false;
    store.current = session;
    client.sessionChanged();        // what was sent before is not repeated as this user
    return true;
}

export function closeSession(client: NotebookClient, store: SessionStore): void {
    store.current = undefined;
    client.sessionChanged();
}
```

- **A request belongs to the session it was sent in.** When its 401 arrives after `sessionChanged()`, it is not sent once more, and nothing is renewed for it: its caller gets the 401 arm. The arm has no `handled`, unless `onUnauthorized` has marked the 401s of that session already, so a page that is still open must not take it for the end of the session there is now. The requests of the new session have an `onUnauthorized` call of their own. All rules are in [Requests of another session](../reference/http-adapter.md#requests-of-another-session).
- **In one step with the store.** Change the store and call `sessionChanged()` without an `await` between the two, as above. A request whose 401 arrives in between could still be sent once more as the new user.
- **Not after a renewal.** The session is the same one with a new token. With a call there, no request would be sent once more after it.
- **Not for a sign-in that continues the session.** Where `onUnauthorized` asks for the password in a dialog and the same user signs in again, the requests that wait are to be sent once more. Call it there only when it was another user.
- **With a cookie session,** the browser has the new cookie as soon as the answer to the sign-in arrives, before your code runs. Call `sessionChanged()` before you send the sign-in as well: the requests of the user before then belong to an older session, whenever their 401 arrives. And let a renewal that is still running finish before you send the sign-in: if its answer came later, its cookie would replace the one of the new session.
- **An adapter of `createHttpAdapter`** has `sessionChanged()` itself, for clients without the entry point.
- **Without the call** the adapter takes everything it sends for one session. That is right where the page loads again at every sign-in and sign-out, and no other tab shares the session.

**Other tabs** do not notice the call. All tabs of a browser share a cookie, and a token in `localStorage` too. When another user signs in in one tab, a page that is still open in another tab would send a request of its own user once more as the new one. Give the session an id that every tab can read, for instance next to the token, and pass it as `sessionKey`. Several clients that share one session are covered in the same way:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#session-key -->
```ts
/** A session that several clients or tabs share. Its id is new at each sign-in, and a renewal keeps it. */
export interface SharedSessionStore extends SessionStore {
    id?: string | undefined;        // e.g. crypto.randomUUID(), set at the sign-in, before the token
}

export function createSharingClient(baseUrl: string, store: SharedSessionStore, renew: () => Promise<boolean>): NotebookClient {
    return createNotebookClient({
        baseUrl,
        accessTokenFactory: () => store.current?.accessToken,
        onUnauthorized: ({ request }) =>
            // Renewed since this request was sent: send it once more.
            store.current && request.headers?.["Authorization"] !== `Bearer ${store.current.accessToken}` ? true : renew(),
        sessionKey: () => store.id,         // in place of sessionChanged()
    });
}
```

- **The same value for as long as the session is the same,** also after a renewal. So neither the token nor a function that makes a new id each time: every request would then have a session of its own, and none would be sent once more.
- **A new value at each sign-in,** and none after a sign-out. The user's id works too. It does not tell two sessions of one user apart, so a request from before a sign-out is sent once more after the same user has signed in again. In return, a dialog in which the same user signs in again needs no special care.
- **Written before the token,** where the store writes the two one after the other: another tab can read between them. With a cookie session, write a new id before you send the sign-in, and another one when it has succeeded, for the same reason as above.
- **It is never sent.** The adapter only compares it: the value there was when a request was started with the one there is when its 401 arrives and before it is sent once more.

### Which 401s renew the session

Not every 401 has to renew the session or end it. When the page starts, it asks who is signed in, and a 401 there means "nobody", not "the session has ended". `onUnauthorized` cannot make that difference: it is called for the first 401 only, and its answer applies to every request that was sent before it finished, whichever operation it belongs to. `shouldRefresh` is asked for each 401 before that:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#which-401s -->
```ts
export function createRenewingClient(baseUrl: string, store: SessionStore, sessionEnded: () => void) {
    const client: NotebookClient = createNotebookClient({
        baseUrl,
        accessTokenFactory: () => store.current?.accessToken,
        // Asked for each 401 before the requests share a call of onUnauthorized. The 401 of
        // account.get stays out of it: signedInUser below deals with that one itself.
        shouldRefresh: ({ operation }) => !(operation.controller === "account" && operation.action === "get"),
        onUnauthorized: async ({ request }) => {
            const sent = request.headers?.["Authorization"];
            if (replaced(sent)) return true;            // e.g. renewed by signedInUser: send it once more
            if (sent === undefined) return false;       // nobody is signed in: the caller gets the 401 arm
            return (await renew()) || endSession();
        },
        onResponse: ({ request, response, repeated }) => {
            if (response.status !== 401 || !repeated) return;
            // About an older token: the session there is now goes on, and the caller gets the 401 arm.
            if (replaced(request.headers?.["Authorization"])) return;
            // Sent again after the renewal, and refused all the same: the session cannot be saved.
            return endSession();
        },
    });

    // The Authorization header of the session there is now; undefined while nobody is signed in.
    function authorization(): string | undefined {
        return store.current && `Bearer ${store.current.accessToken}`;
    }

    // Whether the session was renewed, or the user signed in, since a request went out with this
    // header: its 401 says nothing about the token there is now.
    function replaced(sent: string | undefined): boolean {
        return store.current !== undefined && sent !== authorization();
    }

    // One renewal at a time for a session, whoever asks for it: the refresh token can be used once.
    const renewals = new Map<string | undefined, Promise<boolean>>();
    function renew(): Promise<boolean> {
        const before = authorization();
        const running = renewals.get(before);
        if (running !== undefined) return running;
        const renewal = (async () => {
            const renewed = store.current && (await client.rest.session.refresh({ refreshToken: store.current.refreshToken }));
            // Signed out, or in again, while it was on its way: the answer is about a session that is gone.
            if (authorization() !== before) return store.current !== undefined;
            if (!renewed || renewed.unexpected || renewed.status !== 200) return false;
            store.current = renewed.body;
            return true;
        })().finally(() => renewals.delete(before));
        renewals.set(before, renewal);
        return renewal;
    }

    // onResponse runs for each response: only the first one finds a session to end.
    function endSession(): typeof handled {
        if (store.current !== undefined) {
            store.current = undefined;
            sessionEnded();                 // e.g. go to the sign-in page
        }
        return handled;
    }

    /** Asked when the page starts. Nobody signed in is not a session that has ended: sessionEnded is not called. */
    async function signedInUser(): Promise<string | undefined> {
        const sent = authorization();
        let account = await client.rest.account.get();
        // Another request may have renewed the session before this 401 arrived: do not renew it twice.
        if (account.status === 401 && (replaced(sent) || (await renew()))) account = await client.rest.account.get();
        if (account.status === 401) {
            store.current = undefined;
            return undefined;
        }
        // Another answer (a 500) says nothing about the session.
        if (account.unexpected || account.status !== 200) throw new Error(`Who am I: HTTP ${account.status}`);
        return account.body.user;
    }

    return { client, signedInUser };
}
```

- **`false` leaves the 401 to the caller, at once.** The request does not wait for a renewal that runs, takes no part in its outcome and is not repeated. The other requests renew the session as before. All rules are in [Which 401s take part](../reference/http-adapter.md#which-401s-take-part).
- **One function renews.** `signedInUser` renews the session itself, outside the one call of `onUnauthorized`. Both call `renew`, which hands out the renewal that is running for the same token, so a refresh token that can be used once is not spent twice, and another user who signs in meanwhile does not wait for it. Before that, both compare the token that went out with the current one: a 401 can arrive after another request has renewed the session, and then the request only has to be sent again. A second renewal would be needless, and where the backend ends the old access token at a refresh, it would end the one the other requests have just been repeated with.
- **While nobody is signed in,** requests go out without a token, and `onUnauthorized` returns `false` for their 401: the caller gets the 401 arm. `handled` would say that something has dealt with it, and the page would show nothing.
- **`repeated` in `onResponse`** says that the request was sent again after `onUnauthorized` had resolved to `true`. A 401 with it means that renewing did not help. `onUnauthorized` is not called a second time for a request, so this is the place to end such a session.
- **`endSession` guards itself.** `onResponse` runs once per response, so several requests that are refused after one renewal call it several times. The first one ends the session. The others find none, and are marked as handled as well.
- **A 401 of an older token does not end the session.** When the user has signed in again before the last of those 401s arrives, or the session was renewed once more, the store has another token than the one that was refused. The caller then gets the 401 without `handled`, since nothing has dealt with it. For the same reason `renew` drops its answer when the user has signed out, or in again, while it was on its way.

### One token for REST and the hubs

The entry point, `create<Backend>Client`, takes the token once, as a function, and gives it to every REST request and to every hub connection. Its other options for the REST requests are those of `createHttpAdapter`, or an `adapter` of your own in their place; `hubs` and `configureHubs` are the settings of the hub connections:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/entry.ts#entry-auth -->
```ts
export function createClient(baseUrl: string, store: SessionStore): NotebookClient {
    const client: NotebookClient = createNotebookClient({
        baseUrl,
        // Asked for every REST request, and by a hub connection whenever it connects.
        accessTokenFactory: () => store.current?.accessToken,
        // Called when a REST response is 401, as in createHttpAdapter: not for an anonymous
        // operation, so renewing through this very client is no call from inside itself.
        onUnauthorized: async ({ request }) => {
            const current = store.current;
            if (current === undefined) return false;
            if (request.headers?.["Authorization"] !== `Bearer ${current.accessToken}`) return true;   // renewed meanwhile
            const renewed = await client.rest.session.refresh({ refreshToken: current.refreshToken });
            // Signed out, or in again, meanwhile: the answer is about a session that is gone.
            if (store.current?.accessToken !== current.accessToken) return store.current !== undefined;
            if (renewed.unexpected || renewed.status !== 200) return false;    // the session is over
            store.current = renewed.body;
            return true;                                                        // the request is sent once more
        },
    });
    return client;
}
```

- `accessTokenFactory` returns the token, or `null`, `undefined` or `""` for none. A REST request gets it as `Authorization: Bearer …` unless it has an `Authorization` header of its own (a header parameter); it wins over one from `headers`.
- A hub connection asks for it whenever it connects: at `start()`, at `restart()` and when it reconnects by itself. A connection that is up keeps the token it connected with, so after signing in again call `client.hubs.<hub>.restart()` ([Subscribe to a hub](hubs.md#typescript)).
- Call `client.sessionChanged()` where another session begins, at a sign-in and a sign-out, or give the options a `sessionKey` ([When the session changes](#when-the-session-changes)). A hub connection is not restarted by it.
- `onUnauthorized` is that of `createHttpAdapter`, with the same context: its `request` has the token of `accessTokenFactory` that went out. It is not called for an anonymous operation, so the renewal goes through `client.rest.session` of the very client it renews.
- With an `adapter` of your own in the options, the token is added to its requests the same way; `headers`, `credentials`, `fetch`, `onUnauthorized`, `shouldRefresh`, `sessionKey` and `onResponse` are then the adapter's business and are refused next to it. Such an adapter gets each request's `operation` and may decide on it. An adapter that renews the token itself, one of `createHttpAdapter` with `onUnauthorized` included, sends the token itself as well, without `accessTokenFactory`: otherwise it repeats the request with the old token ([The shipped adapter as `adapter`](../reference/http-adapter.md#the-shipped-adapter-as-adapter)).

In Vue and React the application provides this client once, and the composables and hooks take the token from it. The `auth-vue` sample reads it from its store, signs in through the same client (`useAuthClient()` in its login page, which shows the 401 arm of a wrong password) and ends the session in `onUnauthorized`:

<!-- snippet: samples/frontends/auth-vue/src/main.ts#auth-vue-entry -->
```ts
// One client for the whole app, signing in included. The token of the pinia store goes with the
// REST requests and the hub alike; it is asked for when a request is sent and whenever the hub
// connects, so a token set after signing in is the one sent.
app.use(SampleAuthBackendClientPlugin, createSampleAuthBackendClient({
    baseUrl: "",
    accessTokenFactory: () => useAuthStore(pinia).getToken(),
    // A 401 of an operation that requires authorization: the session has ended, as this backend
    // cannot renew a token. Not called for the anonymous sign-in, whose 401 is a wrong password
    // that pages/Login.vue shows.
    onUnauthorized: ({ request }) => {
        // Signed in again since this request was sent: its 401 is not about the session there is now.
        const token = useAuthStore(pinia).getToken();
        if (token && request.headers?.["Authorization"] !== `Bearer ${token}`) return false;
        useAuthStore(pinia).clear();
        void router.push("/login");
        return handled;                     // the caller gets the 401 arm with handled: true, and shows nothing
    },
}));
```

Without the entry point, a hub connection does not use the adapter. Its token goes to SignalR:

- TypeScript: `withUrl(url, { accessTokenFactory })`, as in [Subscribe to a hub](hubs.md#typescript).
- Vue and React: the `accessTokenFactory` option of `use<Hub>Hub({ url, accessTokenFactory })`.

SignalR asks the factory when it connects. A browser cannot set a header on a WebSocket, so SignalR sends the token in the query (`access_token`), and the backend has to read it from there for its hub paths.

A hub with `[Authorize]` refuses a connection without a valid token before it exists: `start()` rejects (in Vue and React the error is in `error`), and `refusedStatus(error)` from the generated `hub-client.ts` is 401, or 403 for a user who lacks a role or a policy, where a network error gives `undefined`. In a browser that holds only where the browser lets the page see the response: for a hub on another origin than the page's, the backend's CORS policy has to answer the refused negotiation, the 401 or 403 itself, with `Access-Control-Allow-Origin` for the page's origin (and `Access-Control-Allow-Credentials` where the request sends credentials). A refusal without those headers is hidden by the browser and reported as a network error, and `refusedStatus` is `undefined`; so is every refusal while CORS is not set up for the hub's path at all. A call of a method the user may not call rejects, and the connection stays open ([Hub clients](../reference/hub-clients.md#what-is-read-from-a-hub)).

### Answers the whole application handles

A backend can answer any call with something the page reacts to the same way, whichever call it was: a 409 whose problem says that the context of the session has changed in another tab, a 403 that sends the user elsewhere. `onResponse` of the entry point sees every REST response, after `onUnauthorized`, and marks what it has dealt with, so that the caller shows nothing for it:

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

- **The caller still gets its arm,** with `handled: true`: `if (result.handled) return;`. `ok()` throws an `ApiError` for which `isHandled(error)` is `true`; TanStack Query skips it with the [`QueryCache` of your `QueryClient`](tanstack-query.md#handled-errors).
- **It is called once per response,** so three calls that get the 409 at once are three calls of the function: guard a reaction that must happen once, as `reloading` does.
- **The body is read from a clone,** and only for the status it is about; the response itself is the caller's. The details are in [Every response](../reference/http-adapter.md#every-response).
- **A request the hook starts runs through it as well,** and can start the same reaction again; skip it by its `operation` ([Every response](../reference/http-adapter.md#every-response)).

## .NET

The façade takes a function that returns the current token. It is asked for every REST request and by a hub connection when it connects:

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the clients and result records in `Notebook.Client.Rest`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#auth-usings -->
```csharp
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Options;
using Notebook.Client.Rest;
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#session-store -->
```csharp
/// <summary>Where the application keeps its session; yours may be a secure store.</summary>
public sealed class SessionStore
{
    public Session? Current { get; set; }
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#bearer -->
```csharp
public static NotebookClient CreateClient(Uri backend, SessionStore store)
    => new(new NotebookClientOptions
    {
        BaseAddress = backend,
        // Asked for every REST request, and by a hub connection when it connects. null: no token.
        AccessTokenProvider = _ => Task.FromResult(store.Current?.AccessToken),
    });
```

Signing in fills the store:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#sign-in -->
```csharp
public static async Task<bool> SignInAsync(INotebookClient client, SessionStore store, string user, string password)
{
    if (await client.Rest.Session.OpenAsync(new Credentials(user, password)) is not SessionOpenResult.Ok ok)
        return false;                                        // Unauthorized: wrong password

    store.Current = ok.Value;
    return true;
}
```

The .NET client has no counterpart to `onUnauthorized`: a 401 is an arm of the result, and what to do with it is your code. Either renew the token inside `AccessTokenProvider` before it expires, or renew and call again:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#refresh -->
```csharp
public static async Task<NotesListResult> ListNotesAsync(INotebookClient client, SessionStore store)
{
    var everything = new NoteFilter();
    var sent = store.Current;
    var result = await client.Rest.Notes.ListAsync(everything);
    if (result is not NotesListResult.Unauthorized || sent is null)
        return result;

    // The token is no longer accepted: renew the session, unless another call has done it.
    if (store.Current?.AccessToken == sent.AccessToken)
    {
        var renewed = await client.Rest.Session.RefreshAsync(new RefreshRequest(sent.RefreshToken));
        // Signed out, or in again, meanwhile: the answer is about a session that is gone.
        if (store.Current?.AccessToken == sent.AccessToken)
        {
            if (renewed is not SessionRefreshResult.Ok ok)
                return result;                               // the session is over
            store.Current = ok.Value;
        }
    }
    return store.Current is null ? result : await client.Rest.Notes.ListAsync(everything);
}
```

The example renews once per call. Where several calls run at the same time and a refresh token can be used only once, let them share one renewal: the second one would be refused, and its caller would get the 401.

A hub with `[Authorize]` refuses a connection without a valid token: `StartAsync`, or the first call, throws an `HttpRequestException` whose `StatusCode` is 401 (or 403); a network error has none. A call the user may not make throws a `HubException`, and the connection stays open. A hub connection reads its token when it connects. After the token changed, `RestartAsync()` connects again with the new one ([Subscribe to a hub](hubs.md#net)).

## Cookies and API keys

- **TypeScript:** `credentials: "include"` in `createHttpAdapter` sends cookies to another origin; an API key is a header in `headers`. For a header that only the writing requests carry, see [Cookie session with a CSRF header](#cookie-session-with-a-csrf-header).
- **.NET:** `ConfigureHttpClient` in the options sets default headers on the `HttpClient`; a hub's `Configure` changes its connection builder. A `DelegatingHandler` of yours, for a scheme of its own, goes into `HttpMessageHandler` of the options, and serves the REST clients and the hubs' HTTP alike ([The .NET client](../reference/dotnet-client.md#the-façade-and-its-options)).

## Cookie session with a CSRF header

A backend that keeps its session in a cookie often protects it against cross-site request forgery with a rule on the writing requests: a `POST`, `PUT`, `PATCH` or `DELETE` has to carry a header that a form of another site cannot set, while a `GET`, `HEAD` or `OPTIONS` goes without it. Such a rule, as the examples of this section run against it:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Csrf.cs#csrf-rule -->
```csharp
/// <summary>A writing request (POST, PUT, PATCH, DELETE) without the header is refused with 403.</summary>
public static void UseCsrfHeaderRule(IApplicationBuilder app)
    => app.Use(async (context, next) =>
    {
        var method = context.Request.Method;
        var reading = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
        if (!reading && context.Request.Headers["X-CSRF-Protection"] != "1")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(context);
    });
```

In TypeScript, Vue and React, `headers` gets the request it is asked for, so it decides on the method:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#csrf-header -->
```ts
export function createCookieSessionClient(baseUrl: string, page: PageSession, sessionEnded: () => void): NotebookClient {
    return createNotebookClient({
        baseUrl,
        credentials: "include",             // the session cookie, also to another origin
        // Asked for every request, with that request: the header goes with the writing methods only.
        headers: (request) => (["GET", "HEAD", "OPTIONS"].includes(request.method) ? {} : { "X-CSRF-Protection": "1" }),
        // The page cannot read the cookie: what it knows of a session is its own flag.
        onUnauthorized: () => {
            if (!page.signedIn) return false;   // no session known: the caller gets the 401 arm
            page.signedIn = false;
            sessionEnded();                     // e.g. go to the sign-in page
            return handled;
        },
    });
}
```

- **The method is upper-case,** as the generated clients write it: `"GET"`, `"HEAD"`, `"OPTIONS"`, `"POST"`, `"PUT"`, `"PATCH"`, `"DELETE"`.
- **The request is the one the client built:** its `operation` (`controller`, `action`, `anonymous`), `method`, `path`, `query`, `body` and the headers the client sets itself, without those of `headers`. It is a copy: changing its headers or its query changes nothing that is sent. Its body is the one that is sent, a `FormData` too: read it, do not change it. What `headers` returns is added to the request, and a header the client sets itself still wins over one of the same name.
- **Asked for every request,** also for the one that is sent once more after `onUnauthorized` resolved to `true`, a form upload and a download included. A function you pass in without the parameter, `headers: () => …`, works as before. Code that calls the option itself, such as a wrapper around the options, passes the request on: `headers: async (request) => ({ ...(await options.headers?.(request)), "X-Tenant": tenant })`.

### Who is signed in

With a cookie session the page has no token to look at. It learns whether a session exists from the first answer of an operation such as "who am I", here `account.get`. That operation requires authorization, so its 401, "not signed in", reaches `onUnauthorized` like the 401 of an ended session. Decide there by what the page knows: the example above returns `false` while no session is known, and the 401 reaches the caller as its arm:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#cookie-who-am-i -->
```ts
/** What the page knows of its session. */
export interface PageSession {
    signedIn: boolean;
}

/** Asked when the page starts: account.get requires authorization, so its 401 means "not signed in". */
export async function whoAmI(client: NotebookClient, page: PageSession): Promise<Account | undefined> {
    const account = await client.rest.account.get();
    if (!account.unexpected && account.status === 401) {
        page.signedIn = false;              // not signed in: onUnauthorized returned false, so it is this arm
        return undefined;
    }
    // Another answer (a 500) says nothing about the session: the flag stays as it is.
    if (account.unexpected || account.status !== 200) throw new Error(`Who am I: HTTP ${account.status}`);
    page.signedIn = true;
    return account.body;
}
```

- **`false` while no session is known.** The caller gets the `{ status: 401 }` arm as it is, without `handled`, and decides what to show. A hook that sent every 401 to the sign-in page would do so on every start of the page, the sign-in page included.
- **Once a session is known,** a 401 means that it has ended: the hook clears the flag, goes to the sign-in page, and marks the 401 as [handled](../reference/http-adapter.md#handled-responses), as with a token.
- **The flag is the page's own.** Set it from the answer of "who am I", and after a sign-in. A page cannot read an `HttpOnly` cookie.
- **Only a 401 means "not signed in".** Another answer, a 500 or a network error, says nothing about the session: leave the flag as it is, and show the error.
- **Where `onUnauthorized` renews the session,** its answer is shared with the other requests on their way. Leave "who am I" out with `shouldRefresh` then, as in [Which 401s renew the session](#which-401s-renew-the-session).
- **The hook decides when the 401 arrives,** not when the request was sent. Its context is the request as it went out, with the headers that were sent, the 401 and the operation; of the flag at the time of sending it knows nothing. A 401 of a request sent before the hook's last call finished takes that call's outcome, and the hook is not called again ([The context of a 401](../reference/http-adapter.md#the-context-of-a-401)): two requests sent in a session whose first 401 ends it are both handled. A request sent in a session that the page itself has ended meanwhile calls the hook, which finds no session: the caller gets the 401 arm. A "who am I" sent before a sign-in whose 401 arrives after it finds the flag set, and ends the new session, unless the sign-in calls [`sessionChanged()`](#when-the-session-changes): the hook is not called then for the 401 of a request that was sent before. With a token, the token that went out is in those headers, and the [example above](#typescript-vue-react) compares it with the current one.

### The hubs under the rule

A hub connection does not use `headers`: its requests are SignalR's own, and its negotiation is a `POST`, so the rule above refuses it with 403 and `start()` rejects. Either leave the hubs' paths out of the rule on the server:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Csrf.cs#csrf-rule-without-hubs -->
```csharp
/// <summary>The rule for every path but the hubs': their negotiation is a POST of SignalR's own.</summary>
public static void UseCsrfHeaderRuleWithoutHubs(IApplicationBuilder app)
    => app.UseWhen(context => !context.Request.Path.StartsWithSegments("/hubs"), UseCsrfHeaderRule);
```

Or give the hub's connection the header, with `configure` of the hub's options:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#csrf-hub -->
```ts
export function createCookieSessionClientWithHub(baseUrl: string, store: SessionStore): NotebookClient {
    const csrf = (request: HttpRequest) => (["GET", "HEAD", "OPTIONS"].includes(request.method) ? {} : { "X-CSRF-Protection": "1" });
    return createNotebookClient({
        baseUrl,
        credentials: "include",
        accessTokenFactory: () => store.current?.accessToken,
        headers: csrf,
        hubs: {
            // The hub's negotiation is a POST of SignalR's own, which headers does not reach. withUrl
            // takes the hub's URL again; its options are added to the entry point's (the token stays).
            notes: { configure: (builder) => builder.withUrl(`${baseUrl}/hubs/notes`, { headers: { "X-CSRF-Protection": "1" } }) },
        },
    });
}
```

- **`withUrl` takes the URL again** and sets it in place of the one the entry point built, so pass the hub's whole URL (here the path of `MapHub`).
- **Its options are merged into the entry point's,** key by key (`{ ...before, ...given }` in SignalR's `HubConnectionBuilder`), so `accessTokenFactory` of the entry point stays, as the example shows by connecting to a hub under `[Authorize]`. A key you pass replaces the entry point's: `accessTokenFactory` here would be the token of this hub only.
- **The header goes with every HTTP request of the connection,** the negotiation, and the `POST`s and the `DELETE` of long polling. A browser sends no header of its own on a WebSocket; its handshake is a `GET`, which the rule lets through.

ASP.NET Core's antiforgery hands out a token instead of a fixed value. A backend that writes the request token into a cookie the page can read (`XSRF-TOKEN`, from `IAntiforgery.GetAndStoreTokens`) and validates the header of `AntiforgeryOptions.HeaderName` (here `X-XSRF-TOKEN`) gets it back the same way:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#csrf-antiforgery -->
```ts
export function createAntiforgeryClient(baseUrl: string, cookies: () => string): NotebookClient {
    return createNotebookClient({
        baseUrl,
        credentials: "include",
        // The token of the cookie the backend sets, read when a writing request is sent, in the
        // header the backend validates. cookies is () => document.cookie in a browser.
        headers: (request) => {
            if (["GET", "HEAD", "OPTIONS"].includes(request.method)) return {};
            const cookie = cookies().split("; ").find((pair) => pair.startsWith("XSRF-TOKEN="));
            return { "X-XSRF-TOKEN": cookie && decodeURIComponent(cookie.slice("XSRF-TOKEN=".length)) };
        },
    });
}
```

A header whose value is `undefined` is not sent, so a page without the cookie sends the request without the header, and the backend refuses it. `createHttpAdapter` takes the same `headers` for a client without the entry point.

**.NET:** the façade has no `headers` option. A `DelegatingHandler` sees every request with its method, and goes into `HttpMessageHandler` of the options:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#csrf-handler -->
```csharp
/// <summary>Adds the header against CSRF to the writing requests: POST, PUT, PATCH, DELETE.</summary>
public sealed class CsrfHeaderHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head && request.Method != HttpMethod.Options)
            request.Headers.Add("X-CSRF-Protection", "1");
        return base.SendAsync(request, cancellationToken);
    }
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/AuthAndHubs.cs#csrf-client -->
```csharp
public static NotebookClient CreateCookieSessionClient(Uri backend)
    => new(new NotebookClientOptions
    {
        BaseAddress = backend,
        // A new chain for each user of it; the HttpClientHandler keeps the session cookie.
        HttpMessageHandler = () => new CsrfHeaderHandler { InnerHandler = new HttpClientHandler() },
    });
```

The handler serves the hub connections as well: `HttpMessageHandler` is asked for whenever a hub connects, for the negotiation (a `POST`, which gets the header) and the HTTP transports, so a hub connects under the rule without more. A WebSocket does not go through the handler; its handshake is a `GET`.

The session cookie does not reach the hubs this way. Each `HttpClientHandler` above has cookies of its own, so after a sign-in through `client.Rest` a hub under `[Authorize]` still refuses the connection with 401. Create one `CookieContainer` per client, outside the callback, and use it in two places:

- **In the handler,** for the REST requests and the hubs' HTTP requests: `new HttpClientHandler { CookieContainer = cookies }` in `HttpMessageHandler`.
- **In the connection's own options,** for the WebSocket: `ConfigureAllHubs = builder => builder.Services.Configure<HttpConnectionOptions>(o => o.Cookies = cookies)`, with the options type of `Microsoft.AspNetCore.Http.Connections.Client`. Without it the WebSocket is refused with 401, and SignalR falls back to another transport.

## See also

- [The TypeScript HTTP adapter](../reference/http-adapter.md): every rule of `onUnauthorized`, and how to write an adapter of your own.
- [The .NET client](../reference/dotnet-client.md): the options of the façade.
- [401 and 403 from `[Authorize]`](../reference/responses.md#401-and-403-from-authorize): which operations get which arm.
- The `auth-vue` sample under [`samples/frontends`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/README.md): one client for a login page, a bearer token for REST and for a hub.
