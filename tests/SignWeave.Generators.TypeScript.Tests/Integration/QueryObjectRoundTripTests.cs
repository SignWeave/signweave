using Microsoft.AspNetCore.TestHost;
using QueryObjectEcho;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #29, ADR 0031: an object the generated TypeScript client is given for a <c>[FromQuery]</c>
/// parameter arrives at a real ASP.NET Core action as it was passed, and the client sends
/// exactly the request <see cref="QueryObjectCases"/> lists, which the .NET client is held to
/// as well. The backend writes properties in camelCase and enums in snake_case, so what the
/// caller holds is never what the query has to say.
/// </summary>
public sealed class QueryObjectRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate("QueryObjectEcho.cs"));

    // One call per case of QueryObjectCases, in its order.
    private const string Script = """
        import { createPlainSourcesClient, createQueryClient, createSourcesClient } from "./rest-client";
        import { adapter } from "./recorder";

        const query = createQueryClient(adapter);
        const sources = createSourcesClient(adapter);
        const plain = createPlainSourcesClient(adapter);

        async function main(): Promise<void> {
            // values
            await query.items({
                text: "a b&c", page: 2, size: 10, order: "descending", owner: "3f2504e0-4f89-11d3-9a0c-0305e82c3301", minPrice: 1234.5,
                since: "2026-10-10T12:30:15.1234567Z", day: "2026-10-10", created: "2026-01-02T03:04:05.0000000+00:00",
            });
            // nothing but what is never null
            await query.items({ page: 1, order: "ascending" });
            // an enum whose wire name is not its member name
            await query.items({ page: 1, order: "as-is", orders: ["descending", "as-is"] });
            // collections of values
            await query.items({ page: 1, order: "ascending", tags: ["x", "y z"], marks: ["m"] });
            // nested objects
            await query.items({ page: 1, order: "ascending", sort: { field: "name", order: "descending" }, fixed: { field: "f" } });
            // explicit names
            await query.items({ page: 1, order: "ascending", search: "s", maxPrice: 9.5, reference: "r" });
            // a dictionary, which is sent (#290); a member that is not sent (a collection of objects) and what model binding never reads (computed, internal) is no member at all (ADR 0033, #294)
            await query.items({ page: 1, order: "ascending", labels: { k: "v" } });
            // an optional object that is not passed
            await query.optional();
            // an optional object
            await query.optional({ page: 3, size: null });
            // a parameter with an explicit name
            await query.named({ page: 2, size: 5 });
            // two objects with the same keys
            await query.two({ page: 1 }, { page: 2, size: 5 });
            // two objects with the same keys, the first one empty
            await query.two({}, { page: 2 });
            // an object and a plain parameter with the same key
            await query.mixed({ size: 5 }, { page: 2, text: "t" });
            // a member with the parameter's name
            await query.self({ term: "x", limit: 3 });
            // a parameter with the name of another object's member
            await query.crossed({ term: "x" }, { page: 1, order: "ascending", sort: { field: "name" } });
            // a positional record
            await query.range({ start: "2026-01-01", end: "2026-01-31", order: "descending" });
            // inherited members
            await query.derived({ text: "a", page: 2 });
            // next to a path value and a plain query value
            await query.withPath(7, { page: 2 }, { order: "descending" });
            // a positional record with a name on a property
            await query.propertyNamed({ search: "a", page: 2, tag: "x" });
            // a record that is read through its setters
            await query.setterNamed({ search: "a", page: 2 });
            // a byte array; members with another source and the structs are no part of the type (#276, #294)
            await query.places("north", { name: "n", data: "AQID" });
            // a member that is not sent has the key of a plain parameter
            await query.versions({ name: "n" }, { version: "1.2" });
            // a plain parameter with an explicit name next to an object
            await query.plainNamed({ text: "a" }, { text: "b" });
            // explicit names on a path parameter and on plain parameters
            await query.lines(5, { term: "a", count: 2, tags: ["x", "y"], trace: "t9" });

            // api: the explicit name is a placeholder, the own name is not
            await sources.a({ orderId: 7 });
            // api: the own name is a placeholder, the explicit name is not
            await sources.b(7);
            // api: a route value under an explicit name
            await sources.c(7);
            // api: a query value under the name of a placeholder
            await sources.d({ orderId: 7 });
            // api: two parameters read one query key
            await sources.f({ p: 3 });
            // api: two parameters read one route value
            await sources.g(9);
            // api: a key that is no identifier
            await sources.h({ value: "v" });
            // plain: the explicit name is a placeholder, the own name is not
            await plain.a(7);
            // plain: the own name is a placeholder, the explicit name is not
            await plain.b({ id: 7 });
            // plain: a route value under an explicit name
            await plain.c(7);
            // plain: a query value under the name of a placeholder
            await plain.d({ orderId: 7 });
            // plain: no attribute at all
            await plain.e(9, { size: 3 });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Query_Object_Arrives_As_It_Was_Passed()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var app = await RecordedRequests.HostAsync(Startup.Configure);
        var http = app.GetTestClient();

        // The shipped adapter writes a space in the query as "+", the cases as "%20": the same value.
        Assert.Equal(
            QueryObjectCases.All.Select(c => c.Label + ": GET " + c.Url),
            QueryObjectCases.All.Zip(requests, (c, r) => c.Label + ": " + r.Method + " " + r.Url.Replace("+", "%20")));
        Assert.Equal(QueryObjectCases.All.Count, requests.Count);
        foreach (var (expected, request) in QueryObjectCases.All.Zip(requests))
            Assert.Equal(expected.Echo, await request.SendAsync(http));
    }

    [TypeScriptFact]
    public void A_Query_Object_That_Is_Null_At_Run_Time_Sends_No_Key()
    {
        // The signature does not admit null, but nothing keeps a JavaScript caller from passing it.
        const string NullScript = """
            import { createQueryClient } from "./rest-client";
            import { adapter } from "./recorder";
            import type { ItemFilter } from "./schema";

            void createQueryClient(adapter).items(null as unknown as ItemFilter);
            """;

        var request = Assert.Single(RecordedRequests.Record(Files.Value, NullScript));

        Assert.Equal("/query/items", request.Url);
    }

    [TypeScriptFact]
    public void A_Struct_As_The_Object_Itself_Sends_No_Key()
    {
        // Model binding cannot bind it, whatever is sent: the action fails either way.
        const string PointScript = """
            import { createQueryClient } from "./rest-client";
            import { adapter } from "./recorder";

            void createQueryClient(adapter).atPoint({ x: 1, y: 2 });
            """;

        var request = Assert.Single(RecordedRequests.Record(Files.Value, PointScript));

        Assert.Equal("/query/point", request.Url);
    }

    [Fact]
    public void A_Byte_Array_Is_Sent_As_The_Base64_Text_The_Caller_Holds()
    {
        // #171: TypeScript has a byte[] as its Base64 text, which is the one value model binding
        // reads. It is written as it is, where a number[] used to be converted.
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("Data: place?.data == null ? undefined : String(place.data),", client);
        Assert.DoesNotContain("__base64", client);
    }

    [Fact]
    public void The_Object_Is_One_Parameter_And_Each_Member_One_Entry_Of_The_Query()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents.Replace("\r\n", "\n");

        Assert.Contains("items(filter: ItemFilter, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client);
        Assert.Contains("optional(paging?: Paging | null, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client);
        Assert.Contains("mixed(paging: Paging, params?: QueryMixedParams, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client);

        // The key is what model binding reads; the member is read by its name in the TypeScript type.
        Assert.Contains("            Text: filter?.text == null ? undefined : String(filter.text),", client);
        Assert.Contains("            Order: filter?.order == null ? undefined : __SortOrderMemberNames.get(filter.order) ?? String(filter.order),", client);
        Assert.Contains("            CreatedAfter: filter?.created == null ? undefined : String(filter.created),", client);
        Assert.Contains("            q: filter?.search == null ? undefined : String(filter.search),", client);
        Assert.Contains("            \"max-price\": filter?.maxPrice == null ? undefined : String(filter.maxPrice),", client);
        // A collection is one value per element, a nested object one entry per member.
        Assert.Contains("            Tags: filter?.tags == null ? undefined : filter.tags.map((v) => String(v)),", client);
        Assert.Contains("            Orders: filter?.orders == null ? undefined : filter.orders.map((v) => __SortOrderMemberNames.get(v) ?? String(v)),", client);
        Assert.Contains("            \"Sort.Field\": filter?.sort?.field == null ? undefined : String(filter.sort.field),", client);
        // The prefix, where the parameter needs one.
        Assert.Contains("            \"f.Page\": paging?.page == null ? undefined : String(paging.page),", client);
        Assert.Contains("            \"paging.Size\": paging?.size == null ? undefined : String(paging.size),", client);
        Assert.Contains("            page: params?.page == null ? undefined : String(params.page),", client);

        // A member that is not sent is not read.
        Assert.DoesNotContain("filter?.computed", client);
        Assert.DoesNotContain("filter?.internal", client);
        Assert.DoesNotContain("filter?.secret", client);
        Assert.DoesNotContain("filter?.sorts", client);
        // A dictionary of values is sent, as numbered pairs (#290).
        Assert.Contains("...entries$(\"Labels\", filter?.labels, \"skip\", (k) => k, (v) => v == null ? \"\" : String(v)),", client);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)));
}
