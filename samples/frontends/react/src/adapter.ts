// docs:begin react-adapter
import { createHttpAdapter } from "./generated/runtime/http-client";

// The adapter SignWeave generates, on the page's own origin (the dev server proxies to the
// backend). One instance for the whole app: the hooks memoise their client on it.
export const adapter = createHttpAdapter({ baseUrl: "" });
// docs:end react-adapter
