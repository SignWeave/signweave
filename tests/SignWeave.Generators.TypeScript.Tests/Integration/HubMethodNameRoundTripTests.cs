using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #174: the generated TypeScript hub client invokes and subscribes under the name SignalR
/// knows a method and an event by (<c>[HubMethodName]</c>), and keeps the method's own name.
/// What SignalR does is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class HubMethodNameRoundTripTests
{
    [Fact]
    public void The_Client_Methods_Have_Their_Own_Names_And_Call_The_Names_SignalR_Uses()
    {
        var hub = RecordedRequests.Generate(InlineBackend.Compile(HubBackends.MethodNames)).Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    counter(): Promise<number>;", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<number>(\"ticks\");", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<string>(\"LoadAsync\");", hub, StringComparison.Ordinal);
        Assert.Contains("    fetch(): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<string>(\"wire\");", hub, StringComparison.Ordinal);
        Assert.Contains("    onTicked(handler: (n: number) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("connection.on(\"tock\", wrapped);", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Invokes_And_Subscribes_Under_The_Names_SignalR_Uses()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.MethodNames,
            """import { createFeedHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/feed");
            const hub = createFeedHubClient(connection);
            const ticked = new Promise<number>(resolve => hub.onTicked(resolve));
            await connection.start();
            print("counter", await hub.counter());
            print("loadAsync", await hub.loadAsync());
            print("fetch", await hub.fetch());
            await hub.emit(4);
            print("ticked", await ticked);
            """);

        Assert.Equal(["counter 7", "loadAsync load", "fetch original", "ticked 4"], lines);
    }
}
