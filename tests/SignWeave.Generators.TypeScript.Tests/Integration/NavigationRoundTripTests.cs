using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #335: a redirect, a challenge or a sign-in keeps its method, and the call still works. Against a
/// backend with the cookie scheme that listens on a local port, through the shipped fetch adapter in
/// Node, which follows redirects as fetch does by default (and keeps no cookies, as a browser would).
/// </summary>
public sealed class NavigationRoundTripTests
{
    [TypeScriptFact]
    public async Task The_Calls_Work_And_A_Followed_Redirect_Arrives_As_What_The_Target_Answers()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(NavigationBackends.Lobby));
        await using var backend = await InlineBackend.HostAsync(NavigationBackends.Lobby, listen: true);
        var script = $$"""
            import { createFrontClient, createLobbyClient } from "./rest-client";
            import { createHttpAdapter } from "./runtime/http-client";

            const adapter = createHttpAdapter({ baseUrl: "{{backend.BaseUrl}}" });
            const lobby = createLobbyClient(adapter);
            const front = createFrontClient(adapter);

            function print(result: object): void {
                const value = result as { status: number; unexpected?: boolean; body?: unknown };
                console.log(JSON.stringify({ status: value.status, unexpected: value.unexpected === true, body: value.body ?? null }));
            }

            async function main(): Promise<void> {
                // A sign-in without a redirect URI: its 200 is the success.
                print(await lobby.enter({ name: "ann" }));
                // A sign-in that redirects to who: fetch follows without the cookie (Node keeps none), so who's 401
                // arrives, which the sign-in does not declare.
                print(await lobby.enterAndSee({ name: "bea" }));
                // A redirect to landing: its answer arrives, untyped.
                print(await lobby.onward());
                // A challenge on an API endpoint: 401, which no arm declares.
                print(await lobby.handoff());
                // A challenge without [ApiController] redirects to a login page the backend has not: its 404.
                print(await front.handoff());
                console.log(front.handoff.url());
            }

            void main();
            """;

        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """{"status":200,"unexpected":false,"body":null}""",
                """{"status":401,"unexpected":true,"body":""}""",
                """{"status":200,"unexpected":false,"body":{"id":2,"name":"lit"}}""",
                """{"status":401,"unexpected":true,"body":""}""",
                """{"status":404,"unexpected":false,"body":null}""",
                backend.BaseUrl + "/front/handoff",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
