using System.Text.RegularExpressions;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #413, ADR 0044: a method takes its plain query values and its header values as one object. The
/// shape of the methods and of <c>url()</c>, the types of the objects and what they accept, and
/// what the object is for: a changed backend does not shift the values of a call.
/// The requests are pinned by <see cref="ParamsObjectRequestTests"/>, whose backend this uses.
/// </summary>
public sealed class ParamsObjectTests
{
    private static string Client => File("rest-client.ts");

    private static string File(string path) => ParamsObjectRequestTests.Files.Value.Single(f => f.RelativePath == path).Contents;

    private static IEnumerable<(string, string)> With(string script, IReadOnlyList<EmittedFile>? files = null)
        => [.. (files ?? ParamsObjectRequestTests.Files.Value).Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", script)];

    [Theory]
    // Without a route value: the object is the first parameter, required where a member is.
    [InlineData("list(params?: OrdersListParams, options?: RequestOptions)")]
    [InlineData("needed(params: OrdersNeededParams, options?: RequestOptions)")]
    // One value is in an object as several are, a dictionary and a header value too.
    [InlineData("must(params: OrdersMustParams, options?: RequestOptions)")]
    [InlineData("mustLabels(params: OrdersMustLabelsParams, options?: RequestOptions)")]
    [InlineData("tenant(params?: OrdersTenantParams, options?: RequestOptions)")]
    // A value that is read from the query and fills a placeholder is a query value.
    [InlineData("by(params: OrdersByParams, options?: RequestOptions)")]
    // Behind the required route value, and behind the body or the form.
    [InlineData("moves(id: string, params?: OrdersMovesParams, options?: RequestOptions)")]
    [InlineData("create(body: Draft, params?: OrdersCreateParams, options?: RequestOptions)")]
    [InlineData("update(id: number, body: Draft, params: OrdersUpdateParams, options?: RequestOptions)")]
    [InlineData("upload(id: number, form: { file: Blob; title?: string | null | undefined }, params?: OrdersUploadParams, options?: RequestOptions)")]
    // A query object is a parameter of its own, before the values, also where it is sent as a form.
    [InlineData("search(filter: Filter, params?: OrdersSearchParams, options?: RequestOptions)")]
    [InlineData("edit(id: number, filter: Filter, params: PlainEditParams, options?: RequestOptions)")]
    // An optional object is behind the optional route value and the optional query object, a required one before them.
    [InlineData("report(year?: number | null, params?: OrdersReportParams, options?: RequestOptions)")]
    [InlineData("find(area?: string | null, filter?: Filter | null, params?: OrdersFindParams, options?: RequestOptions)")]
    [InlineData("pick(params: OrdersPickParams, area?: string | null, filter?: Filter | null, options?: RequestOptions)")]
    [InlineData("tail(params: OrdersTailParams, part?: string | null, options?: RequestOptions)")]
    // Without such a value there is no object.
    [InlineData("get(id: number, options?: RequestOptions)")]
    public void The_Values_Are_One_Parameter_Of_The_Method(string signature)
    {
        Assert.Contains("    " + signature + ": Promise<", Client, StringComparison.Ordinal);
        Assert.Contains("        async " + signature + ": Promise<", Client, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("list", "params?: OrdersListParams")]
    [InlineData("needed", "params: OrdersNeededParams")]
    [InlineData("moves", "id: string, params?: OrdersMovesParams")]
    [InlineData("search", "filter: Filter, params?: OrdersSearchParams")]
    [InlineData("pick", "params: OrdersPickParams, area?: string | null, filter?: Filter | null")]
    // The body, the form and the header values are no part of the URL.
    [InlineData("create", "params?: Omit<OrdersCreateParams, \"key\">")]
    [InlineData("upload", "id: number, params?: Omit<OrdersUploadParams, \"checksum\">")]
    // The one value the method needs is a header: url() needs none, and its order is the method's.
    [InlineData("update", "id: number, params?: Omit<OrdersUpdateParams, \"etag\" | \"level\" | \"tags\">")]
    [InlineData("tail", "params?: Omit<OrdersTailParams, \"key\">, part?: string | null")]
    // Header values alone leave nothing of the object.
    [InlineData("tenant", "")]
    [InlineData("stamped", "")]
    public void Url_Takes_What_The_Method_Takes_Without_The_Header_Values(string method, string parameters)
        => Assert.Contains($"    {method}: OrdersClient[\"{method}\"] & {{ url({parameters}): string }};", Client, StringComparison.Ordinal);

    [Fact]
    public void A_Type_Has_A_Member_Per_Value_In_The_Order_And_With_The_Names_Of_The_Action()
    {
        Assert.Contains("""
            /** The query values client.rest.orders.words takes. */
            export interface OrdersWordsParams {
                default?: string | null | undefined;
                class?: string | null | undefined;
                options?: string | null | undefined;
                params?: string | null | undefined;
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal), Client, StringComparison.Ordinal);
        Assert.Contains("""
            /** The query and header values client.rest.orders.update takes. */
            export interface OrdersUpdateParams {
                etag: string;
                note?: string | null | undefined;
                level?: number | undefined;
                tags?: string[] | null | undefined;
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal), Client, StringComparison.Ordinal);
        Assert.Contains("""
            /** The header values client.rest.orders.tenant takes. */
            export interface OrdersTenantParams {
                tenant?: string | null | undefined;
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal), Client, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Entry_Point_Exports_Every_Type()
    {
        var declared = Regex.Matches(Client, @"^export interface (\w+Params) \{", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        var export = Regex.Match(File("client.ts"), @"export type \{\n((?:    \w+,\n)+)\} from ""\./rest-client"";");

        Assert.Equal(22, declared.Count);
        Assert.Equal(declared.Order(StringComparer.Ordinal), export.Groups[1].Value.Split([',', '\n', ' '], StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
    }

    /// <summary>What a caller may write, and what is refused: a <c>@ts-expect-error</c> on a line that compiles fails the check.</summary>
    private const string Consumer = """
        import { createBackendClient, type OrdersListParams, type OrdersUpdateParams } from "./client";
        import type { RequestOptions } from "./runtime/http-adapter";

        const { orders, plain } = createBackendClient({ baseUrl: "" }).rest;
        declare const maybe: string | undefined;
        declare const nullable: string | null | undefined;
        declare const options: RequestOptions;
        declare const id: string;

        export function accepted(): void {
            void orders.list();
            void orders.list({});
            void orders.list(undefined, options);
            // A member that may be left out takes undefined as a parameter does, whatever exactOptionalPropertyTypes is.
            void orders.list({ page: undefined, search: maybe, managed: null });
            void orders.list({ search: nullable }, options);
            void orders.moves(id, { from: nullable, min: undefined });
            void orders.find(undefined, null, { sort: "s" });
            void orders.needed({ term: "t", count: 1, flag: true, note: null });
            void orders.words({ default: "d", class: "c", options: "o", params: "p" }, { signal: new AbortController().signal });
            void plain.edit(1, {}, { note: null });

            // The type has a name of its own, to build an object before the call.
            const params: OrdersListParams = { page: 1 };
            params.page = 2;
            void orders.list({ ...params, search: "x" });

            // One object for the call and for url(), which leaves the header values out.
            const update: OrdersUpdateParams = { etag: "v1", note: "n" };
            void orders.update(7, { Title: "t" }, update);
            const url: string = orders.update.url(7, update);
            void url;
        }

        export function refused(): void {
            // @ts-expect-error a value the server needs: the object is required
            void orders.needed();
            // @ts-expect-error and so is each member that is needed, also one that may be null
            void orders.needed({ term: "t", count: 1, flag: true });
            // @ts-expect-error undefined is no value for it
            void orders.needed({ term: undefined, count: 1, flag: true, note: null });
            // @ts-expect-error null only where the server has a null
            void orders.list({ page: null });
            // @ts-expect-error no value of the action
            void orders.list({ pages: 1 });
            // @ts-expect-error a value by position
            void orders.list(1);
            // @ts-expect-error the options are the parameter behind the object
            void orders.list({ signal: new AbortController().signal });
            // @ts-expect-error also as a variable
            void orders.list(options);
            // @ts-expect-error a header value has no place in a URL
            void orders.update.url(7, { etag: "v1" });
            // @ts-expect-error a route value is no member
            void orders.moves({ id });
        }
        """;

    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Objects_Type_Check_With_And_Without_ExactOptionalPropertyTypes(bool exact)
        => TypeScriptCheck.AssertTypeChecks(With(Consumer), $$"""{ "exactOptionalPropertyTypes": {{(exact ? "true" : "false")}} }""");

    [ESLintFact]
    public void The_Output_Passes_ESLint()
        => TypeScriptCheck.AssertPassesESLint(ParamsObjectRequestTests.Files.Value.Select(f => (f.RelativePath, f.Contents)));

    [TypeScriptFact]
    public void Url_Gives_The_Address_The_Call_Requests()
    {
        const string Script = """
            import { createOrdersClient, createPlainClient } from "./rest-client";
            import { createHttpAdapter } from "./runtime/http-client";

            let requested = "";
            globalThis.fetch = async (input: RequestInfo | URL): Promise<Response> => {
                requested = String(input);
                return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
            };
            const adapter = createHttpAdapter({ baseUrl: "/base" });
            const orders = createOrdersClient(adapter);
            const plain = createPlainClient(adapter);
            const id = "0f8fad5b-d9cb-469f-a165-70867728950e";

            async function same(send: Promise<unknown>, url: string): Promise<void> {
                await send;
                console.log(`${requested === url ? "same" : `call ${requested}, url`} ${url}`);
            }

            async function main(): Promise<void> {
                await same(orders.list(), orders.list.url());
                const list = { page: 2, managed: false, search: "a b&c" };
                await same(orders.list(list), orders.list.url(list));
                const moves = { from: "2026-10-10T12:30:15+02:00", min: 1.5, cursor: null };
                await same(orders.moves(id, moves), orders.moves.url(id, moves));
                const lists = { ids: [3, 1], tags: ["a,b"], shades: ["dark-side" as const] };
                await same(orders.lists(lists), orders.lists.url(lists));
                const labels = { labels: { a: 1, "b c": 0 }, q: "q" };
                await same(orders.labels(labels), orders.labels.url(labels));
                await same(orders.search({ Text: "x" }, { take: 5 }), orders.search.url({ Text: "x" }, { take: 5 }));
                await same(orders.pick({ term: "t" }, "a", { Page: 2 }), orders.pick.url({ term: "t" }, "a", { Page: 2 }));
                await same(orders.find(undefined, undefined, { sort: "s" }), orders.find.url(undefined, undefined, { sort: "s" }));
                await same(orders.by({ orderId: 7 }), orders.by.url({ orderId: 7 }));
                // With header values: the same object gives the address without them.
                const update = { etag: "v1", note: "n", level: 3 };
                await same(orders.update(7, { Title: "t" }, update), orders.update.url(7, update));
                const create = { dryRun: true, key: "k" };
                await same(orders.create({ Title: "t" }, create), orders.create.url(create));
                const tail = { key: "k", take: 3 };
                await same(orders.tail(tail, "p"), orders.tail.url(tail, "p"));
                await same(orders.report(2026, { format: "pdf", currency: "EUR" }), orders.report.url(2026, { format: "pdf" }));
                await same(orders.tenant({ tenant: "acme" }), orders.tenant.url());
                await same(plain.edit(5, { Text: "x" }, { note: "n", tenant: "acme" }), plain.edit.url(5, { note: "n" }));
            }

            void main();
            """;

        var output = TypeScriptCheck.Run([.. ParamsObjectRequestTests.Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script)], "main.ts");

        Assert.Equal(
            [
                "same /base/api/orders",
                "same /base/api/orders?page=2&managed=false&search=a+b%26c",
                "same /base/api/orders/0f8fad5b-d9cb-469f-a165-70867728950e/moves?from=2026-10-10T12%3A30%3A15%2B02%3A00&min=1.5",
                "same /base/api/orders/lists?ids=3&ids=1&tags=a%2Cb&shades=Dark",
                "same /base/api/orders/labels?labels%5B0%5D.Key=a&labels%5B0%5D.Value=1&labels%5B1%5D.Key=b+c&labels%5B1%5D.Value=0&q=q",
                "same /base/api/orders/search?Text=x&take=5",
                "same /base/api/orders/pick/a?term=t&Page=2",
                "same /base/api/orders/find?sort=s",
                "same /base/api/orders/by/7?id=7",
                "same /base/api/orders/7?note=n",
                "same /base/api/orders?dryRun=true",
                "same /base/api/orders/tail/p?take=3",
                "same /base/api/orders/report/2026?format=pdf",
                "same /base/api/orders/tenant",
                "same /base/plain/edit/5?note=n",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>The backend of the reason, with the parameters of its one action.</summary>
    private static IReadOnlyList<EmittedFile> Shipments(string parameters)
        => RecordedRequests.Generate(InlineBackend.Compile($$"""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("api/customers")]
            public sealed class ShipmentsController : ControllerBase
            {
                [HttpGet("{customerId}/shipments")]
                public string[] List({{parameters}}) => [];
            }
            """));

    private const string Shipped = "int customerId, string? status = null, string? carrier = null";

    /// <summary>
    /// The one side of the reason: the backend puts an optional parameter before the others. The
    /// call compiles as it did, and says the same.
    /// </summary>
    [TypeScriptFact]
    public void An_Optional_Parameter_Inserted_In_The_Backend_Leaves_A_Call_As_It_Was()
    {
        const string Call = """
            import { createShipmentsClient } from "./rest-client";
            import { adapter } from "./recorder";

            async function main(): Promise<void> {
                await createShipmentsClient(adapter).list(7, { status: "open", carrier: "north" });
            }

            void main();
            """;

        var before = RecordedRequests.Record(Shipments(Shipped), Call);
        var after = RecordedRequests.Record(Shipments("int customerId, string? country = null, string? status = null, string? carrier = null"), Call);

        Assert.Equal("/api/customers/7/shipments?status=open&carrier=north", Assert.Single(before).Url);
        Assert.Equal(before.Select(r => r.Url), after.Select(r => r.Url));
    }

    /// <summary>The other side: a parameter the backend renames or removes is an error where a call names it.</summary>
    [TypeScriptFact]
    public void A_Parameter_Renamed_Or_Removed_In_The_Backend_Is_A_Compile_Error()
    {
        const string Call = """
            import { createShipmentsClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            export const open = (adapter: HttpAdapter) => createShipmentsClient(adapter).list(7, { status: "open" });
            """;
        (string Folder, string Parameters)[] versions =
        [
            ("shipped", Shipped),
            ("inserted", "int customerId, string? country = null, string? status = null, string? carrier = null"),
            ("renamed", "int customerId, string? state = null, string? carrier = null"),
            ("removed", "int customerId, string? carrier = null"),
        ];

        var failing = TypeScriptCheck.FailingFolders(versions.SelectMany(version => Shipments(version.Parameters)
            .Select(f => ($"{version.Folder}/{f.RelativePath}", f.Contents))
            .Append(($"{version.Folder}/call.ts", Call))));

        Assert.Equal(["removed", "renamed"], failing.Keys.Order(StringComparer.Ordinal));
        Assert.All(failing.Values, error => Assert.Contains("'status' does not exist in type 'ShipmentsListParams'", error, StringComparison.Ordinal));
    }

    /// <summary>Actions whose calls from before the object the compiler does not find, all of them.</summary>
    private const string UnnoticedBackend = """
        using System.Text.Json;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Draft(string Title);

        [ApiController, Route("api/notes")]
        public sealed class NotesController : ControllerBase
        {
            [HttpGet("long")] public string[] Long(int? length = null) => [];
            [HttpGet("labelled")] public string[] Labelled([FromQuery] Dictionary<string, string>? labels = null, int page = 1) => [];
            [HttpGet("paged")] public string[] Paged(int page = 1, [FromQuery] Dictionary<string, string>? labels = null) => [];
            [HttpPost("draft")] public string[] Save(Draft draft, [FromQuery] Dictionary<string, string>? labels = null) => [];
            [HttpPost("import")] public string[] ImportDocument([FromBody] JsonElement content, string title) => [];
            [HttpPost("text")] public string[] Text([FromBody] string content, string title) => [];
        }
        """;

    /// <summary>
    /// The calls written by position that compile against the object and mean something else.
    /// The migration guide, the changelog and ADR 0044 name them, so a caller can look for them:
    /// this keeps the list true, and a <c>@ts-expect-error</c> marks what the compiler does find
    /// next to them.
    /// </summary>
    private const string Unnoticed = """
        import { createNotesClient } from "./rest-client";
        import { adapter } from "./recorder";

        const notes = createNotesClient(adapter);
        const labels: Record<string, string> = { color: "red" };
        const content = { title: "Of the content", text: "Milk" };

        async function main(): Promise<void> {
            // An optional value called length: a text and an array have one.
            await notes.long("open");
            await notes.long(["a", "b"]);

            // A dictionary in a variable in the place of the object, or of the options: its type
            // has no members TypeScript could miss there.
            await notes.labelled(labels);
            await notes.paged(undefined, labels);
            await notes.save({ Title: "t" }, labels);
            // As a member it is sent.
            await notes.labelled({ labels });

            // A body of no known type takes the value that stood before it, and the object takes
            // the body where it has a member of the value's name.
            await notes.importDocument("Report", content);
            await notes.importDocument(content, { title: "Report" });
        }

        export function refused(): void {
            // @ts-expect-error the members of a literal are known
            void notes.labelled({ color: "red" });
            // @ts-expect-error one behind another value
            void notes.paged(2, labels);
            // @ts-expect-error a body without a member of the value's name
            void notes.importDocument("Report", { text: "Milk" });
            // @ts-expect-error a body of a known type
            void notes.text("Report", "Milk");
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Calls_By_Position_The_Documentation_Names_Compile_And_Others_Do_Not(bool exact)
        => TypeScriptCheck.AssertTypeChecks(
            [.. With(Unnoticed, RecordedRequests.Generate(InlineBackend.Compile(UnnoticedBackend))), ("recorder.ts", RecordedRequests.Recorder)],
            $$"""{ "exactOptionalPropertyTypes": {{(exact ? "true" : "false")}} }""");

    [TypeScriptFact]
    public void A_Call_By_Position_That_Still_Compiles_Sends_Something_Else()
    {
        var sent = RecordedRequests.Record(RecordedRequests.Generate(InlineBackend.Compile(UnnoticedBackend)), Unnoticed);

        Assert.Equal(
            [
                "/api/notes/long?length=4 ",
                "/api/notes/long?length=2 ",
                "/api/notes/labelled?labels= ",
                "/api/notes/paged?labels= ",
                "/api/notes/draft?labels= {\"Title\":\"t\"}",
                "/api/notes/labelled?labels%5B0%5D.Key=color&labels%5B0%5D.Value=red ",
                "/api/notes/import?title=Of+the+content \"Report\"",
                "/api/notes/import?title=Report {\"title\":\"Of the content\",\"text\":\"Milk\"}",
            ],
            sent.Select(r => $"{r.Url} {r.Body}"));
    }

    /// <summary>
    /// One object for the call and for <c>url()</c>: it needs the exported type, or a query value
    /// in it. The type of <c>url()</c> has no member of an object with header values alone.
    /// </summary>
    [TypeScriptFact]
    public void The_Object_Of_A_Call_Fits_Url_With_Its_Type_Or_A_Query_Value()
        => TypeScriptCheck.AssertTypeChecks(With("""
            import { createBackendClient, type OrdersCreateParams } from "./client";

            const { create } = createBackendClient({ baseUrl: "" }).rest.orders;
            const typed: OrdersCreateParams = { key: "k" };
            const both = { key: "k", dryRun: true };
            const key = { key: "k" };

            export const calls = () => [create({ Title: "t" }, typed), create({ Title: "t" }, both), create({ Title: "t" }, key)];
            export const urls = [
                create.url(typed),
                create.url(both),
                // @ts-expect-error nothing url() takes is in it
                create.url(key),
            ];
            """));

    /// <summary>
    /// The names of the types step aside as those of the Variables types do (ADR 0041): a schema
    /// type of the name is imported under an alias, and the later of two operations gets a <c>_</c>.
    /// </summary>
    [TypeScriptFact]
    public void A_Type_Keeps_Clear_Of_A_Schema_Type_And_Of_Another_Operation_s()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile("""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            public sealed record LampListParams(string Color);
            public sealed record Omit(string Color);

            [ApiController, Route("lamp")]
            public sealed class LampController : ControllerBase
            {
                [HttpPost("list")] public LampListParams List(LampListParams body, [FromQuery] int page = 1, [FromHeader] string? tenant = null) => body;
                [HttpGet("set-price")] public int SetPrice(int price) => price;
                [HttpGet("omit")] public Omit Get() => new("");
            }

            [ApiController, Route("lamp-set")]
            public sealed class LampSetController : ControllerBase
            {
                [HttpGet] public int Price(int amount) => amount;
            }
            """));
        var client = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("LampListParams as $LampListParams", client, StringComparison.Ordinal);
        Assert.Contains("list(body: $LampListParams, params?: LampListParams, options?: RequestOptions): Promise<ApiResponse<200, $LampListParams> | UnexpectedResponse>;", client, StringComparison.Ordinal);
        Assert.Contains("setPrice(params: LampSetPriceParams, options?: RequestOptions)", client, StringComparison.Ordinal);
        Assert.Contains("price(params: LampSetPriceParams_, options?: RequestOptions)", client, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(With("""
            import { createBackendClient, type LampListParams, type LampSetPriceParams, type LampSetPriceParams_ } from "./client";
            import type { LampListParams as LampListBody } from "./schema";

            const { lamp, lampSet } = createBackendClient({ baseUrl: "" }).rest;
            const body: LampListBody = { Color: "red" };
            const params: LampListParams = { page: 2, tenant: "a" };
            const price: LampSetPriceParams = { price: 1 };
            const amount: LampSetPriceParams_ = { amount: 1 };
            export const calls = () => [lamp.list(body, params), lamp.list.url(params), lamp.setPrice(price), lampSet.price(amount)];
            """, files));
    }

    [Fact]
    public void The_Output_Is_The_Same_Every_Time_With_Lf_Line_Endings()
    {
        var again = RecordedRequests.Generate(InlineBackend.Compile(ParamsObjectRequestTests.Backend));

        Assert.Equal(ParamsObjectRequestTests.Files.Value.Select(f => (f.RelativePath, f.Contents)), again.Select(f => (f.RelativePath, f.Contents)));
        Assert.All(again, f => Assert.DoesNotContain("\r", f.Contents, StringComparison.Ordinal));
    }
}
