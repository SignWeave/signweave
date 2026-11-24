using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #57, ADR 0001: the generated TypeScript client requests the paths ASP.NET Core serves for
/// templates with the route tokens <c>[controller]</c>, <c>[action]</c> and <c>[area]</c>. The
/// backend is <see cref="InlineBackends.RouteTokens"/>; what the framework replaces the tokens
/// with is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class RouteTokenRoundTripTests
{
    private const string Script = """
        import { createlowerCONTROLLERClient, createReportsClient, createTagsClient, createUsersClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const reports = createReportsClient(adapter);
            await reports.daily();
            await reports.weekly(5);
            await reports.monthlyAsync();
            await reports.annual();
            await reports.named();
            await reports.absolute();

            const users = createUsersClient(adapter);
            await users.list();
            await users.details(7);
            await users.lit();
            await users.over();

            const tags = createTagsClient(adapter);
            await tags.all();
            await tags.re("abc");

            await createlowerCONTROLLERClient(adapter).all();
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Requests_The_Path_The_Framework_Serves()
    {
        var requests = RecordedRequests.Record(RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.RouteTokens)), Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteTokens);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/Reports/Daily → 200 [\"Daily\"]",
                "GET /api/Reports/Weekly/5 → 200 [\"Weekly 5\"]",
                "GET /api/Reports/Monthly → 200 [\"MonthlyAsync\"]",
                "GET /api/Reports/yearly → 200 [\"Annual\"]",
                "GET /api/Reports/NamedAsync → 200 [\"Named\"]",
                "GET /abs/Reports/Absolute → 200 [\"Absolute\"]",
                "GET /admin/Users → 200 [\"List\"]",
                "GET /admin/Users/Details/7 → 200 [\"Details 7\"]",
                "GET /admin/Users/[x]/Lit → 200 [\"Lit\"]",
                "GET /other/Users/over → 200 [\"Over\"]",
                "GET /base/Tags → 200 [\"All\"]",
                "GET /base/Tags/re/abc → 200 [\"Re abc\"]",
                "GET /api/lower → 200 [\"lower\"]",
            ],
            answers);
    }

    [Fact]
    public void No_Token_Is_Left_In_A_Path()
    {
        var client = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.RouteTokens)).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("[action]", client, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[area]", client, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[controller]", client, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path: `/api/Reports/Weekly/${pathSegment(\"id\", id)}`,", client);
    }
}
