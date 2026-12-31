import { createApp } from "vue";
import { createPinia } from "pinia";
import { createSampleAuthBackendClient } from "./generated/client";
import { SampleAuthBackendClientPlugin, handled } from "./generated/composables/useSampleAuthBackendClient";
import App from "./App.vue";
import router from "./router";
import { useAuthStore } from "./stores/auth";

const pinia = createPinia();
const app = createApp(App).use(pinia).use(router);

// docs:begin auth-vue-entry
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
// docs:end auth-vue-entry

app.mount("#app");
