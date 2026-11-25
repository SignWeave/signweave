using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #252: a hub method's parameter that SignalR takes from the container (a registered service,
/// a keyed one, one with <c>[FromServices]</c>) is no parameter of the TypeScript hub client's
/// method. The backend is <see cref="HubBackends.InjectedServices"/>; what SignalR injects is
/// pinned by <c>HubServiceParameterTests</c> in the .NET generator's tests.
/// </summary>
public sealed class HubServiceParameterRoundTripTests
{
    [Fact]
    public void A_Service_Is_No_Parameter()
    {
        var hub = RecordedRequests.Generate(InlineBackend.Compile(HubBackends.InjectedServices())).Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    run(a: string): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("    count(a: string): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("    byKey(a: string): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("clock", hub, StringComparison.Ordinal);
        // An interface nothing registers is an argument, for which the caller can pass null.
        Assert.Contains("    stray(a: string, stray: unknown): Promise<string>;", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Calls_The_Methods_With_The_Arguments_The_Caller_Passes()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.InjectedServices(),
            """import { createToolsHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/tools");
            const hub = createToolsHubClient(connection);
            await connection.start();
            print(await hub.run("x"));
            print(await hub.count("x"));
            print(await hub.byKey("x"));
            print(await hub.marked("x"));
            print(await hub.stray("x", null));
            """);

        Assert.Equal(["x now", "x 1", "x keyed", "x now", "x"], lines);
    }
}
