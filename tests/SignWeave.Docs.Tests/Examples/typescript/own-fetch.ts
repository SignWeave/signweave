import { createNotebookClient, ok, type NotebookClient } from "./generated/client";
import type { SessionStore } from "./entry";

// docs:begin fetch-test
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
// docs:end fetch-test

// docs:begin fetch-keepalive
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
// docs:end fetch-keepalive
