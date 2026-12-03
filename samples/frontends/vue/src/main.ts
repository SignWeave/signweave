import { VueQueryPlugin } from "@tanstack/vue-query";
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
// docs:end vue-entry
// docs:begin vue-query-plugin
// TanStack Query: one QueryClient for the application, which useQuery and useMutation take.
app.use(VueQueryPlugin);
// docs:end vue-query-plugin
app.mount("#app");
