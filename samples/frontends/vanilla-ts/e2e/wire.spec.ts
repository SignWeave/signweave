import { test, expect } from "@playwright/test";
import { createFilesClient, createItemsClient, createPingClient } from "../src/generated/rest-client";
import { ApiError, ok, type HttpAdapter } from "../src/generated/runtime/http-adapter";
import { createHttpAdapter } from "../src/generated/runtime/http-client";

// Calls the generated client from the test runner (Node) straight against the backend, so the
// assertion is about the request the client builds, not about the UI.
const backend = createHttpAdapter({ baseUrl: "http://localhost:5080" });

test("an absolute action route is called at its own path, not under the controller prefix", async () => {
    // [Route("ping")] + [HttpGet("/ping-root")] is served at /ping-root (#123).
    const ping = createPingClient(backend);

    expect((await ok(ping.pingRoot())).note).toBe("root");
    expect((await ok(ping.ping())).note).toBe("pong");
});

test("an untyped action succeeds with any 2xx, and ok() throws an error status it does not declare", async () => {
    // [HttpDelete("{id}")] IActionResult Forget: 204 for "known", 404 otherwise (#50). The action
    // says nothing about its success, so every 2xx is its success, with the status that arrived;
    // the 404 is a status it does not declare, the catch-all arm (#292, ADR 0040).
    const ping = createPingClient(backend);

    expect(await ping.forget("known")).toEqual({ status: 204 });
    await expect(ok(ping.forget("known"))).resolves.toBeUndefined();
    const error = await ok(ping.forget("unknown")).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(404);
    expect((error as ApiError).response.unexpected).toBe(true);
});

test("enum values arrive in the wire form the server writes at each field", async () => {
    // ADR 0023: options converter (camelCase), property-level converters, and an explicit member name.
    const wire = await ok(createPingClient(backend).enumWire());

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
    // `unexpected` marks the catch-all arm; once it is ruled out, `status` narrows the result.
    expect(!result.unexpected && result.status === 200 && result.body.category).toBe("electronics");
});

test("a file download arrives as a FileResponse with its name, content type and body", async () => {
    // FileContentResult and a TypedResults.File arm (ADR 0026) are a FileResponse (ADR 0034):
    // what the headers say is there at once, the body is read as a stream or as a Blob.
    const files = createFilesClient(backend);

    const report = await ok(files.report());
    expect(report.contentType).toBe("text/csv");
    expect(report.fileName).toBe("report.csv");
    expect(await new Response(report.stream()).text()).toBe("id,name\n1,Demo\n");

    const logo = await files.image("logo");
    expect(logo.status).toBe(200);
    if (logo.status === 200 && !logo.unexpected) {
        expect(logo.body.contentType).toBe("image/png");
        expect(logo.body.fileName).toBe("logo.png");
        const blob = await logo.body.blob();
        expect(blob instanceof File ? blob.name : undefined).toBe("logo.png");
        expect(blob.type).toBe("image/png");
        expect(blob.size).toBeGreaterThan(0);
        if (logo.body.size !== undefined) expect(logo.body.size).toBe(blob.size);
    }

    const missing = await files.image("nope");
    expect(missing.status).toBe(404);
    expect(missing.status === 404 && !missing.unexpected && missing.body?.title).toBe("No such image");
});

test("a declared error status without the declared JSON keeps its status and has no body", async () => {
    // A proxy or CDN in front of the backend answers a declared 404 with text or HTML. The client
    // used to throw a SyntaxError there, so the caller never saw the status (#151, ADR 0027).
    const answering = (body: string, contentType: string): HttpAdapter => ({
        request: async () => new Response(body, { status: 404, headers: { "Content-Type": contentType } }),
    });
    const id = "3fa85f64-5717-4562-b3fc-2c963f66afa6";

    expect(await createItemsClient(answering("404 page not found", "text/plain; charset=utf-8")).get(id)).toEqual({ status: 404 });
    expect(await createItemsClient(answering("<html>Not found</html>", "text/html")).get(id)).toEqual({ status: 404 });
    expect(await createItemsClient(answering("", "application/problem+json")).get(id)).toEqual({ status: 404 });
    expect(await createItemsClient(answering('{"title":"Gone"}', "application/problem+json")).get(id))
        .toEqual({ status: 404, body: { title: "Gone" } });
});

test("a request is aborted through the options of the call", async () => {
    // Every generated method takes { signal } as its last parameter (ADR 0034).
    const controller = new AbortController();
    controller.abort();

    const error = await createPingClient(backend).ping({ signal: controller.signal }).catch((e: unknown) => e);
    expect((error as Error).name).toBe("AbortError");
});

test("a path parameter is percent-encoded", async () => {
    // Unencoded, "../../me" would reach another route and "x?y=1" would add a query string (#152).
    let path = "";
    const capturing: HttpAdapter = {
        request: async (req) => {
            path = req.path;
            return new Response(null, { status: 204 });
        },
    };

    await createPingClient(capturing).forget("../../me?x=1#y %");
    expect(path).toBe("/ping/..%2F..%2Fme%3Fx%3D1%23y%20%25");
});

test("catch-all and optional route segments reach the server as the caller passed them", async () => {
    // [HttpGet("echo/{*rest}")] and [HttpGet("maybe/{id?}")] (#153). The catch-all keeps the "/"
    // between its segments and encodes each one; an optional segment is left out without a value.
    const ping = createPingClient(backend);

    expect((await ok(ping.echo("docs/2026/a b?c.txt"))).note).toBe("docs/2026/a b?c.txt");
    expect((await ok(ping.maybe())).note).toBe("none");
    expect((await ok(ping.maybe("x y"))).note).toBe("x y");
});

test("a form upload sends files and values as multipart/form-data", async () => {
    // IFormFile + [FromForm], IFormFileCollection and a [FromForm] DTO (ADR 0026).
    const files = createFilesClient(backend);

    // An upload is validated by [ApiController], so each method returns a result with the 400 arm (ADR 0035).
    const single = await files.upload({ file: new File(["hello"], "a.txt", { type: "text/plain" }), title: "Greeting" });
    expect(single).toMatchObject({
        status: 200,
        body: { fileName: "a.txt", contentType: "text/plain", length: 5, text: "hello", title: "Greeting" },
    });

    const many = await files.uploadMany({ files: [new File(["one"], "1.txt"), new File(["two"], "2.txt")] });
    expect(many).toMatchObject({ status: 200, body: [{ fileName: "1.txt" }, { fileName: "2.txt" }] });

    const document = await files.uploadDocument({ title: "Report", attachment: new File(["x"], "r.pdf"), tags: ["a", "b"] });
    expect(document).toMatchObject({ status: 200, body: { fileName: "r.pdf", title: "Report", tags: ["a", "b"] } });
});
