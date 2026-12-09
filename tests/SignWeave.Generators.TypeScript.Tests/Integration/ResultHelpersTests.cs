using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #292: every method returns a result, and the runtime has the helpers that take it apart:
/// <c>ok</c> (the success body, or an <c>ApiError</c>), <c>expectStatus</c> (the arms of the statuses
/// named, or an <c>ApiError</c>) and <c>isErrorOf</c>. What the types let a caller write and what
/// they refuse is checked with the compiler, what the helpers return and throw against a hosted
/// backend (<see cref="InlineBackends.ResultHelpers"/>).
/// </summary>
public sealed class ResultHelpersTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.ResultHelpers)));

    private static string Client => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Theory]
    [InlineData("one(options?: RequestOptions): Promise<ApiResponse<200, Item> | UnexpectedResponse>;")]
    [InlineData("gone(options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;")]
    [InlineData("forms(id: number, options?: RequestOptions): Promise<ApiResponseWithKind<200, \"Shelf\", Shelf> | ApiResponseWithKind<200, \"Crate\", Crate> | UnexpectedResponse>;")]
    [InlineData("find(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<404, Missing> | UnexpectedResponse>;")]
    [InlineData("download(options?: RequestOptions): Promise<ApiResponse<200, FileResponse> | UnexpectedResponse>;")]
    [InlineData("unknown(options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;")]
    [InlineData("untyped(code: number, options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | ApiResponseOptionalBody<404, Missing> | UnexpectedResponse>;")]
    [InlineData("bare(code: number, options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;")]
    // A typed action keeps the statuses it declares.
    [InlineData("status(code: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<404, Missing> | UnexpectedResponse>;")]
    public void Every_Method_Returns_A_Result_Named_By_The_Runtimes_Arms(string signature)
        => Assert.Contains("    " + signature, Client, StringComparison.Ordinal);

    [Fact]
    public void No_Method_Throws_For_A_Status()
    {
        // A body that breaks the declared shape (a success arm without its body) is still a SyntaxError.
        Assert.DoesNotContain("ApiError", Client, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Entry_Point_Exports_The_Helpers_And_The_Arms()
    {
        var entry = Files.Value.Single(f => f.RelativePath == "client.ts").Contents;

        Assert.Contains("export { ApiError, expectStatus, handled, isErrorOf, isHandled, ok } from \"./runtime/http-adapter\";", entry, StringComparison.Ordinal);
        Assert.Contains("export type { ResponseContext } from \"./runtime/http-client\";", entry, StringComparison.Ordinal);
        Assert.Contains("    ApiResponseWithKind,\n", entry, StringComparison.Ordinal);
        Assert.Contains("    SuccessStatus,\n", entry, StringComparison.Ordinal);
        Assert.Contains("    UnexpectedResponse,\n} from \"./runtime/http-adapter\";", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Untyped_Success_Takes_Every_2xx_Status_The_Other_Arms_Leave()
    {
        // ADR 0040: the declared 404 keeps its case; every 2xx is the success, with the status that
        // arrived; any other status is the catch-all arm.
        Assert.Contains(
            "        case 404: { const __body = await tryReadJson<Missing>(response); return __body === undefined ? { status: 404 } : { status: 404, body: __body }; }\n"
            + "        default: if (isSuccessStatus(response.status)) { const __body = await untypedBody(response, false); return __body === undefined ? { status: response.status } : { status: response.status, body: __body }; } return readUnexpected(response);\n",
            Client,
            StringComparison.Ordinal);
    }

    /// <summary>What a caller writes, under the strictest settings: each line holds only if the types are as the comment says.</summary>
    private const string Compiles = """
        import { ApiError, expectStatus, isErrorOf, ok } from "./client";
        import type { ApiResponse, ApiResponseOptionalBody, ResponseOf, SuccessStatus, UnexpectedResponse } from "./client";
        import type { AnyApiResponse, FileResponse, SuccessBody } from "./runtime/http-adapter";
        import type { Crate, Item, Missing, Shelf } from "./schema";
        import { createHelpersClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createHelpersClient(adapter);

        /** Fails to compile unless A and B are the same type. */
        type Same<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        const same = <A, B>(proof: Same<A, B>): void => void proof;

        export async function inference(): Promise<void> {
            // ok(): the success body, with no type argument at the call site.
            const one = await ok(api.one());
            same<Item, typeof one>(true);
            const gone = await ok(api.gone());
            same<undefined, typeof gone>(true);
            const forms = await ok(api.forms(1));
            same<Shelf | Crate, typeof forms>(true);
            const found = await ok(api.find(1));
            same<Item, typeof found>(true);
            const file = await ok(api.download());
            same<FileResponse, typeof file>(true);
            const unknownBody = await ok(api.unknown());
            same<unknown, typeof unknownBody>(true);
            same<Item, SuccessBody<ResponseOf<typeof api.find>>>(true);

            // ok() as a query function.
            const query = { queryFn: () => ok(api.find(1)) };
            same<Promise<Item>, ReturnType<typeof query.queryFn>>(true);

            // expectStatus(): the arms of the statuses named.
            const r = await expectStatus(api.find(2), 200, 404);
            same<ApiResponse<200, Item> | ApiResponseOptionalBody<404, Missing>, typeof r>(true);
            if (r.status === 404) {
                const code: string | undefined = r.body?.code;
                void code;
            } else {
                const name: string = r.body.name;
                void name;
            }
            const k = await expectStatus(api.forms(1), 200);
            switch (k.kind) {
                case "Shelf": { const label: string = k.body.label; void label; break; }
                case "Crate": { const count: number = k.body.count; void count; break; }
            }
        }

        export async function narrowing(): Promise<void> {
            // A result narrows as the inline arms did.
            const r = await api.find(1);
            if (r.unexpected) {
                const text: string = r.body;
                const json: unknown = r.json;
                void text; void json;
            } else if (r.status === 404) {
                const missing: Missing | undefined = r.body;
                void missing;
            } else {
                const item: Item = r.body;
                void item;
            }
            const f = await api.forms(2);
            if (!f.unexpected) {
                if (f.kind === "Crate") { const count: number = f.body.count; void count; }
            }
            // Arms built by hand, as before.
            const built: ResponseOf<typeof api.find>[] = [
                { status: 200, body: { id: 1, name: "x" } },
                { status: 404 },
                { status: 404, body: { code: "c" } },
                { status: 500, body: "text", unexpected: true },
            ];
            const unexpected: UnexpectedResponse = { status: 502, body: "" , unexpected: true };
            void built; void unexpected;
        }

        export async function untypedSuccess(): Promise<void> {
            // ADR 0040: every 2xx is the success of an untyped action, and the declared 404 still narrows.
            const r = await api.untyped(204);
            if (r.unexpected) {
                const text: string = r.body;
                void text;
            } else if (r.status === 404) {
                const missing: Missing | undefined = r.body;
                void missing;
            } else {
                const status: SuccessStatus = r.status;
                const body: unknown = r.body;
                void status; void body;
            }
            if (!r.unexpected && r.status === 202) same<ApiResponseOptionalBody<SuccessStatus, unknown>, typeof r>(true);
            const value = await ok(api.untyped(200));
            same<unknown, typeof value>(true);
            // expectStatus() takes any 2xx status for it, and the declared ones.
            const e = await expectStatus(api.untyped(204), 204, 404);
            same<ApiResponseOptionalBody<SuccessStatus, unknown> | ApiResponseOptionalBody<404, Missing>, typeof e>(true);
            const only404 = await expectStatus(api.untyped(404), 404);
            same<ApiResponseOptionalBody<404, Missing>, typeof only404>(true);
            const bare = await expectStatus(api.bare(201), 200, 201);
            same<ApiResponseOptionalBody<SuccessStatus, unknown>, typeof bare>(true);
            // Built by hand, with any 2xx status.
            const built: ResponseOf<typeof api.untyped>[] = [{ status: 202 }, { status: 299, body: "x" }, { status: 404 }];
            void built;
        }

        declare function logRecord(value: Record<string, unknown>): void;

        export async function indexSignatures(): Promise<void> {
            // A result goes where an index signature is asked for, as the arms written out did.
            logRecord(await api.find(1));
            logRecord(await api.gone());
            const indexed: { [key: string]: unknown } = await api.forms(1);
            void indexed;
        }

        export async function errors(): Promise<void> {
            try {
                await ok(api.find(2));
            } catch (error) {
                if (error instanceof ApiError) {
                    // Without the operation: every arm, typed as any arm, not as any.
                    same<AnyApiResponse, typeof error.response>(true);
                    const status: number = error.status;
                    const body: unknown = error.response.body;
                    if (error.response.unexpected) { const text: string = error.response.body; void text; }
                    void status; void body;
                }
                if (isErrorOf<typeof api.find>(error)) {
                    const response = error.response;
                    if (!response.unexpected && response.status === 404) {
                        const code: string | undefined = response.body?.code;
                        void code;
                    }
                }
            }
            const made = new ApiError({ status: 500, body: "x", unexpected: true });
            const asError: Error = made;
            void asError;
        }
        """;

    [TypeScriptFact]
    public void A_Caller_Gets_The_Types_Without_Type_Arguments_And_Narrows_As_Before()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("recorder.ts", RecordedRequests.Recorder), ("usage.ts", Compiles)]);

    /// <summary>A stand-in for the expect of Vitest, Jest or Playwright, without the dependency.</summary>
    private const string TestFramework = """
        export declare function expect(actual: unknown): { toBe(expected: unknown): void };
        """;

    /// <summary>A test file that imports the expect of its test framework next to the helpers.</summary>
    private const string TestFile = """
        import { expect } from "./test-framework";
        import { expectStatus, ok } from "./client";
        import { createHelpersClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createHelpersClient(adapter);

        export async function finds(): Promise<void> {
            expect((await ok(api.find(1))).name).toBe("one");
            expect((await expectStatus(api.find(2), 200, 404)).status).toBe(404);
        }
        """;

    [TypeScriptFact]
    public void A_Test_File_Imports_The_Helpers_Next_To_The_Expect_Of_Its_Test_Framework()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("recorder.ts", RecordedRequests.Recorder), ("test-framework.ts", TestFramework), ("test.ts", TestFile)]);

    /// <summary>What must not compile, each in a program of its own, with the error the compiler gives.</summary>
    public static TheoryData<string, string, string> Refused => new()
    {
        // A status the operation does not declare.
        { "undeclared-status", "void expectStatus(api.find(1), 200, 500);", "TS2345" },
        { "unexpected-status-only", "void expectStatus(api.one(), 404);", "TS2345" },
        // The body of an arm that has none.
        { "no-body", "void api.gone().then((r) => { if (!r.unexpected) void r.body; });", "TS2339" },
        { "no-body-expectStatus", "void expectStatus(api.gone(), 204).then((r) => void r.body);", "TS2339" },
        // The body of one arm read as another's.
        { "wrong-arm", "void expectStatus(api.find(1), 404).then((r) => { const item: Item | undefined = r.body; void item; });", "TS2322" },
        // A promise that is no result.
        { "no-result", "void ok(Promise.resolve(42));", "TS2345" },
        // expectStatus() without a status, which would always throw.
        { "no-status", "void expectStatus(api.find(1));", "TS2555" },
        // A body of no declared type read as a string.
        { "unknown-body", "void ok(api.unknown()).then((v) => { const s: string = v; void s; });", "TS2322" },
        // An untyped action (ADR 0040): an error status it does not declare, and a status that is no 2xx.
        { "untyped-undeclared-error", "void expectStatus(api.bare(1), 404);", "TS2345" },
        { "untyped-no-2xx", "void expectStatus(api.untyped(1), 300);", "TS2345" },
        // A 2xx status is no number: an arm built with 300 is not the success.
        { "untyped-built-300", "const r: Awaited<ReturnType<typeof api.untyped>> = { status: 300 }; void r;", "TS2322" },
    };

    [TypeScriptFact]
    public void What_The_Types_Refuse_Does_Not_Compile()
    {
        var generated = Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("recorder.ts", RecordedRequests.Recorder)).ToList();
        const string Head = """
            import { expectStatus, ok } from "./client";
            import type { Item } from "./schema";
            import { createHelpersClient } from "./rest-client";
            import { adapter } from "./recorder";

            const api = createHelpersClient(adapter);
            void expectStatus; void ok; void api;
            export type I = Item;

            """;
        var folders = new List<(string, string)>();
        foreach (var row in Refused)
        {
            var (name, line) = ((string)row[0], (string)row[1]);
            folders.AddRange(generated.Select(f => ($"{name}/{f.Item1}", f.Item2)));
            folders.Add(($"{name}/case.ts", Head + line + "\n"));
        }
        // A control: the same program without a refused line compiles.
        folders.AddRange(generated.Select(f => ($"control/{f.Item1}", f.Item2)));
        folders.Add(("control/case.ts", Head));

        var failing = TypeScriptCheck.FailingFolders(folders);

        Assert.DoesNotContain("control", failing.Keys);
        foreach (var row in Refused)
        {
            var (name, code) = ((string)row[0], (string)row[2]);
            Assert.True(failing.TryGetValue(name, out var errors), $"{name} compiled");
            Assert.StartsWith("case.ts: " + code + " ", errors, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Two generated clients in one program, each with its own copy of the runtime: an ApiError of
    /// one is an ApiError for the other, by its mark, and a class derived from ApiError keeps the
    /// usual test of its prototype chain.
    /// </summary>
    private const string TwoCopies = """
        import { ApiError as ErrorOfA, isErrorOf as isErrorOfA } from "./a/client";
        import { ApiError as ErrorOfB, ok as okOfB } from "./b/client";
        import { createHelpersClient as createOfB } from "./b/rest-client";
        import type { AnyApiResponse, HttpAdapter, HttpResponse } from "./b/runtime/http-adapter";

        const notFound: HttpAdapter = {
            async request() {
                return {
                    status: 404,
                    headers: { get: (name: string) => (name.toLowerCase() === "content-type" ? "application/json" : null) },
                    text: async () => '{"code":"missing"}',
                    blob: async () => new Blob(),
                    clone(this: HttpResponse): HttpResponse { return this; },
                };
            },
        };

        // A class derived from ApiError names the arms it holds: the constructor is generic.
        class Derived extends ErrorOfA<AnyApiResponse> {}

        async function main(): Promise<void> {
            try {
                await okOfB(createOfB(notFound).find(2));
            } catch (error) {
                console.log(JSON.stringify({
                    sameClass: ErrorOfA === (ErrorOfB as unknown),
                    ofB: error instanceof ErrorOfB,
                    ofA: error instanceof ErrorOfA,
                    guardOfA: isErrorOfA<ReturnType<typeof createOfB>["find"]>(error),
                    derived: error instanceof Derived,
                    plainError: new Error("x") instanceof ErrorOfA,
                    plainObject: ({ status: 404 }) instanceof ErrorOfA,
                    derivedOwn: new Derived({ status: 500, body: "", unexpected: true }) instanceof Derived,
                }));
            }
        }

        void main();
        """;

    [TypeScriptFact]
    public void An_ApiError_Of_Another_Copy_Of_The_Runtime_Is_An_ApiError()
    {
        var copies = Files.Value.SelectMany(f => new[] { ("a/" + f.RelativePath, f.Contents), ("b/" + f.RelativePath, f.Contents) });

        var output = TypeScriptCheck.Run([.. copies, ("main.ts", TwoCopies)], "main.ts").Trim();

        Assert.Equal(
            """{"sameClass":false,"ofB":true,"ofA":true,"guardOfA":true,"derived":false,"plainError":false,"plainObject":false,"derivedOwn":true}""",
            output);
    }

    /// <summary>
    /// Each call through ok() and expectStatus(): what it resolves to, or the ApiError it throws with
    /// its response. The recording run answers every call alike, so nothing may end the script.
    /// </summary>
    private const string Script = """
        import { ApiError, expectStatus, ok } from "./client";
        import { isFileResponse } from "./runtime/http-adapter";
        import { createHelpersClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createHelpersClient(adapter);

        async function show(name: string, call: () => Promise<unknown>): Promise<void> {
            try {
                const value = await call();
                const resolved = isFileResponse(value) ? { file: value.fileName ?? null, contentType: value.contentType } : value === undefined ? "undefined" : value;
                console.log("RESULT " + JSON.stringify({ name, resolved }));
            } catch (error) {
                if (error instanceof ApiError)
                    console.log("RESULT " + JSON.stringify({ name, threw: error.name, message: error.message, status: error.status, isError: error instanceof Error, response: error.response }));
                else console.log("RESULT " + JSON.stringify({ name, other: String(error) }));
            }
        }

        async function main(): Promise<void> {
            await show("one", () => ok(api.one()));
            await show("gone", () => ok(api.gone()));
            await show("shelf", () => ok(api.forms(1)));
            await show("crate", () => ok(api.forms(2)));
            await show("found", () => ok(api.find(1)));
            await show("missing", () => ok(api.find(2)));
            await show("expectStatus-missing", () => expectStatus(api.find(2), 200, 404));
            await show("expectStatus-kind", () => expectStatus(api.forms(1), 200));
            await show("expectStatus-other", () => expectStatus(api.find(1), 404));
            await show("teapot", () => ok(api.status(418)));
            await show("accepted", () => ok(api.status(202)));
            // A status the operation does not declare is thrown by expectStatus() whatever is named; in
            // JavaScript a caller can name it, the types cannot.
            await show("expectStatus-undeclared", () => expectStatus(api.status(202), 200, 404));
            await show("expectStatus-named-undeclared", () => expectStatus(api.status(202), ...([202] as unknown as [404])));
            await show("file", () => ok(api.download()));
            await show("unknown", () => ok(api.unknown()));
            // An untyped action (ADR 0040): every 2xx is the success, with the status that arrived.
            await show("untyped-200", () => ok(api.untyped(200)));
            await show("untyped-201", () => ok(api.untyped(201)));
            await show("untyped-202", () => ok(api.untyped(202)));
            await show("untyped-204", () => ok(api.untyped(204)));
            await show("untyped-404", () => ok(api.untyped(404)));
            await show("bare-404", () => ok(api.bare(404)));
            await show("expectStatus-untyped-200", () => expectStatus(api.untyped(200), 200, 404));
            await show("expectStatus-untyped-201", () => expectStatus(api.untyped(201), 200, 201));
            await show("expectStatus-untyped-202", () => expectStatus(api.untyped(202), 202));
            await show("expectStatus-untyped-204", () => expectStatus(api.untyped(204), 204));
            await show("expectStatus-untyped-204-not-named", () => expectStatus(api.untyped(204), 200, 404));
            await show("expectStatus-untyped-404", () => expectStatus(api.untyped(404), 404));
            await show("expectStatus-bare-202", () => expectStatus(api.bare(202), 202));
            await show("expectStatus-bare-404", () => expectStatus(api.bare(404), 200));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Ok_And_Expect_Resolve_To_The_Success_And_Throw_The_Arm_For_The_Rest()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultHelpers);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        // The trace id of a problem differs from call to call.
        var lines = results.Select(r => System.Text.RegularExpressions.Regex.Replace(r.GetRawText(), "00-[0-9a-f]{32}-[0-9a-f]{16}-0[0-9a-f]", "TRACE")).ToList();
        Assert.Equal(
            [
                // One success form: its body.
                """{"name":"one","resolved":{"id":1,"name":"one"}}""",
                // A 204: undefined.
                """{"name":"gone","resolved":"undefined"}""",
                // Several success forms with a kind: the body of the form that arrived.
                """{"name":"shelf","resolved":{"label":"top"}}""",
                """{"name":"crate","resolved":{"count":3}}""",
                // A declared error arm with a typed body: thrown, with the arm and its typed body.
                """{"name":"found","resolved":{"id":1,"name":"one"}}""",
                """{"name":"missing","threw":"ApiError","message":"HTTP 404","status":404,"isError":true,"response":{"status":404,"body":{"code":"missing"}}}""",
                // expectStatus() lets the named statuses through as arms, with the kind of a form.
                """{"name":"expectStatus-missing","resolved":{"status":404,"body":{"code":"missing"}}}""",
                """{"name":"expectStatus-kind","resolved":{"status":200,"kind":"Shelf","body":{"label":"top"}}}""",
                """{"name":"expectStatus-other","threw":"ApiError","message":"HTTP 200","status":200,"isError":true,"response":{"status":200,"body":{"id":1,"name":"one"}}}""",
                // A status nobody declares: the catch-all arm, with the text and its JSON.
                """{"name":"teapot","threw":"ApiError","message":"HTTP 418","status":418,"isError":true,"response":{"status":418,"body":"{\"status\":418,\"traceId\":\"TRACE\"}","json":{"status":418,"traceId":"TRACE"},"unexpected":true}}""",
                // A 2xx that a typed action does not declare is thrown too.
                """{"name":"accepted","threw":"ApiError","message":"HTTP 202","status":202,"isError":true,"response":{"status":202,"body":"","unexpected":true}}""",
                // expectStatus() throws the catch-all arm, also where its status is named.
                """{"name":"expectStatus-undeclared","threw":"ApiError","message":"HTTP 202","status":202,"isError":true,"response":{"status":202,"body":"","unexpected":true}}""",
                """{"name":"expectStatus-named-undeclared","threw":"ApiError","message":"HTTP 202","status":202,"isError":true,"response":{"status":202,"body":"","unexpected":true}}""",
                // A file: the FileResponse (the replayed answer has no Content-Disposition, so no name).
                """{"name":"file","resolved":{"file":null,"contentType":"application/octet-stream"}}""",
                // A body of no declared type: as its content type says.
                """{"name":"unknown","resolved":{"a":1}}""",
                // An untyped action: each 2xx is the success, its body read by its content type.
                """{"name":"untyped-200","resolved":{"id":1,"name":"one"}}""",
                """{"name":"untyped-201","resolved":{"id":3,"name":"three"}}""",
                """{"name":"untyped-202","resolved":{"id":2,"name":"two"}}""",
                """{"name":"untyped-204","resolved":"undefined"}""",
                // Its declared 404 is thrown with its typed arm, an undeclared one as the catch-all arm.
                """{"name":"untyped-404","threw":"ApiError","message":"HTTP 404","status":404,"isError":true,"response":{"status":404,"body":{"code":"missing"}}}""",
                """{"name":"bare-404","threw":"ApiError","message":"HTTP 404","status":404,"isError":true,"response":{"status":404,"body":"{\"code\":\"missing\"}","json":{"code":"missing"},"unexpected":true}}""",
                // expectStatus() lets through only the statuses named, the 2xx of the success too.
                """{"name":"expectStatus-untyped-200","resolved":{"status":200,"body":{"id":1,"name":"one"}}}""",
                """{"name":"expectStatus-untyped-201","resolved":{"status":201,"body":{"id":3,"name":"three"}}}""",
                """{"name":"expectStatus-untyped-202","resolved":{"status":202,"body":{"id":2,"name":"two"}}}""",
                """{"name":"expectStatus-untyped-204","resolved":{"status":204}}""",
                """{"name":"expectStatus-untyped-204-not-named","threw":"ApiError","message":"HTTP 204","status":204,"isError":true,"response":{"status":204}}""",
                """{"name":"expectStatus-untyped-404","resolved":{"status":404,"body":{"code":"missing"}}}""",
                """{"name":"expectStatus-bare-202","resolved":{"status":202,"body":{"id":2,"name":"two"}}}""",
                """{"name":"expectStatus-bare-404","threw":"ApiError","message":"HTTP 404","status":404,"isError":true,"response":{"status":404,"body":"{\"code\":\"missing\"}","json":{"code":"missing"},"unexpected":true}}""",
            ],
            lines);
    }
}
