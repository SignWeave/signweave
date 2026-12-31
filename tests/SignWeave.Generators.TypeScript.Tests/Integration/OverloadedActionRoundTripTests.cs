using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #58, ADR 0028: the generated TypeScript client has one method per overloaded action that
/// ASP.NET Core can route, and compiles: two members of one name were TS2300. The backend is
/// <see cref="InlineBackends.Overloads"/>; what the framework does with it is pinned by the test
/// of the same name in the .NET generator's tests.
/// </summary>
public sealed class OverloadedActionRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Overloads)));

    private const string Script = """
        import { createItemsClient, createOrdersClient, createPlainClient, createSearchClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const items = createItemsClient(adapter);
            await items.get();
            await items.getById(5);
            await items.newest({ newest: true });
            await items.updatePut(5, { Id: 1 });
            await items.updatePatch(5, { Id: 1 }, { dryRun: true });

            const search = createSearchClient(adapter);
            await search.queryFast({ q: "x" });
            await search.querySlow({ q: "x" });
            await search.find1("abc");
            await search.find2(5);
            await search.loadAsync();
            await search.loadByIdAsync(5);
            await items.typed({ Id: 1 });
            await items.mixed({ Id: 1 });

            const plain = createPlainClient(adapter);
            await plain.hide();
            await plain.hide2();

            const orders = createOrdersClient(adapter);
            await orders.find();
            await orders.findById(5);
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reaches_Each_Overload()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Overloads);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/items → 200 [\"Get()\"]",
                "GET /api/items/5 → 200 [\"Get(5)\"]",
                "GET /api/items/newest?newest=true → 200 [\"Get(newest: True)\"]",
                "PUT /api/items/5 → 200 [\"Update(put 5, 1)\"]",
                "PATCH /api/items/5?dryRun=true → 200 [\"Update(patch 5, 1, True)\"]",
                "GET /api/search/fast?q=x → 200 [\"Query(fast x)\"]",
                "GET /api/search/slow?q=x → 200 [\"Query(slow x)\"]",
                "GET /api/search/find/abc → 200 [\"Find(alpha abc)\"]",
                "GET /api/search/find/5 → 200 [\"Find(int 5)\"]",
                "GET /api/search/load → 200 [\"LoadAsync()\"]",
                "GET /api/search/load/5 → 200 [\"LoadAsync(5)\"]",
                "POST /api/items/typed → 200 [\"Typed(json 1)\"]",
                "POST /api/items/mixed → 200 [\"Mixed(any 1)\"]",
                "GET /api/base/hide → 200 [\"Base.Hide\"]",
                "GET /api/base/hide2 → 200 [\"Plain.Hide\"]",
                "GET /api/orders → 200 [\"Find()\"]",
                "GET /api/orders/5 → 200 [\"Find(5)\"]",
            ],
            answers);
    }

    [Fact]
    public void The_Overloads_The_Framework_Cannot_Tell_Apart_Have_No_Method()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("same(", client);
        Assert.DoesNotContain("by(", client);
    }
}
