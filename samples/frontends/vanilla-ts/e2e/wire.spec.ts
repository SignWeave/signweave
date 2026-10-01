import { test, expect } from "@playwright/test";
import { createFetchAdapter } from "../src/runtime";
import { createFilesClient, createItemsClient, createPingClient } from "../src/generated/rest-client";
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

test("an IResult action writes its response with the same JSON settings as the client", async () => {
    // Results<Ok<ItemDto>, …> is written with the HTTP JSON options; the sample configures them like
    // AddJsonOptions, so the enum arrives as the camelCase string the client is typed with (ADR 0025).
    const result = await createItemsClient(backend).get("3fa85f64-5717-4562-b3fc-2c963f66afa6");

    expect(result.status).toBe(200);
    expect(result.status === 200 && result.body.category).toBe("electronics");
});

test("a file download arrives as a File with its name and content type", async () => {
    // FileContentResult and a TypedResults.File arm are read with blob() (ADR 0026).
    const files = createFilesClient(backend);

    const report = await files.report();
    expect(report.type).toBe("text/csv");
    expect(report instanceof File ? report.name : undefined).toBe("report.csv");
    expect(await report.text()).toBe("id,name\n1,Demo\n");

    const logo = await files.image("logo");
    expect(logo.status).toBe(200);
    if (logo.status === 200 && !logo.unexpected) {
        expect(logo.body.type).toBe("image/png");
        expect(logo.body instanceof File ? logo.body.name : undefined).toBe("logo.png");
        expect(logo.body.size).toBeGreaterThan(0);
    }

    const missing = await files.image("nope");
    expect(missing.status).toBe(404);
    expect(missing.status === 404 && !missing.unexpected && missing.body.title).toBe("No such image");
});

test("a form upload sends files and values as multipart/form-data", async () => {
    // IFormFile + [FromForm], IFormFileCollection and a [FromForm] DTO (ADR 0026).
    const files = createFilesClient(backend);

    const single = await files.upload({ file: new File(["hello"], "a.txt", { type: "text/plain" }), title: "Greeting" });
    expect(single).toMatchObject({ fileName: "a.txt", contentType: "text/plain", length: 5, text: "hello", title: "Greeting" });

    const many = await files.uploadMany({ files: [new File(["one"], "1.txt"), new File(["two"], "2.txt")] });
    expect(many.map((r) => r.fileName)).toEqual(["1.txt", "2.txt"]);

    const document = await files.uploadDocument({ title: "Report", attachment: new File(["x"], "r.pdf"), tags: ["a", "b"] });
    expect(document).toMatchObject({ fileName: "r.pdf", title: "Report", tags: ["a", "b"] });
});
