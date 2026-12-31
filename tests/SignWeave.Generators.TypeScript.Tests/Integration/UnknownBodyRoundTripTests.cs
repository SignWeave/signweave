using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #267 for the TypeScript client: a success body nobody declares is handed out untyped, read
/// by its content type, and a body the client does not read is discarded. The backend is
/// <see cref="InlineBackends.UnknownBodies"/>, hosted on a local port; the client runs in Node
/// with the shipped adapter on <c>fetch</c>, behind an adapter that keeps each response, so the
/// script can say whether its body was read or let go of (<c>bodyUsed</c>). What the backend
/// answers is pinned by <c>UnknownBodyPremiseTests</c> in the .NET generator's tests.
/// </summary>
public sealed class UnknownBodyRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.UnknownBodies)));

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void The_Placeholder_Arm_Carries_The_Body_Untyped()
    {
        // One arm, whose body may be anything or nothing, for any 2xx status (ADR 0040).
        Assert.Contains("json(options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;", Client);
        Assert.Contains("result(options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;", Client);
        // A result class that says its status keeps it.
        Assert.Contains("created(options?: RequestOptions): Promise<ApiResponseOptionalBody<201, unknown> | UnexpectedResponse>;", Client);
        // An error status with a value has the same untyped body.
        Assert.Contains("refused(options?: RequestOptions): Promise<ApiResponseOptionalBody<400, unknown> | UnexpectedResponse>;", Client);
        // A success status declared without a type keeps the untyped body (#321); typeof(void) has none.
        Assert.Contains("made(params: UnknownMadeParams, options?: RequestOptions): Promise<ApiResponseOptionalBody<201, unknown> | ApiResponseNoBody<404> | UnexpectedResponse>;", Client);
        Assert.Contains("touched(options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | UnexpectedResponse>;", Client);
        // A status only the action knows, and never a body: any 2xx, without a body.
        Assert.Contains("status(options?: RequestOptions): Promise<ApiResponseNoBody<SuccessStatus> | UnexpectedResponse>;", Client);
    }

    private const string Script = """
        import { createUnknownClient } from "./rest-client";
        import { isFileResponse, ok, type HttpAdapter, type HttpResponse } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        // ASCII only, whatever the console's code page: any other character as U+XXXX.
        function print(...values: unknown[]): void {
            const line = values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" ");
            console.log(line.replace(/[^ -~]/g, c => "U+" + c.charCodeAt(0).toString(16).toUpperCase().padStart(4, "0")));
        }

        // Every response the client got, with the call that asked for it, to ask afterwards whether its
        // body was read or let go of. By the call, not by the order: a response that arrives after its
        // call timed out is not taken for the next call's.
        let currentCall = 0;
        const responses: { call: number; response: HttpResponse }[] = [];
        const inner = createHttpAdapter({ baseUrl: url });
        const adapter: HttpAdapter = {
            async request(input) {
                const call = currentCall;
                const response = await inner.request(input);
                responses.push({ call, response });
                return response;
            },
        };
        const api = createUnknownClient(adapter);

        /** A FileResponse as its headers and its bytes; any other value as it is. */
        async function shown(value: unknown): Promise<unknown> {
            if (value === undefined) return "undefined";
            if (isFileResponse(value)) {
                const bytes = Array.from(new Uint8Array(await (await value.blob()).arrayBuffer()));
                return { file: value.fileName ?? null, type: value.contentType, size: value.size ?? null, bytes };
            }
            if (value !== null && typeof value === "object" && "status" in value)
                return { ...value, ...("body" in value && { body: await shown(value.body) }) };
            return value;
        }

        // Node's process and timers, which the type check knows nothing of.
        const node = globalThis as unknown as { process: { exit(code: number): never } };
        // Ten seconds for each call, from its start: a slow machine does not make the later calls time out.
        const timeout = (): Promise<string> => new Promise<string>(resolve => (setTimeout(() => resolve("timed out"), 10_000) as unknown as { unref(): void }).unref());

        async function call(name: string, method: () => Promise<unknown>): Promise<void> {
            const id = ++currentCall;
            try {
                // Reading a file's bytes is part of the call, and of its ten seconds.
                const shownValue = await Promise.race([method().then(shown), timeout()]);
                const response = responses.find(r => r.call === id)?.response as unknown as Response | undefined;
                print(name, shownValue, response?.bodyUsed ?? "no response");
            } catch (e) {
                print(name, "threw", e instanceof Error ? e.name : String(e));
            }
        }

        async function main(): Promise<void> {
            // A first request outside the calls, so that starting the server and the fetch of Node,
            // slow on a busy machine, is no call's ten seconds.
            await Promise.race([fetch(new URL("api/unknown/json", url)).then(r => r.text()), timeout()]);
            await call("json", () => ok(api.json()));
            await call("text", () => ok(api.text()));
            await call("emptyText", () => ok(api.emptyText()));
            await call("latin", () => ok(api.latin()));
            await call("file", () => ok(api.file()));
            await call("octets", () => ok(api.octets()));
            await call("none", () => api.none());
            await call("empty", () => ok(api.empty()));
            await call("null", () => ok(api.null()));
            await call("broken", () => ok(api.broken()));
            await call("raw", () => ok(api.raw()));
            await call("events", () => ok(api.events()));
            await call("head", () => ok(api.head()));
            await call("result", () => ok(api.result()));
            await call("created", () => ok(api.created()));
            await call("accepted", () => ok(api.accepted()));
            await call("refused", () => api.refused());
            await call("taken", () => api.taken());
            await call("made 0", () => api.made({ id: 0 }));
            await call("made 7", () => api.made({ id: 7 }));
            await call("touched", () => ok(api.touched()));
            await call("status", () => api.status());
            await call("startedEmpty", () => ok(api.startedEmpty()));
            await call("csv", () => ok(api.csv()));
            await call("html", () => ok(api.html()));

            // A file whose rest arrives after 30 seconds is handed out at once, unread.
            const started = Date.now();
            ++currentCall;
            const slow = await Promise.race([ok(api.slow()), timeout()]);
            const fast = Date.now() - started < 5_000;
            if (isFileResponse(slow)) {
                print("slow", fast, slow.size ?? null);
                await slow.stream().cancel();
            } else {
                print("slow", "no file", slow);
            }

            // A parsed JSON object with the members of a FileResponse is none.
            print("guard", isFileResponse(JSON.parse('{"fileName":"x","contentType":null,"size":1,"stream":1,"blob":1}')));
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e)).finally(() => node.process.exit(0));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task The_Client_Reads_An_Unknown_Body_By_Its_Content_Type_And_Lets_Go_Of_What_It_Does_Not_Read()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """json {"id":1,"name":"one"} true""",
                """text plain true""",
                """emptyText  true""",
                // The charset the Content-Type names (ISO-8859-1), printed as U+XXXX.
                """latin GrU+00FCU+00DFe true""",
                """file {"file":"report.pdf","type":"application/pdf","size":8,"bytes":[37,80,68,70,45,0,255,10]} true""",
                """octets {"file":null,"type":"application/octet-stream","size":3,"bytes":[1,2,3]} true""",
                // A 204 is the success too, with its status and no body (ADR 0040). An empty 200: no body.
                """none {"status":204} false""",
                """empty undefined true""",
                """null null true""",
                // JSON that does not parse on a success arm: as a typed success arm.
                """broken threw SyntaxError""",
                // A body without a Content-Type: the bytes, as a file.
                """raw {"file":null,"type":null,"size":null,"bytes":[1,2,3]} true""",
                // An event stream is not read, and let go of: the call returns.
                """events undefined true""",
                // HEAD has no body, whatever its headers say.
                """head undefined false""",
                """result {"id":2,"name":"two"} true""",
                """created {"id":3,"name":"three"} true""",
                """accepted {"id":4,"name":"four"} true""",
                // An error status with a value: the same reading.
                """refused {"status":400,"body":"no"} true""",
                """taken {"status":409,"body":{"file":null,"type":"application/pdf","size":null,"bytes":[37,80,68,70,45,0,255,10]}} true""",
                // typeof(void) for 404: declared without a body, answered with one: let go of.
                """made 0 {"status":404} true""",
                // A success status declared without a type: the untyped body (#321).
                """made 7 {"status":201,"body":{"id":7,"name":"made"}} true""",
                """touched {"id":5,"name":"touched"} true""",
                // The action answers 202: the success, with that status and no body (ADR 0040).
                """status {"status":202} true""",
                // Headers without a Content-Type, then no byte: no body, not an empty file.
                """startedEmpty undefined true""",
                // Any text type is text.
                """csv a,bU+000A1,2U+000A true""",
                """html <p>x</p> true""",
                // As for a typed file: no size for a body sent in chunks.
                "slow true null",
                "guard false",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}

/// <summary>
/// #267: an error status whose value nobody declares, next to a global body of that status
/// (<see cref="InlineBackends.UnknownBesideGlobal"/>). What arrives is read as an untyped body is.
/// </summary>
public sealed class UnknownBesideGlobalRoundTripTests
{
    private const string Script = """
        import { createRefusalsClient } from "./rest-client";
        import { isFileResponse } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const api = createRefusalsClient(createHttpAdapter({ baseUrl: url }));

        async function shown(value: unknown): Promise<unknown> {
            if (isFileResponse(value)) return { type: value.contentType, bytes: Array.from(new Uint8Array(await (await value.blob()).arrayBuffer())) };
            return value;
        }

        async function main(): Promise<void> {
            for (const call of [() => api.file(), () => api.text(), () => api.error()]) {
                const result = await call();
                console.log(JSON.stringify({ status: result.status, body: "body" in result ? await shown(result.body) : null }));
            }
        }

        main().catch((e: unknown) => console.log("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task Each_Body_Is_Read_By_Its_Content_Type()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.UnknownBesideGlobal));
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBesideGlobal, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """{"status":400,"body":{"type":"application/pdf","bytes":[37,80,68,70,0,255]}}""",
                """{"status":400,"body":"no"}""",
                """{"status":400,"body":{"code":"taken"}}""",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
