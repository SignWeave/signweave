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

Its other controllers are under `[Authorize]`. Every operation behind an authentication requirement has a 401 arm in the client; an anonymous one has none, unless it answers 401 itself, as these two do.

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
            if (renewed.unexpected || renewed.status !== 200) return false;    // the session is over: the caller gets the 401
            store.current = renewed.body;
            return true;                                                        // the request is sent once more
        },
    });
    const session = createSessionClient(adapter);

    return { notes: createNotesClient(adapter), session };
}
```

- **One adapter for every client.** A request says which operation it belongs to, and `onUnauthorized` is not called for an anonymous one: a wrong password on `session.open` is the 401 arm of the result, and the 401 of `session.refresh` is its own, so renewing through the same client calls nothing from inside itself ([Anonymous operations](../reference/http-adapter.md#anonymous-operations)).
- **Authorization without attributes that SignWeave cannot read** (a fallback policy built in a variable, a filter from a method: warning `SW2009`) counts as authorization of unknown content: the operations it guards are not anonymous, so `onUnauthorized` is called for their 401, and the sign-in still needs `[AllowAnonymous]`, as the server does. Set `responses.fallbackAuthorization` or `responses.controllerAuthorization` to say what it requires ([Authorization without an attribute](../reference/responses.md#authorization-without-an-attribute)).
- **The context of the 401.** `onUnauthorized` gets the request as it was sent, the 401 and the operation. The example compares the token that went out with the current one: when another tab or another call has renewed the session meanwhile, it sends the request once more without renewing again.
- **One renewal, however many requests failed.** Requests that are answered with 401 while `onUnauthorized` runs wait for that call. When it resolves to `true`, each of them is sent once more, with the headers asked again.
- **`false` hands the 401 to the caller,** as the 401 arm of the result. Return it when the session is over. Throw only for what the caller should see as a failure.
- **A request is repeated at most once.**

Where nothing can be renewed, `onUnauthorized` ends the session, and the code that signed in still sees a wrong password as its 401 arm:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/auth.ts#one-client -->
```ts
export function createNotebookClients(baseUrl: string, store: SessionStore, sessionEnded: (operation: HttpOperation) => void) {
    const adapter = createHttpAdapter({
        baseUrl,
        headers: () => (store.current ? { Authorization: `Bearer ${store.current.accessToken}` } : {}),
        // Not called for an anonymous operation: a wrong password is the 401 arm of session.open.
        // Here a 401 means that the session has ended.
        onUnauthorized: ({ operation }) => {
            store.current = undefined;
            sessionEnded(operation);        // e.g. "notes.list": go to the sign-in page
            return false;                   // the caller gets the 401 arm
        },
    });

    // One adapter for every client, the anonymous ones included.
    return { session: createSessionClient(adapter), notes: createNotesClient(adapter) };
}
```

### One token for REST and the hubs

The entry point, `create<Backend>Client`, takes the token once, as a function, and gives it to every REST request and to every hub connection. Its other options are those of `createHttpAdapter`:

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
- `onUnauthorized` is that of `createHttpAdapter`, with the same context: its `request` has the token of `accessTokenFactory` that went out. It is not called for an anonymous operation, so the renewal goes through `client.rest.session` of the very client it renews.
- With an `adapter` of your own in the options, the token is added to its requests the same way; `headers`, `credentials` and `onUnauthorized` are then the adapter's business and are refused next to it. Such an adapter gets each request's `operation` and may decide on it.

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
    onUnauthorized: () => {
        useAuthStore(pinia).clear();
        void router.push("/login");
        return false;                       // the caller gets the 401 arm
    },
}));
```

Without the entry point, a hub connection does not use the adapter. Its token goes to SignalR:

- TypeScript: `withUrl(url, { accessTokenFactory })`, as in [Subscribe to a hub](hubs.md#typescript).
- Vue and React: the `accessTokenFactory` option of `use<Hub>Hub({ url, accessTokenFactory })`.

SignalR asks the factory when it connects. A browser cannot set a header on a WebSocket, so SignalR sends the token in the query (`access_token`), and the backend has to read it from there for its hub paths.

A hub with `[Authorize]` refuses a connection without a valid token before it exists: `start()` rejects (in Vue and React the error is in `error`), and `refusedStatus(error)` from the generated `hub-client.ts` is 401, or 403 for a user who lacks a role or a policy, where a network error gives `undefined`. In a browser that holds only where the browser lets the page see the response: for a hub on another origin than the page's, the backend's CORS policy has to answer the refused negotiation, the 401 or 403 itself, with `Access-Control-Allow-Origin` for the page's origin (and `Access-Control-Allow-Credentials` where the request sends credentials). A refusal without those headers is hidden by the browser and reported as a network error, and `refusedStatus` is `undefined`; so is every refusal while CORS is not set up for the hub's path at all. A call of a method the user may not call rejects, and the connection stays open ([Hub clients](../reference/hub-clients.md#what-is-read-from-a-hub)).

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
    var result = await client.Rest.Notes.ListAsync(everything);
    if (result is not NotesListResult.Unauthorized || store.Current is not { } expired)
        return result;

    // The token is no longer accepted: renew the session and call once more.
    if (await client.Rest.Session.RefreshAsync(new RefreshRequest(expired.RefreshToken)) is not SessionRefreshResult.Ok renewed)
        return result;                                       // the session is over
    store.Current = renewed.Value;
    return await client.Rest.Notes.ListAsync(everything);
}
```

A hub with `[Authorize]` refuses a connection without a valid token: `StartAsync`, or the first call, throws an `HttpRequestException` whose `StatusCode` is 401 (or 403); a network error has none. A call the user may not make throws a `HubException`, and the connection stays open. A hub connection reads its token when it connects. After the token changed, `RestartAsync()` connects again with the new one ([Subscribe to a hub](hubs.md#net)).

## Cookies and API keys

- **TypeScript:** `credentials: "include"` in `createHttpAdapter` sends cookies to another origin; an API key is a header in `headers`.
- **.NET:** `ConfigureHttpClient` in the options sets default headers on the `HttpClient`; a hub's `Configure` changes its connection builder. A `DelegatingHandler` of yours, for a scheme of its own, goes into `HttpMessageHandler` of the options, and serves the REST clients and the hubs' HTTP alike ([The .NET client](../reference/dotnet-client.md#the-façade-and-its-options)).

## See also

- [The TypeScript HTTP adapter](../reference/http-adapter.md): every rule of `onUnauthorized`, and how to write an adapter of your own.
- [The .NET client](../reference/dotnet-client.md): the options of the façade.
- [401 and 403 from `[Authorize]`](../reference/responses.md#401-and-403-from-authorize): which operations get which arm.
- The `auth-vue` sample under [`samples/frontends`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/README.md): one client for a login page, a bearer token for REST and for a hub.
