import { test, expect } from "@playwright/test";
import { createFetchAdapter } from "../src/runtime";
import { createPingClient } from "../src/generated/rest-client";

// Calls the generated client from the test runner (Node) straight against the backend, so the
// assertion is about the request the client builds, not about the UI.
const backend = createFetchAdapter("http://localhost:5080");

test("an absolute action route is called at its own path, not under the controller prefix", async () => {
    // [Route("ping")] + [HttpGet("/ping-root")] is served at /ping-root (#123).
    const ping = createPingClient(backend);

    expect((await ping.pingRoot()).note).toBe("root");
    expect((await ping.ping()).note).toBe("pong");
});
