using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #240: a <c>[FromHeader]</c> parameter is a member of the generated method's params object
/// (ADR 0044) and goes through <c>HttpRequest.headers</c> of the adapter contract. The requests are recorded
/// behind the shipped adapter, from a real <c>Request</c>, and sent to a hosted
/// <see cref="InlineBackends.Headers"/>; what the framework reads is pinned by
/// <c>HeaderBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class HeaderParameterRoundTripTests
{
    // The backend's enum is a number on the wire, which schema.ts declares as a `const enum`; the
    // compiler refuses that under erasableSyntaxOnly, which is not what these tests are about.
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Headers))
        .Select(file => new EmittedFile(file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")))
        .ToList());

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    private const string Script = """
        import { createHeadClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { Level } from "./schema";

        async function main(): Promise<void> {
            const head = createHeadClient(adapter);
            await head.named({ tenant: "acme" });
            await head.own({ tenantId: "acme" });
            await head.number({ n: 42 });
            await head.price({ price: 1.5 });
            await head.flag({ flag: true });
            await head.id({ id: "0f8fad5b-d9cb-469f-a165-70867728950e" });
            await head.date({ at: "2026-10-10T12:30:15.1234567Z" });
            await head.day({ day: "2026-10-10" });
            await head.lvl({ level: Level.High });
            await head.bytes({ data: "AQID" });
            await head.coded({ code: "abc" });
            await head.optional({ tenant: null, n: null });
            await head.optional({ tenant: "acme", n: 3 });
            await head.defaulted();
            await head.defaulted({ tenant: "acme", n: 7 });
            await head.texts({ tags: ["a", "b,c", " d "] });
            await head.texts({ tags: [] });
            await head.numbers({ ids: [1, 2] });
            await head.levels({ levels: [Level.High, Level.Low] });
            await head.etags({ etags: ['"a"', 'W/"b,c"'] });
            await head.typed({ Title: "t" });
            await head.length();
            await head.place({ Title: "t" }, { key: "k1", copies: 2 });
            await head.mixed(4, { Title: "t" }, { etag: '"v1"', note: "n", level: Level.High });
            await head.mixed(4, { Title: "t" }, { etag: null });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_The_Header_The_Binder_Reads()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} [{request.HeaderText}] → {await backend.SendAsync(request.Method, request.Url, request.Body, request.Headers)}");

        Assert.Equal(
            [
                "GET /api/h/named [x-tenant: acme] → 200 [\"Named acme\"]",
                "GET /api/h/own [tenantid: acme] → 200 [\"Own acme\"]",
                "GET /api/h/number [n: 42] → 200 [\"Number 42\"]",
                "GET /api/h/price [price: 1.5] → 200 [\"Price 1.5\"]",
                "GET /api/h/flag [flag: true] → 200 [\"Flag True\"]",
                "GET /api/h/guid [id: 0f8fad5b-d9cb-469f-a165-70867728950e] → 200 [\"Id 0f8fad5b-d9cb-469f-a165-70867728950e\"]",
                "GET /api/h/date [at: 2026-10-10T12:30:15.1234567Z] → 200 [\"Date 2026-10-10T12:30:15.1234567Z\"]",
                "GET /api/h/day [day: 2026-10-10] → 200 [\"Day 2026-10-10\"]",
                // TypeScript holds an integer enum by its number, which the binder reads.
                "GET /api/h/level [level: 1] → 200 [\"Lvl High\"]",
                "GET /api/h/bytes [data: AQID] → 200 [\"Bytes 1-2-3\"]",
                "GET /api/h/code [code: abc] → 200 [\"Coded abc\"]",
                // A header without a value is not sent.
                "GET /api/h/optional [] → 200 [\"Optional null null\"]",
                "GET /api/h/optional [n: 3, tenant: acme] → 200 [\"Optional acme 3\"]",
                "GET /api/h/defaulted [] → 200 [\"Defaulted none 5\"]",
                "GET /api/h/defaulted [n: 7, tenant: acme] → 200 [\"Defaulted acme 7\"]",
                // A collection is one comma-separated line; quotes keep a comma and outer space in an element.
                "GET /api/h/texts [tags: a, \"b,c\", \" d \"] → 200 [\"Texts a|b,c| d \"]",
                "GET /api/h/texts [] → 200 [\"Texts \"]",
                "GET /api/h/numbers [ids: 1, 2] → 200 [\"Numbers 1|2\"]",
                "GET /api/h/levels [levels: 1, 0] → 200 [\"Levels High|Low\"]",
                // Entity tags keep their quotes on the way; the binder takes them off a plain quoted element.
                "GET /api/h/etags [if-none-match: \"a\", W/\"b,c\"] → 200 [\"Etags a|W/\\\"b,c\\\"\"]",
                // A header the client sets itself, and a name that is none, are no parameters.
                // (The test sends the recorded body itself, with its own content type.)
                "POST /api/h/typed [] → 200 [\"Typed application/json; charset=utf-8 t\"]",
                "GET /api/h/length [] → 200 [\"Length null null\"]",
                "POST /api/h/place?copies=2 [idempotency-key: k1] → 200 [\"Place k1 t 2\"]",
                "PUT /api/h/mixed/4?note=n [if-match: \"v1\", level: 1] → 200 [\"Mixed 4 \\\"v1\\\" t High n\"]",
                "PUT /api/h/mixed/4 [] → 200 [\"Mixed 4 null t Low null\"]",
            ],
            answers);
    }

    [Fact]
    public void A_Header_Parameter_Is_A_Member_Of_The_Params_Object_Next_To_The_Query_Values()
    {
        Assert.Contains("place(body: Draft, params: HeadPlaceParams, options?: RequestOptions)", Client);
        Assert.Contains("/** The query and header values client.rest.head.place takes. */\nexport interface HeadPlaceParams {\n    key: string;\n    copies?: number | undefined;\n}\n", Client);
        Assert.Contains("mixed(id: number, body: Draft, params: HeadMixedParams, options?: RequestOptions)", Client);
        Assert.Contains("export interface HeadMixedParams {\n    etag: string | null;\n    level?: Level | undefined;\n    note?: string | null | undefined;\n}\n", Client);
        // Header values alone are in the object too, and it may be left out where each of them may.
        Assert.Contains("defaulted(params?: HeadDefaultedParams, options?: RequestOptions)", Client);
        Assert.Contains("/** The header values client.rest.head.defaulted takes. */\nexport interface HeadDefaultedParams {\n    tenant?: string | undefined;\n    n?: number | undefined;\n}\n", Client);
        // An object under [FromHeader] is no parameter.
        Assert.Contains("object(options?: RequestOptions)", Client);
    }

    /// <summary>What a header cannot carry is refused before the adapter is called, with the parameter's name.</summary>
    [TypeScriptFact]
    public void A_Value_No_Header_Carries_Is_Refused_Before_The_Request()
    {
        const string Refusals = """
            import { createHeadClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            let sent = 0;
            const adapter: HttpAdapter = {
                request() {
                    sent++;
                    return Promise.resolve(new Response("[]", { headers: { "content-type": "application/json" } }));
                },
            };
            const head = createHeadClient(adapter);

            async function refused(call: () => Promise<unknown>): Promise<void> {
                try {
                    await call();
                    console.log("sent");
                } catch (error) {
                    console.log(error instanceof RangeError ? `RangeError: ${error.message}` : `other: ${String(error)}`);
                }
            }

            async function main(): Promise<void> {
                await refused(() => head.named({ tenant: "a\nb" }));
                await refused(() => head.named({ tenant: "a\rb" }));
                await refused(() => head.named({ tenant: "a\0b" }));
                await refused(() => head.named({ tenant: "grün" }));
                await refused(() => head.texts({ tags: ["a\"b", "c"] }));
                await refused(() => head.texts({ tags: ["\"a\"b"] }));
                await refused(() => head.texts({ tags: ["W/\"a"] }));
                console.log(`requests: ${sent}`);
            }

            void main();
            """;

        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Refusals)], "main.ts");

        Assert.Equal(
            [
                "RangeError: The header value 'tenant' has a character no header carries: only printable ASCII characters, spaces and tabs are sent.",
                "RangeError: The header value 'tenant' has a character no header carries: only printable ASCII characters, spaces and tabs are sent.",
                "RangeError: The header value 'tenant' has a character no header carries: only printable ASCII characters, spaces and tabs are sent.",
                "RangeError: The header value 'tenant' has a character no header carries: only printable ASCII characters, spaces and tabs are sent.",
                "RangeError: An element of the header value 'tags' has a quote (\") that is not the quoting of the whole element.",
                "RangeError: An element of the header value 'tags' has a quote (\") that is not the quoting of the whole element.",
                "RangeError: An element of the header value 'tags' has a quote (\") that is not the quoting of the whole element.",
                "requests: 0",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// A browser drops a forbidden request header without a word. The method asks the platform's
    /// own <c>Request</c> whether the header stays, and refuses the call where it does not.
    /// </summary>
    [TypeScriptFact]
    public void A_Header_The_Platform_Drops_Is_Refused_Before_The_Request()
    {
        const string Backend = """
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("api/f")]
            public class ForbidController : ControllerBase
            {
                [HttpGet("cookie")] public string[] Cookie([FromHeader] string cookie) => [cookie];
                [HttpGet("proxy")] public string[] Proxy([FromHeader(Name = "Proxy-Authorization")] string proxy) => [proxy];
                [HttpGet("fine")] public string[] Fine([FromHeader(Name = "X-Fine")] string fine) => [fine];
            }
            """;
        // Node keeps every header. A browser's Request is stood in for by one that drops the
        // forbidden names, as the Fetch standard says.
        const string Script = """
            import { createForbidClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            const sent: string[] = [];
            const adapter: HttpAdapter = {
                request(input) {
                    sent.push(JSON.stringify(input.headers ?? {}));
                    return Promise.resolve(new Response("[]", { headers: { "content-type": "application/json" } }));
                },
            };
            const forbid = createForbidClient(adapter);

            async function attempt(call: () => Promise<unknown>): Promise<void> {
                try {
                    await call();
                    console.log(`sent ${sent[sent.length - 1]}`);
                } catch (error) {
                    console.log(error instanceof RangeError ? `RangeError: ${error.message}` : `other: ${String(error)}`);
                }
            }

            async function main(): Promise<void> {
                // Node keeps the header.
                await attempt(() => forbid.cookie({ cookie: "a=1" }));

                const NodeRequest = globalThis.Request;
                class BrowserRequest extends NodeRequest {
                    constructor(input: RequestInfo | URL, init?: RequestInit) {
                        super(input, init);
                        for (const name of ["cookie", "proxy-authorization"]) this.headers.delete(name);
                    }
                }
                globalThis.Request = BrowserRequest;
                await attempt(() => forbid.cookie({ cookie: "a=1" }));
                await attempt(() => forbid.proxy({ proxy: "p" }));
                await attempt(() => forbid.fine({ fine: "x" }));
                // Left out, the browser's own header is what the server reads.
                await attempt(() => forbid.cookie());
            }

            void main();
            """;
        var compilation = InlineBackend.Compile(Backend);
        var files = RecordedRequests.Generate(compilation);

        var output = TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script)], "main.ts");

        Assert.Equal(
            [
                "sent {\"cookie\":\"a=1\"}",
                "RangeError: The header 'cookie' of the parameter 'cookie' cannot be set on a request here: the platform refuses or drops it.",
                "RangeError: The header 'Proxy-Authorization' of the parameter 'proxy' cannot be set on a request here: the platform refuses or drops it.",
                "sent {\"X-Fine\":\"x\"}",
                "sent {}",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>A header of the request wins over one of the same name from the adapter's <c>headers()</c>.</summary>
    [TypeScriptFact]
    public void The_Parameters_Header_Wins_Over_The_Adapters()
    {
        const string Script = """
            import { createHeadClient } from "./rest-client";
            import { createHttpAdapter } from "./runtime/http-client";

            globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
                const request = new Request(input, init);
                console.log(`${request.headers.get("x-tenant")} ${request.headers.get("authorization")}`);
                return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
            };

            const adapter = createHttpAdapter({ baseUrl: "http://localhost", headers: () => ({ "x-tenant": "fallback", Authorization: "Bearer t" }) });

            async function main(): Promise<void> {
                await createHeadClient(adapter).named({ tenant: "acme" });
            }

            void main();
            """;

        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script)], "main.ts");

        Assert.Equal("acme Bearer t", output.Trim());
    }
}
