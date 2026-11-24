using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #47: the generated TypeScript client has the actions a controller inherits, under the route
/// the framework serves them at. The backend is <see cref="InlineBackends.Inheritance"/>; what
/// ASP.NET Core does with it is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class ControllerInheritanceRoundTripTests
{
    private const string Script = """
        import { createItemsClient, createLeafClient, createOwnClient, createPlainClient, createTwoClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const plain = createPlainClient(adapter);
            await plain.ping();
            await plain.virt();
            await plain.abs();
            await plain.re();

            const own = createOwnClient(adapter);
            await own.ping();
            await own.virt();
            await own.abs();

            await createTwoClient(adapter).ping();
            await createLeafClient(adapter).ping();
            await createLeafClient(adapter).abs();
            await createItemsClient(adapter).get(3);
            await createItemsClient(adapter).create({ Id: 7 });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reaches_Every_Inherited_Action()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Inheritance));
        var requests = RecordedRequests.Record(files, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Inheritance);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/base/ping → 200 [\"PlainController.Ping\"]",
                "GET /api/base/virt → 200 [\"Plain.Virt\"]",
                "GET /api/base/abs → 200 [\"Plain.Abs\"]",
                "GET /api/base/re2 → 200 [\"Plain.Re\"]",
                "GET /api/own/ping → 200 [\"OwnController.Ping\"]",
                "GET /api/own/virt → 200 [\"Base.Virt\"]",
                "GET /api/own/abs → 200 [\"Own.Abs\"]",
                "GET /api/two/ping → 200 [\"TwoController.Ping\"]",
                "GET /api/mid/ping → 200 [\"LeafController.Ping\"]",
                "GET /api/mid/abs → 200 [\"Leaf.Abs\"]",
                "GET /api/items/3 → 200 [\"ItemsController.Get<Item> 3\"]",
                "POST /api/items → 200 [\"ItemsController.Create Item { Id = 7 }\"]",
            ],
            answers);
    }

    [Fact]
    public void A_Generic_Base_Class_Has_No_Client_Of_Its_Own()
    {
        var client = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Inheritance)).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("CrudClient", client);
        Assert.DoesNotContain("BaseClient", client);
        Assert.DoesNotContain("MidClient", client);
    }
}
