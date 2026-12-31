import { createHttpAdapter } from "./generated/runtime/http-client";
import { createNotesClient, createSessionClient, type SessionClient } from "./generated/rest-client";
import { handled, type HttpOperation, type HttpRequest } from "./generated/runtime/http-adapter";
import type { Account, ServiceStatus, Session } from "./generated/schema";
import type { SessionStore } from "./entry";
import { createNotebookClient, type NotebookClient } from "./generated/client";

// docs:begin sign-in
export async function signIn(session: SessionClient, user: string, password: string): Promise<Session | undefined> {
    const result = await session.open({ user, password });
    return !result.unexpected && result.status === 200 ? result.body : undefined;      // 401: wrong password
}
// docs:end sign-in

// docs:begin one-client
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
// docs:end one-client

// docs:begin bearer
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
// docs:end bearer

// docs:begin session-changed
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
// docs:end session-changed

// docs:begin session-key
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
// docs:end session-key

// docs:begin which-401s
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
// docs:end which-401s

// docs:begin csrf-header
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
// docs:end csrf-header

// docs:begin cookie-who-am-i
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
// docs:end cookie-who-am-i

// docs:begin on-response-nested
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
// docs:end on-response-nested

// docs:begin csrf-hub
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
// docs:end csrf-hub

// docs:begin csrf-antiforgery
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
// docs:end csrf-antiforgery

// docs:begin on-response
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
// docs:end on-response
