using SignWeave.Config;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #272: every operation's member has <c>url</c>, which gives the URL the call would request,
/// with nothing sent. The backend is hosted on a local port, and a script in Node calls each
/// operation through the shipped adapter and fetches what its <c>url</c> gives: both reach the
/// same action with the same values, and what the call refuses, <c>url</c> refuses with the same
/// error. A streaming operation has <c>url</c> only, and a fetch on it reads the events.
/// </summary>
public sealed class OperationUrlRoundTripTests
{
    private const string Backend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Shade { Light, Dark }
        public class Span { public int From { get; set; } public int To { get; set; } }
        public class Search
        {
            public string? Text { get; set; }
            public Shade? Shade { get; set; }
            public int[]? Ids { get; set; }
            public Span? Span { get; set; }
        }
        public class Needs { public List<int> Ids { get; init; } = null!; }
        public record Note(string Text);

        [ApiController, Route("api/Links")]
        public class LinksController : ControllerBase
        {
            [HttpGet("{id:int}/{name}")] public string[] Route(int id, string name) => [$"Route {id} {name}"];
            [HttpGet("files/{**path}")] public string[] Rest(string path) => [$"Rest {path}"];
            [HttpGet("opt/{part?}")] public string[] Optional(string? part) => [$"Optional {part ?? "-"}"];
            [HttpGet("query")]
            public string[] Query(string? text, int? count, bool? flag, Shade? shade, DateTime? at, DateOnly? day, Guid? key)
                => [$"Query {text ?? "-"} {count?.ToString() ?? "-"} {flag?.ToString() ?? "-"} {shade?.ToString() ?? "-"} {at?.ToUniversalTime().ToString("O") ?? "-"} {day?.ToString("O") ?? "-"} {key?.ToString() ?? "-"}"];
            [HttpGet("many")] public string[] Many([FromQuery] int[] ids, [FromQuery] Shade[] shades) => [$"Many {string.Join(",", ids)} {string.Join(",", shades)}"];
            [HttpGet("needed")] public string[] Needed([FromQuery, BindRequired] List<int> ids) => [$"Needed {string.Join(",", ids)}"];
            [HttpGet("needs")] public string[] NeedsAll([FromQuery] Needs needs) => [$"Needs {string.Join(",", needs.Ids)}"];
            [HttpGet("search")]
            public string[] Find([FromQuery] Search search)
                => [$"Find {search.Text ?? "-"} {search.Shade?.ToString() ?? "-"} {string.Join(",", search.Ids ?? [])} {search.Span?.From.ToString() ?? "-"}..{search.Span?.To.ToString() ?? "-"}"];
            [HttpPost("{id}/notes")] public string[] Send(int id, [FromQuery] string? tag, Note note) => [$"Send {id} {tag ?? "-"} {note.Text}"];

            /// <summary>Server-sent events: count of them, then the end.</summary>
            [HttpGet("events/{topic}"), Produces("text/event-stream")]
            public async Task Events(string topic, int count = 2)
            {
                Response.ContentType = "text/event-stream";
                for (var i = 0; i < count; i++)
                    await Response.WriteAsync($"data: {topic} {i}\n\n");
            }
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> LowercaseFiles = new(() => RecordedRequests.Generate(
        InlineBackend.Compile(Backend), new SignWeaveConfig { RouteOptions = new RouteOptions { LowercaseUrls = true } }));

    /// <summary>
    /// What both scripts share: <c>check</c> calls an operation, then fetches the address its
    /// <c>url</c> gives with the call's method (and its JSON body), and prints both answers, whether
    /// the call requested that very address, and the address behind the base URL.
    /// </summary>
    private const string Prelude = """
        import { createHttpAdapter } from "./runtime/http-client";

        const requested: string[] = [];
        const realFetch = globalThis.fetch;
        globalThis.fetch = (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            requested.push(input instanceof Request ? input.url : String(input));
            return realFetch(input, init);
        };
        const adapter = createHttpAdapter({ baseUrl: url });

        function describe(e: unknown): string {
            return e instanceof Error ? `${e.name}: ${e.message}` : String(e);
        }

        async function viaUrl(address: string, method: string, body: unknown): Promise<unknown> {
            const init: RequestInit = { method };
            if (body !== undefined) {
                init.body = JSON.stringify(body);
                init.headers = { "Content-Type": "application/json" };
            }
            const response = await realFetch(address, init);
            return response.status === 200 ? await response.json() : response.status;
        }

        async function check(name: string, call: () => Promise<unknown>, address: () => string, method = "GET", body?: unknown): Promise<void> {
            const before = requested.length;
            let called: string;
            try {
                called = JSON.stringify(await call());
            } catch (e) {
                called = describe(e);
            }
            let at = "";
            let fetched: string;
            try {
                at = address();
                fetched = JSON.stringify(await viaUrl(at, method, body));
            } catch (e) {
                fetched = describe(e);
            }
            const same = requested.length > before ? requested[before] === at : "nothing sent";
            console.log(`${name} | ${called === fetched ? "same" : `${called} <> ${fetched}`} | ${fetched} | ${same} | ${at.startsWith(url) ? at.slice(url.length) : at}`);
        }

        """;

    private const string Script = Prelude + """
        import { createLinksClient, type LinksClient } from "./rest-client";

        async function main(): Promise<void> {
            const links = createLinksClient(adapter);
            await check("route", () => links.route(7, "a b/c?d"), () => links.route.url(7, "a b/c?d"));
            await check("catch-all", () => links.rest("x/y z/a#b"), () => links.rest.url("x/y z/a#b"));
            await check("optional none", () => links.optional(null), () => links.optional.url(null));
            await check("optional", () => links.optional("p"), () => links.optional.url("p"));
            await check("query", () => links.query("t&u=v", 3, true, "Dark", "2024-05-01T10:00:00Z", "2024-05-01", "6f9619ff-8b86-d011-b42d-00cf4fc964ff"),
                () => links.query.url("t&u=v", 3, true, "Dark", "2024-05-01T10:00:00Z", "2024-05-01", "6f9619ff-8b86-d011-b42d-00cf4fc964ff"));
            await check("query none", () => links.query(null, null, null, null, null, null, null), () => links.query.url(null, null, null, null, null, null, null));
            await check("collections", () => links.many([1, 2], ["Light", "Dark"]), () => links.many.url([1, 2], ["Light", "Dark"]));
            await check("collections empty", () => links.many([], []), () => links.many.url([], []));
            await check("needed", () => links.needed([4, 5]), () => links.needed.url([4, 5]));
            await check("needed empty", () => links.needed([]), () => links.needed.url([]));
            await check("needs empty", () => links.needsAll({ Ids: [] }), () => links.needsAll.url({ Ids: [] }));
            await check("query object", () => links.find({ Text: "x", Shade: "Light", Ids: [1, 2], Span: { From: 1, To: 9 } }),
                () => links.find.url({ Text: "x", Shade: "Light", Ids: [1, 2], Span: { From: 1, To: 9 } }));
            await check("query object empty", () => links.find({}), () => links.find.url({}));
            await check("empty path value", () => links.route(7, ""), () => links.route.url(7, ""));
            await check("body", () => links.send(3, "t", { Text: "hi" }), () => links.send.url(3, "t"), "POST", { Text: "hi" });

            // A streaming operation: its url, and a fetch on it that reads the events.
            const events = links.events.url("news", 3);
            const response = await realFetch(events, { headers: { Accept: "text/event-stream" } });
            console.log(`events | ${events.slice(url.length)} | ${response.headers.get("content-type")} | ${JSON.stringify(await response.text())}`);
            // @ts-expect-error a streaming operation's member is not callable
            void (() => links.events("news"));
            // The interface a hand-written fake implements has no member for it.
            const narrow: LinksClient = links;
            // @ts-expect-error not on the narrow interface
            void narrow.events;
        }

        main().catch((e: unknown) => console.log("failed:", describe(e)));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task The_Url_Reaches_What_The_Call_Reaches()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """route | same | ["Route 7 a b%2Fc?d"] | true | /api/Links/7/a%20b%2Fc%3Fd""",
                """catch-all | same | ["Rest x/y z/a#b"] | true | /api/Links/files/x/y%20z/a%23b""",
                """optional none | same | ["Optional -"] | true | /api/Links/opt""",
                """optional | same | ["Optional p"] | true | /api/Links/opt/p""",
                """query | same | ["Query t&u=v 3 True Dark 2024-05-01T10:00:00.0000000Z 2024-05-01 6f9619ff-8b86-d011-b42d-00cf4fc964ff"] | true | /api/Links/query?text=t%26u%3Dv&count=3&flag=true&shade=Dark&at=2024-05-01T10%3A00%3A00Z&day=2024-05-01&key=6f9619ff-8b86-d011-b42d-00cf4fc964ff""",
                """query none | same | ["Query - - - - - - -"] | true | /api/Links/query""",
                """collections | same | ["Many 1,2 Light,Dark"] | true | /api/Links/many?ids=1&ids=2&shades=Light&shades=Dark""",
                """collections empty | same | ["Many  "] | true | /api/Links/many""",
                """needed | same | ["Needed 4,5"] | true | /api/Links/needed?ids=4&ids=5""",
                """needed empty | same | RangeError: The collection 'ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it. | nothing sent |""",
                """needs empty | same | RangeError: The collection 'Ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it. | nothing sent |""",
                """query object | same | ["Find x Light 1,2 1..9"] | true | /api/Links/search?Text=x&Shade=Light&Ids=1&Ids=2&Span.From=1&Span.To=9""",
                """query object empty | same | ["Find - -  -..-"] | true | /api/Links/search""",
                """empty path value | same | RangeError: The path value 'name' must not be empty. | nothing sent |""",
                """body | same | ["Send 3 t hi"] | true | /api/Links/3/notes?tag=t""",
                """events | /api/Links/events/news?count=3 | text/event-stream | "data: news 0\n\ndata: news 1\n\ndata: news 2\n\n" """.TrimEnd(),
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private const string LowercaseScript = Prelude + """
        import { createLinksClient } from "./rest-client";

        async function main(): Promise<void> {
            const links = createLinksClient(adapter);
            await check("lowercase", () => links.route(1, "A"), () => links.route.url(1, "A"));
            console.log(`lowercase events | ${links.events.url("N").slice(url.length)}`);
        }

        main().catch((e: unknown) => console.log("failed:", describe(e)));
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task The_Url_Of_Lowercase_Urls_Is_In_Lower_Case_Like_The_Call()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + LowercaseScript;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. LowercaseFiles.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """lowercase | same | ["Route 1 A"] | true | /api/links/1/A""",
                "lowercase events | /api/links/events/N",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// The base the url stands on: the base URL of the shipped adapter, with a path, relative or
    /// empty, as fetch is called with it; path and query alone for an adapter of one's own without
    /// <c>url</c>; what its <c>url</c> says where it has one, also behind the entry point's token.
    /// </summary>
    private const string BaseScript = """
        import { createBackendClient } from "./client";
        import { createLinksClient } from "./rest-client";
        import type { HttpAdapter } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        let requested = "";
        globalThis.fetch = async (input: RequestInfo | URL): Promise<Response> => {
            requested = input instanceof Request ? input.url : String(input);
            return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
        };

        function describe(e: unknown): string {
            return e instanceof Error ? `${e.name}: ${e.message}` : String(e);
        }

        async function show(name: string, adapter: HttpAdapter): Promise<void> {
            const links = createLinksClient(adapter);
            requested = "";
            let url: string;
            try {
                url = links.query.url("a b", 2, null, null, null, null, null);
            } catch (e) {
                url = describe(e);
            }
            let called = "";
            try {
                await links.query("a b", 2, null, null, null, null, null);
            } catch (e) {
                called = describe(e);
            }
            console.log(`${name} | ${url} | ${requested === "" ? called : requested === url ? "as requested" : requested}`);
        }

        const plain: HttpAdapter = { request: async () => new Response("[]", { status: 200 }) };
        const own: HttpAdapter = { ...plain, url: (path, query) => `https://own.test${path}#${JSON.stringify(query)}` };

        async function main(): Promise<void> {
            await show("absolute", createHttpAdapter({ baseUrl: "http://api.test" }));
            await show("with a path", createHttpAdapter({ baseUrl: "http://api.test/v1/" }));
            await show("relative", createHttpAdapter({ baseUrl: "/backend" }));
            await show("empty", createHttpAdapter({ baseUrl: "" }));
            await show("credentials", createHttpAdapter({ baseUrl: "http://user:secret@api.test" }));
            await show("credentials, protocol-relative", createHttpAdapter({ baseUrl: "//user@api.test/x" }));
            await show("password, protocol-relative", createHttpAdapter({ baseUrl: "//user:secret@api.test" }));
            await show("credentials, upper-case scheme", createHttpAdapter({ baseUrl: "HTTPS://user@api.test" }));
            await show("an @ in the path", createHttpAdapter({ baseUrl: "/team@home" }));
            await show("own without url", plain);
            await show("own with url", own);
            const entry = createBackendClient({ baseUrl: "http://entry.test/x", accessTokenFactory: () => "t" });
            console.log(`entry | ${entry.rest.links.route.url(1, "a")}`);
            const entryOwn = createBackendClient({ baseUrl: "http://entry.test", adapter: own, accessTokenFactory: () => "t" });
            console.log(`entry own | ${entryOwn.rest.links.route.url(1, "a")} | ${entryOwn.rest.links.events.url("n")}`);
            const entryPlain = createBackendClient({ baseUrl: "http://entry.test", adapter: plain, accessTokenFactory: () => "t" });
            console.log(`entry plain | ${entryPlain.rest.links.route.url(1, "a")}`);
        }

        main().catch((e: unknown) => console.log("failed:", describe(e)));
        """;

    /// <summary>Clients that exist side by side: each url and each call uses its own adapter.</summary>
    private const string SideBySideScript = """
        import { createBackendClient } from "./client";
        import { createLinksClient } from "./rest-client";
        import type { HttpAdapter } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const requested: string[] = [];
        globalThis.fetch = async (input: RequestInfo | URL): Promise<Response> => {
            requested.push(input instanceof Request ? input.url : String(input));
            return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
        };
        const sentByOwn: string[] = [];
        const own: HttpAdapter = {
            request: async (input) => {
                sentByOwn.push(input.path);
                return new Response("[]", { status: 200 });
            },
            url: (path) => `https://own.test${path}`,
        };

        async function main(): Promise<void> {
            const a = createLinksClient(createHttpAdapter({ baseUrl: "http://a.test" }));
            const b = createLinksClient(createHttpAdapter({ baseUrl: "http://b.test/v2" }));
            const c = createLinksClient(own);
            const d = createBackendClient({ baseUrl: "http://d.test" }).rest.links;
            console.log(a.route === b.route, a.events === b.events);
            for (const [name, client] of [["a", a], ["b", b], ["c", c], ["d", d]] as const) {
                await client.route(1, name);
                console.log(name, client.route.url(1, name), client.events.url(name));
            }
            console.log(requested.join(" "));
            console.log(sentByOwn.join(" "));
        }

        void main();
        """;

    [TypeScriptFact]
    public void Clients_Side_By_Side_Each_Keep_Their_Own_Base()
    {
        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", SideBySideScript)], "main.ts");

        Assert.Equal(
            [
                "false false",
                "a http://a.test/api/Links/1/a http://a.test/api/Links/events/a",
                "b http://b.test/v2/api/Links/1/b http://b.test/v2/api/Links/events/b",
                "c https://own.test/api/Links/1/c https://own.test/api/Links/events/c",
                "d http://d.test/api/Links/1/d http://d.test/api/Links/events/d",
                "http://a.test/api/Links/1/a http://b.test/v2/api/Links/1/b http://d.test/api/Links/1/d",
                "/api/Links/1/c",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [TypeScriptFact]
    public void The_Url_Stands_On_The_Base_Of_The_Adapter()
    {
        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", BaseScript)], "main.ts");

        Assert.Equal(
            [
                "absolute | http://api.test/api/Links/query?text=a+b&count=2 | as requested",
                "with a path | http://api.test/v1/api/Links/query?text=a+b&count=2 | as requested",
                "relative | /backend/api/Links/query?text=a+b&count=2 | as requested",
                "empty | /api/Links/query?text=a+b&count=2 | as requested",
                "credentials | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry. | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry.",
                "credentials, protocol-relative | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry. | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry.",
                "password, protocol-relative | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry. | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry.",
                "credentials, upper-case scheme | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry. | TypeError: The baseUrl has a user name or a password, which a URL that is requested must not carry.",
                "an @ in the path | /team@home/api/Links/query?text=a+b&count=2 | as requested",
                "own without url | /api/Links/query?text=a+b&count=2 |",
                """own with url | https://own.test/api/Links/query#{"text":"a b","count":"2"} |""",
                "entry | http://entry.test/x/api/Links/1/a",
                "entry own | https://own.test/api/Links/1/a#undefined | https://own.test/api/Links/events/n#{}",
                "entry plain | /api/Links/1/a",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
