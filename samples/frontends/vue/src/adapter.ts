// docs:begin vue-adapter
import { createHttpAdapter } from "./generated/runtime/http-client";

// The adapter SignWeave generates, on the page's own origin (the dev server proxies to the
// backend). One instance for the whole app: every composable gets the same one.
export const adapter = createHttpAdapter({ baseUrl: "" });
// docs:end vue-adapter
