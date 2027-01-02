using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #266: controllers mapped by a helper on a route group from a dictionary, with no authorization in
/// sight (<see cref="InlineBackends.GroupHelper"/>). The server answers without a token, so the
/// operation is anonymous, has no 401 arm, and returns its body, whether the helper is called or not.
/// </summary>
public sealed class UnfollowableGroupRoundTripTests
{
    private const string Script = """
        import { createPlainClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            console.log("RESULT " + JSON.stringify(await ok(createPlainClient(adapter).get())));
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData("")]
    [InlineData("Routes.MapApi(app.MapGroup(\"api\"));")]
    public async Task The_Operation_Is_Anonymous_As_The_Server_Answers_It(string map)
    {
        var source = InlineBackends.GroupHelper(map);
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));
        await using var backend = await InlineBackend.HostAsync(source);
        var client = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("const operation$plain$get = Object.freeze({ controller: \"plain\", action: \"get\", anonymous: true });", client, StringComparison.Ordinal);
        Assert.Contains("get(options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client, StringComparison.Ordinal);
        var results = await ReplayedResponses.RoundTripAsync(files, Script, backend.Http);
        Assert.Equal(["""["plain"]"""], results.Select(r => r.GetRawText()));
    }
}
