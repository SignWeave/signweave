import { createHttpAdapter } from "./generated/runtime/http-client";
import { createNotesClient, createSessionClient, type SessionClient } from "./generated/rest-client";
import { handled, type HttpOperation, type HttpRequest } from "./generated/runtime/http-adapter";
import type { Session } from "./generated/schema";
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
        onUnauthorized: ({ operation }) => {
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
            if (renewed.unexpected || renewed.status !== 200) return false;    // the session is over: the caller gets the 401
            store.current = renewed.body;
            return true;                                                        // the request is sent once more
        },
    });
    const session = createSessionClient(adapter);

    return { notes: createNotesClient(adapter), session };
}
// docs:end bearer

// docs:begin csrf-header
export function createCookieSessionClient(baseUrl: string): NotebookClient {
    return createNotebookClient({
        baseUrl,
        credentials: "include",             // the session cookie, also to another origin
        // Asked for every request, with that request: the header goes with the writing methods only.
        headers: (request) => (["GET", "HEAD", "OPTIONS"].includes(request.method) ? {} : { "X-CSRF-Protection": "1" }),
    });
}
// docs:end csrf-header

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
