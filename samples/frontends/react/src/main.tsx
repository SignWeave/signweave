import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { HashRouter } from "react-router";
import App from "./App";
import "./styles.css";
// docs:begin react-entry
import { createSampleBackendClient } from "./generated/client";
import { SampleBackendClientProvider } from "./generated/hooks/useSampleBackendClient";

// One client for the application, on the page's own origin (the dev server proxies to the
// backend), created once and not in a render. The hooks take it when they are called without an
// adapter or a URL.
const client = createSampleBackendClient({ baseUrl: "" });

createRoot(document.getElementById("root")!).render(
    <StrictMode>
        <SampleBackendClientProvider client={client}>
            <HashRouter>
                <App />
            </HashRouter>
        </SampleBackendClientProvider>
    </StrictMode>
);
// docs:end react-entry
