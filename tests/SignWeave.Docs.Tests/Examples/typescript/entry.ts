import type { Note, Session } from "./generated/schema";
// docs:begin entry-first-call
import { createNotebookClient, ok } from "./generated/client";

export async function showStatusOnce(baseUrl: string): Promise<string> {
    const client = createNotebookClient({ baseUrl });    // one per application
    const status = await ok(client.rest.status.get());   // ServiceStatus
    return `Version ${status.version}, ${status.notes} notes`;
}
// docs:end entry-first-call

import type { NotebookClient } from "./generated/client";

/** Where the application keeps its session. */
export interface SessionStore {
    current?: Session | undefined;
}

// docs:begin entry-auth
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
// docs:end entry-auth

// docs:begin entry-hub
export async function watchNotesShared(client: NotebookClient, onChange: (note: Note) => void) {
    const hub = client.hubs.notes;                           // one connection, whoever asks for it
    const unsubscribe = hub.client.onNoteChanged(onChange);  // subscribe before or after the start
    await hub.start();                                       // a start while one runs is that start
    const count = await hub.client.countNotes();
    return { count, unsubscribe };
}
// docs:end entry-hub

// docs:begin entry-restart
export async function afterSignIn(client: NotebookClient): Promise<string> {
    // A connection reads its token when it connects. After the token changed, connect again:
    await client.hubs.notes.restart();
    return client.hubs.notes.state;                          // "Connected"
}
// docs:end entry-restart
