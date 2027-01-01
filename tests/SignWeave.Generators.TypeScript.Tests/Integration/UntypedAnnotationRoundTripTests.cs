using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #321 for the TypeScript client: a success annotation without a type on a result that declares
/// no body (<c>[ProducesResponseType(200)] IActionResult</c>) keeps the untyped body the action
/// had without it, read by its content type. The backend is
/// <see cref="InlineBackends.UntypedAnnotations"/>, hosted on a local port; what it answers is
/// pinned by <c>UntypedAnnotationRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class UntypedAnnotationRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.UntypedAnnotations)));

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void An_Untyped_Success_Annotation_Keeps_The_Untyped_Body()
    {
        Assert.Contains("item(options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | UnexpectedResponse>;", Client);
        Assert.Contains("accept(options?: RequestOptions): Promise<ApiResponseOptionalBody<202, unknown> | UnexpectedResponse>;", Client);
        Assert.Contains("create(options?: RequestOptions): Promise<ApiResponseOptionalBody<201, unknown> | UnexpectedResponse>;", Client);
        Assert.Contains("class(options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | UnexpectedResponse>;", Client);
        // Several statuses: each has the untyped body, 204 none.
        Assert.Contains("either(params: AnnotatedEitherParams, options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | ApiResponseOptionalBody<202, unknown> | UnexpectedResponse>;", Client);
        Assert.Contains("maybe(params: AnnotatedMaybeParams, options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | ApiResponseNoBody<204> | UnexpectedResponse>;", Client);
        // 204, typeof(void) and a status code alone have no body, as before.
        Assert.Contains("none(options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", Client);
        Assert.Contains("void(options?: RequestOptions): Promise<ApiResponseNoBody<200> | UnexpectedResponse>;", Client);
        Assert.Contains("status(options?: RequestOptions): Promise<ApiResponseNoBody<200> | UnexpectedResponse>;", Client);
    }

    private const string Script = """
        import { createAnnotatedClient } from "./rest-client";
        import { ok } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const api = createAnnotatedClient(createHttpAdapter({ baseUrl: url }));

        async function call(name: string, method: () => Promise<unknown>): Promise<void> {
            try {
                console.log(name, JSON.stringify(await method()) ?? "undefined");
            } catch (e) {
                console.log(name, "threw", e instanceof Error ? e.name : String(e));
            }
        }

        async function main(): Promise<void> {
            await call("item", () => api.item());
            await call("item ok", () => ok(api.item()));
            await call("text", () => api.text());
            await call("empty", () => api.empty());
            await call("none", () => api.none());
            await call("accept", () => api.accept());
            await call("create", () => api.create());
            await call("result", () => api.result());
            await call("class", () => api.class());
            for (const mode of [0, 1, 2, 3]) await call("either " + mode, () => api.either({ mode }));
            for (const id of [0, 9]) await call("maybe " + id, () => api.maybe({ id }));
            await call("find 9", () => api.find({ id: 9 }));
            await call("void", () => api.void());
            await call("status", () => api.status());
            await call("gone", () => api.gone());
        }

        main().catch((e: unknown) => console.log("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task The_Client_Reads_The_Body_Under_The_Declared_Status()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """item {"status":200,"body":{"id":1,"name":"one"}}""",
                """item ok {"id":1,"name":"one"}""",
                """text {"status":200,"body":"plain"}""",
                // Ok() without a value: the status, without a body.
                """empty {"status":200}""",
                """none {"status":204}""",
                """accept {"status":202,"body":{"id":2,"name":"two"}}""",
                """create {"status":201,"body":{"id":3,"name":"three"}}""",
                """result {"status":200,"body":{"id":4,"name":"four"}}""",
                """class {"status":200,"body":{"id":5,"name":"five"}}""",
                """either 0 {"status":200,"body":{"id":6,"name":"six"}}""",
                """either 1 {"status":202,"body":{"id":7,"name":"seven"}}""",
                // Accepted() and Ok() without a value.
                """either 2 {"status":202}""",
                """either 3 {"status":200}""",
                """maybe 0 {"status":204}""",
                """maybe 9 {"status":200,"body":{"id":9,"name":"maybe"}}""",
                """find 9 {"status":200,"body":{"id":9,"name":"found"}}""",
                // typeof(void) says there is no body, and a status code alone writes none: as before.
                """void {"status":200}""",
                """status {"status":200}""",
                // A 204 that only 200 is declared for: the catch-all arm, as before.
                """gone {"status":204,"body":"","unexpected":true}""",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private const string BodiesScript = """
        import { createBodiesClient } from "./rest-client";
        import { isFileResponse, ok } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        // Every response is kept: Node cancels the body of one that is garbage-collected unread, and the
        // server would count a stream that the client never let go of as stopped.
        const kept: Response[] = [];
        const api = createBodiesClient(createHttpAdapter({
            baseUrl: url,
            fetch: async (input, init) => {
                const response = await fetch(input, init);
                kept.push(response);
                return response;
            },
        }));
        const sleep = (ms: number): Promise<void> => new Promise<void>(resolve => setTimeout(resolve, ms));
        const timeout = (): Promise<string> => new Promise<string>(resolve => (setTimeout(() => resolve("timed out"), 10_000) as unknown as { unref(): void }).unref());

        /** How many endless bodies the server stopped writing because the client let go of them. */
        async function aborted(): Promise<number> {
            return Number(await (await fetch(url + "/api/bodies/aborted")).text());
        }

        async function shown(value: unknown): Promise<unknown> {
            if (!isFileResponse(value)) return value === undefined ? "undefined" : value;
            return { file: value.fileName ?? null, type: value.contentType, bytes: Array.from(new Uint8Array(await (await value.blob()).arrayBuffer())) };
        }

        async function call(name: string, method: () => Promise<unknown>): Promise<void> {
            try {
                console.log(name, JSON.stringify(await Promise.race([method().then(shown), timeout()])));
            } catch (e) {
                console.log(name, "threw", e instanceof Error ? e.name : String(e));
            }
        }

        /** Three calls of an endless body whose value nobody reads; then how many the server stopped, once that is the expected number. */
        async function endless(name: string, method: () => Promise<unknown>, cancel: boolean, expected: number): Promise<void> {
            const before = await aborted();
            const kinds: string[] = [];
            for (let i = 0; i < 3; i++) {
                const value = await Promise.race([method(), timeout()]);
                kinds.push(isFileResponse(value) ? "file" : String(value));
                if (cancel && isFileResponse(value)) await value.stream().cancel();
            }
            // None: a moment in which the server would have stopped one. Otherwise as long as a busy machine takes to notice.
            if (expected === 0) await sleep(1_500);
            for (let i = 0; i < 300 && (await aborted()) - before < expected; i++) await sleep(100);
            console.log(name, kinds.join(","), "stopped", (await aborted()) - before);
        }

        async function main(): Promise<void> {
            // A first request outside the calls, so that starting the server and the fetch of Node,
            // slow on a busy machine, is no call's ten seconds.
            await Promise.race([fetch(url + "/api/bodies/file").then(r => r.arrayBuffer()), timeout()]);
            await call("file", () => ok(api.file()));
            await call("plainFile", () => ok(api.plainFile()));
            await call("head", () => ok(api.head()));
            await call("problem", () => ok(api.problem200()));
            await call("emptyJson", () => ok(api.emptyJson()));
            await call("broken", () => ok(api.broken()));
            await call("plainBroken", () => ok(api.plainBroken()));
            // A file is the caller's: called only for its effect, it is not let go of; cancelled, it is.
            await endless("endless", () => ok(api.endless()), false, 0);
            await endless("plainEndless", () => ok(api.plainEndless()), false, 0);
            await endless("endless cancelled", () => ok(api.endless()), true, 3);
            // An event stream is not read, and let go of.
            await endless("events", () => ok(api.events()), false, 3);
        }

        main().catch((e: unknown) => console.log("failed:", e instanceof Error ? e.message : e))
            .finally(() => (globalThis as unknown as { process: { exit(code: number): never } }).process.exit(0));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task The_Untyped_Body_Under_An_Annotation_Is_Read_As_Without_One()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        var script = $"const url = \"{backend.BaseUrl!.TrimEnd('/')}\";\n" + BodiesScript;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """file {"file":"a.pdf","type":"application/pdf","bytes":[37,80,68,70,45,0,255,10]}""",
                """plainFile {"file":"a.pdf","type":"application/pdf","bytes":[37,80,68,70,45,0,255,10]}""",
                "head \"undefined\"",
                """problem {"title":"fine","status":200}""",
                "emptyJson \"undefined\"",
                // JSON that does not parse on a success arm throws, as without the annotation (#267).
                "broken threw SyntaxError",
                "plainBroken threw SyntaxError",
                "endless file,file,file stopped 0",
                "plainEndless file,file,file stopped 0",
                "endless cancelled file,file,file stopped 3",
                "events undefined,undefined,undefined stopped 3",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
