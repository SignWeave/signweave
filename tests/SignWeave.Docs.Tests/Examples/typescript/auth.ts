import { createHttpAdapter } from "./generated/runtime/http-client";
import { createNotesClient, createSessionClient } from "./generated/rest-client";
import type { Session } from "./generated/schema";

// docs:begin sign-in
export async function signIn(baseUrl: string, user: string, password: string): Promise<Session | undefined> {
    // Signing in needs no token, so this client gets an adapter without one.
    const session = createSessionClient(createHttpAdapter({ baseUrl }));

    const result = await session.open({ user, password });
    return !result.unexpected && result.status === 200 ? result.body : undefined;      // 401: wrong password
}
// docs:end sign-in

// docs:begin bearer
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
// docs:end bearer
