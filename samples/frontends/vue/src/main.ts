// docs:begin vue-entry
import { createApp } from "vue";
import { createSampleBackendClient } from "./generated/client";
import { SampleBackendClientPlugin } from "./generated/composables/useSampleBackendClient";
import App from "./App.vue";
import router from "./router";
import "./styles.css";

const app = createApp(App).use(router);
// One client for the application, on the page's own origin (the dev server proxies to the
// backend). The composables take it when they are called without an adapter or a URL.
app.use(SampleBackendClientPlugin, createSampleBackendClient({ baseUrl: "" }));
app.mount("#app");
// docs:end vue-entry
