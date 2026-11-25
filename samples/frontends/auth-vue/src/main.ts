import { createApp } from "vue";
import { createPinia } from "pinia";
import { createSampleAuthBackendClient } from "./generated/client";
import { SampleAuthBackendClientPlugin } from "./generated/composables/useSampleAuthBackendClient";
import App from "./App.vue";
import router from "./router";
import { useAuthStore } from "./stores/auth";

const pinia = createPinia();
const app = createApp(App).use(pinia).use(router);

// docs:begin auth-vue-entry
// The token of the pinia store, for the REST requests and the hub alike. It is asked for when a
// request is sent and whenever the hub connects, so a token set after signing in is the one sent.
// There is no onUnauthorized: this backend cannot renew a token, so a 401 goes to the caller,
// which sends the user to the login page (pages/Inbox.vue).
app.use(SampleAuthBackendClientPlugin, createSampleAuthBackendClient({
    baseUrl: "",
    accessTokenFactory: () => useAuthStore(pinia).getToken(),
}));
// docs:end auth-vue-entry

app.mount("#app");
