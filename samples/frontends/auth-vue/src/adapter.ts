import { createHttpAdapter } from "./generated/runtime/http-client";
import { useAuthStore } from "./stores/auth";

/**
 * The adapter SignWeave generates, with the bearer token of the pinia auth store. `headers` is
 * called for every request, so the store is read when a request is sent and not when this
 * module loads, which is before pinia is installed.
 *
 * There is no `onUnauthorized` here: this backend has no way to renew a token, so a 401 goes to
 * the caller, which sends the user to the login page (see `pages/Inbox.vue`).
 */
export const bearerAdapter = createHttpAdapter({
    baseUrl: "",
    headers: () => {
        const token = useAuthStore().getToken();
        return token ? { Authorization: `Bearer ${token}` } : {};
    },
});
