import { test, expect } from "@playwright/test";
import { createFetchAdapter } from "../src/runtime";
import { createPingClient } from "../src/generated/rest-client";
import { ApiError } from "../src/generated/runtime/http-adapter";

// Calls the generated client from the test runner (Node) straight against the backend, so the
// assertion is about the request the client builds, not about the UI.
const backend = createFetchAdapter("http://localhost:5080");

test("an absolute action route is called at its own path, not under the controller prefix", async () => {
    // [Route("ping")] + [HttpGet("/ping-root")] is served at /ping-root (#123).
    const ping = createPingClient(backend);

    expect((await ping.pingRoot()).note).toBe("root");
    expect((await ping.ping()).note).toBe("pong");
});

test("a bodyless single-response operation throws on a non-2xx status", async () => {
    // [HttpDelete("{id}")] IActionResult Forget: 204 for "known", 404 otherwise (#50).
    const ping = createPingClient(backend);

    await expect(ping.forget("known")).resolves.toBeUndefined();
    const error = await ping.forget("unknown").catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(404);
});

test("enum values arrive in the wire form the server writes at each field", async () => {
    // ADR 0023: options converter (camelCase), property-level converters, and an explicit member name.
    const wire = await createPingClient(backend).enumWire();

    expect(wire.default).toBe("nextDay");
    expect(wire.asWritten).toBe("NextDay");
    expect(wire.asNumber).toBe(1);
    expect(wire.named).toBe("pick-up");
});
