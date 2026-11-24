using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #227, ADR 0028: the generated TypeScript client requests the route attribute routing makes of
/// an action's <c>[Route]</c> and HTTP method attributes, the first of several. The backend is
/// <see cref="InlineBackends.ActionRoutes"/>; what the framework does with it is pinned by the
/// test of the same name in the .NET generator's tests.
/// </summary>
public sealed class ActionRouteRoundTripTests
{
    private const string Script = """
        import { createRoutesClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const routes = createRoutesClient(adapter);
            await routes.first();
            await routes.second();
            await routes.item(5);
            await routes.absolute();
            await routes.tilde();
            await routes.twice();
            await routes.both();
            await routes.templated();
            await routes.verbs();
            await routes.split();
            await routes.accept();
            await routes.accepted();
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Requests_The_Actions_First_Route()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.ActionRoutes));
        var requests = RecordedRequests.Record(files, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ActionRoutes);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/r/first → 200 [\"First\"]",
                "GET /api/r/second → 200 [\"Second\"]",
                "GET /api/r/item/5 → 200 [\"Item 5\"]",
                "GET /abs → 200 [\"Absolute\"]",
                "GET /tilde → 200 [\"Tilde\"]",
                "POST /api/r/one → 200 [\"Twice\"]",
                "GET /api/r/a → 200 [\"Both\"]",
                "GET /api/r/tpl → 200 [\"Templated\"]",
                "GET /api/r/verbs → 200 [\"Verbs\"]",
                "GET /api/r/g → 200 [\"Split\"]",
                "PUT /api/r/accept → 200 [\"Accept\"]",
                "DELETE /api/r/accepted → 200 [\"Accepted\"]",
            ],
            answers);

        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;
        Assert.DoesNotContain("noVerb(", client);
        Assert.DoesNotContain("bare(", client);
    }
}
