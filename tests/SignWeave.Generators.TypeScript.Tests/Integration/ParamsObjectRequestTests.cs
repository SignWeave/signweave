using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #413, ADR 0044: a method takes its query and header values as one object, and for the same
/// values the request is byte for byte the one a client sent that took them by position.
/// </summary>
/// <remarks>
/// <c>Snapshots/ParamsObject/requests.verified.txt</c> was recorded with the generator from before
/// the change, that of the commit "feat: the problem and the validation errors of every error
/// (#404)", with the same calls written by position. It is no output that follows the generator:
/// a difference is a changed request, so do not accept one with
/// <c>SIGNWEAVE_UPDATE_SNAPSHOTS</c> without a decision that requests change.
/// </remarks>
public sealed class ParamsObjectRequestTests
{
    /// <summary>Every kind of value a call has, on operations of every shape.</summary>
    internal const string Backend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public enum Shade { Light, [JsonStringEnumMemberName("dark-side")] Dark }

        public sealed record Draft(string Title);

        public sealed class Filter
        {
            public string? Text { get; set; }
            public int? Page { get; set; }
        }

        [ApiController, Route("api/orders")]
        public sealed class OrdersController : ControllerBase
        {
            [HttpGet] public string[] List(int page = 1, int pageSize = 25, bool? managed = null, string? search = null) => [];

            [HttpGet("{id:guid}/moves")]
            public string[] Moves(Guid id, DateTimeOffset? from = null, DateOnly? day = null, TimeOnly? time = null, TimeSpan? within = null, string? cursor = null, decimal? min = null) => [];

            [HttpGet("needed")] public string[] Needed(string term, int count, bool flag, string? note) => [];

            [HttpGet("lists")] public string[] Lists([FromQuery] int[] ids, [FromQuery] List<string> tags, [FromQuery] Shade[]? shades = null) => [];
            [HttpGet("must")] public string[] Must([FromQuery, BindRequired] List<int> ids) => [];

            [HttpGet("labels")] public string[] Labels([FromQuery] Dictionary<string, int> labels, string? q = null) => [];
            [HttpGet("must-labels")] public string[] MustLabels([FromQuery, BindRequired] Dictionary<string, string> labels) => [];

            [HttpGet("shaded")] public string[] Shaded(Shade shade, Shade? other = null, [FromQuery] byte[]? data = null, [FromQuery] Uri? link = null) => [];
            [HttpGet("named")] public string[] Named([FromQuery(Name = "x-key")] string? key = null, [FromQuery(Name = "$top")] int? top = null) => [];
            [HttpGet("words")] public string[] Words(string? @default = null, string? @class = null, string? options = null, string? @params = null) => [];

            [HttpPost]
            public string[] Create([FromBody] Draft draft, bool dryRun = false, [FromHeader(Name = "Idempotency-Key")] string? key = null) => [];

            [HttpPut("{id}")]
            public string[] Update(int id, [FromBody] Draft draft, [FromHeader(Name = "If-Match")] string etag, string? note = null, [FromHeader] int level = 0, [FromHeader(Name = "X-Tags")] string[]? tags = null) => [];

            [HttpPost("{id}/files")]
            public string[] Upload(int id, IFormFile file, [FromForm] string? title, bool overwrite = false, [FromHeader(Name = "X-Checksum")] string? checksum = null) => [];

            [HttpGet("search")] public string[] Search([FromQuery] Filter filter, int? take = null) => [];
            [HttpGet("report/{year?}")] public string[] Report(int? year = null, string? format = null, [FromHeader(Name = "X-Currency")] string? currency = null) => [];
            [HttpGet("tenant")] public string[] Tenant([FromHeader(Name = "X-Tenant")] string? tenant = null) => [];

            [HttpGet("stamped")]
            public string[] Stamped([FromHeader] DateTimeOffset at, [FromHeader(Name = "X-Shade")] Shade shade, [FromHeader(Name = "X-Ids")] int[] ids, [FromHeader(Name = "X-Day")] DateOnly? day = null, [FromHeader(Name = "X-Flag")] bool? flag = null) => [];

            // Optional values of every kind next to each other, and next to one that is needed.
            [HttpGet("find/{area?}")] public string[] Find(string? area = null, [FromQuery] Filter? filter = null, string? sort = null) => [];
            [HttpGet("pick/{area?}")] public string[] Pick(string term, string? area = null, [FromQuery] Filter? filter = null) => [];
            [HttpGet("tail/{part?}")] public string[] Tail([FromHeader(Name = "X-Key")] string key, string? part = null, int? take = null) => [];

            // The value is read from the query and fills the placeholder as well (#209).
            [HttpGet("by/{id}")] public string[] By([ModelBinder(Name = "id")] int orderId) => [];

            [HttpGet("one/{id}")] public string[] Get(int id) => [];
        }

        // Without [ApiController] an object that names no source is sent as form fields (#230).
        [Route("plain")]
        public sealed class PlainController : Controller
        {
            [HttpPost("edit/{id}")] public string[] Edit(int id, Filter filter, string? note, [FromHeader(Name = "X-Tenant")] string? tenant = null) => [];
        }
        """;

    internal static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    /// <summary>
    /// Prints a line per call: what the adapter is handed, with every key of the query, and what
    /// the shipped adapter gives to <c>fetch</c>, the URL as the text it is.
    /// </summary>
    private const string Prelude = """
        import { createOrdersClient, createPlainClient } from "./rest-client";
        import type { HttpAdapter } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        function text(body: unknown): string {
            if (body instanceof FormData) {
                const parts: string[] = [];
                body.forEach((value, key) => parts.push(`${key}=${typeof value === "string" ? JSON.stringify(value) : `file ${value.name} ${value.size}`}`));
                return `form(${parts.join(", ")})`;
            }
            return body === undefined ? "-" : String(body);
        }

        let line = "";
        globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            line += ` | fetch ${init?.method} ${String(input)} ${JSON.stringify(Object.entries(init?.headers ?? {}))}`;
            return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
        };
        const shipped = createHttpAdapter({ baseUrl: "/base" });
        const adapter: HttpAdapter = {
            ...shipped,
            request(input) {
                const query = input.query === undefined ? "-" : JSON.stringify(Object.entries(input.query).map(([key, value]) => [key, value === undefined ? "undefined" : value]));
                line += `${input.method} ${input.path} | query ${query} | headers ${JSON.stringify(input.headers ?? "-")} | body ${text(input.body)} | signal ${input.signal !== undefined}`;
                return shipped.request(input);
            },
        };

        async function call(name: string, send: () => Promise<unknown>): Promise<void> {
            line = "";
            try {
                await send();
            } catch (e) {
                line += e instanceof Error ? `${e.name}: ${e.message}` : String(e);
            }
            // Only ASCII is printed, so the output reads the same whatever the console's encoding is.
            console.log(`${name}: ${line}`.replace(/[^\x20-\x7e]/g, (c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, "0")}`));
        }

        const orders = createOrdersClient(adapter);
        const plain = createPlainClient(adapter);
        const id = "0f8fad5b-d9cb-469f-a165-70867728950e";
        const signal = new AbortController().signal;

        """;

    private const string Calls = """
        async function main(): Promise<void> {
            await call("nothing", () => orders.list());
            await call("undefined", () => orders.list({ page: undefined, pageSize: undefined, managed: undefined, search: undefined }));
            await call("options only", () => orders.list(undefined, { signal }));
            await call("some", () => orders.list({ page: 1, pageSize: 25, managed: true }));
            await call("falsy", () => orders.list({ page: 0, pageSize: 0, managed: false, search: "" }));
            await call("null", () => orders.list({ page: 2, managed: null, search: null }));
            await call("late", () => orders.list({ search: "a b&c=d/ü+" }));

            await call("dates", () => orders.moves(id, { from: "2026-10-10T12:30:15.1234567+02:00", day: "2026-10-10", time: "09:05:00", within: "1.02:03:04", cursor: "x", min: 1.5 }));
            await call("dates null", () => orders.moves(id, { from: null, day: null, time: null, within: null, cursor: null, min: null }));
            await call("dates none", () => orders.moves(id, {}));
            await call("dates options", () => orders.moves(id, { cursor: "c" }, { signal }));

            await call("needed", () => orders.needed({ term: "t", count: 0, flag: false, note: null }));
            await call("needed empty", () => orders.needed({ term: "", count: -1, flag: true, note: "" }));

            await call("lists", () => orders.lists({ ids: [3, 1, 0], tags: ["a,b", "", "c d"], shades: ["dark-side", "Light"] }));
            await call("lists empty", () => orders.lists({ ids: [], tags: [], shades: [] }));
            await call("lists none", () => orders.lists({ ids: [1], tags: ["x"] }));
            await call("lists null", () => orders.lists({ ids: [1], tags: ["x"], shades: null }));
            await call("must", () => orders.must({ ids: [4, 5] }));
            await call("must empty", () => orders.must({ ids: [] }));

            await call("labels", () => orders.labels({ labels: { a: 1, "b c": 0 }, q: "q" }));
            await call("labels empty", () => orders.labels({ labels: {} }));
            await call("must labels", () => orders.mustLabels({ labels: { k: "" } }));
            await call("must labels empty", () => orders.mustLabels({ labels: {} }));

            await call("shaded", () => orders.shaded({ shade: "dark-side", other: "Light", data: "AQID", link: "https://example.com/a?b=c" }));
            await call("shaded none", () => orders.shaded({ shade: "Light" }));
            await call("named", () => orders.named({ key: "k", top: 0 }));
            await call("words", () => orders.words({ default: "d", class: "c", options: "o", params: "p" }));
            await call("words options", () => orders.words({ default: "d" }, { signal }));

            await call("create", () => orders.create({ Title: "t" }, { dryRun: true, key: "k1" }));
            await call("create none", () => orders.create({ Title: "t" }));
            await call("create header only", () => orders.create({ Title: "t" }, { key: "k1" }, { signal }));
            await call("create falsy", () => orders.create({ Title: "" }, { dryRun: false, key: "" }));

            await call("update", () => orders.update(7, { Title: "t" }, { etag: '"v1"', note: "n", level: 3, tags: ["a", "b,c"] }));
            await call("update least", () => orders.update(0, { Title: "t" }, { etag: '"v1"' }));
            await call("update falsy", () => orders.update(7, { Title: "t" }, { etag: "", note: "", level: 0, tags: [] }));
            await call("update refused", () => orders.update(7, { Title: "t" }, { etag: "a\nb" }));

            const file = new File(["abc"], "a.txt");
            await call("upload", () => orders.upload(3, { file, title: "t" }, { overwrite: true, checksum: "sum" }));
            await call("upload none", () => orders.upload(3, { file }));
            await call("upload options", () => orders.upload(3, { file, title: null }, undefined, { signal }));

            await call("search", () => orders.search({ Text: "x", Page: 0 }, { take: 5 }));
            await call("search none", () => orders.search({}));
            await call("report", () => orders.report(2026, { format: "pdf", currency: "EUR" }));
            await call("report none", () => orders.report());
            await call("report query", () => orders.report(undefined, { format: "pdf" }));
            await call("report header", () => orders.report(null, { format: null, currency: "EUR" }));
            await call("tenant", () => orders.tenant({ tenant: "acme" }));
            await call("tenant none", () => orders.tenant());
            await call("tenant null", () => orders.tenant({ tenant: null }));
            await call("stamped", () => orders.stamped({ at: "2026-10-10T12:30:15Z", shade: "dark-side", ids: [1, 2], day: "2026-10-10", flag: false }));
            await call("stamped least", () => orders.stamped({ at: "2026-10-10T12:30:15Z", shade: "Light", ids: [] }));
            await call("find", () => orders.find("a", { Text: "x" }, { sort: "s" }));
            await call("find none", () => orders.find());
            await call("find sort", () => orders.find(undefined, undefined, { sort: "s" }));
            await call("pick", () => orders.pick({ term: "t" }, "a", { Page: 2 }));
            await call("pick least", () => orders.pick({ term: "t" }));
            await call("tail", () => orders.tail({ key: "k", take: 0 }, "p"));
            await call("tail least", () => orders.tail({ key: "k" }));
            await call("tail take", () => orders.tail({ key: "k", take: 3 }));
            await call("by", () => orders.by({ orderId: 7 }));
            await call("get", () => orders.get(7, { signal }));

            await call("plain", () => plain.edit(5, { Text: "t", Page: 2 }, { note: "n", tenant: "acme" }));
            await call("plain none", () => plain.edit(5, {}, { note: null }));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Request_Is_The_One_A_Call_By_Position_Sent()
    {
        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Prelude + Calls)], "main.ts");

        await Snapshots.MatchTextAsync("ParamsObject", "requests", output);
    }
}
