using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #173: a hub method's or an event's parameter named like a word TypeScript reserves
/// (<c>delete</c>, <c>function</c>, <c>class</c>, <c>arguments</c>) or like a name the generated
/// hub client declares itself (<c>connection</c>, <c>handler</c>) gets a trailing underscore.
/// SignalR passes arguments by position, so a caller passes the same arguments. What SignalR
/// does is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class HubParameterNameRoundTripTests
{
    [Fact]
    public void A_Parameter_That_Cannot_Be_Written_As_It_Is_Gets_A_Trailing_Underscore()
    {
        var hub = RecordedRequests.Generate(InlineBackend.Compile(HubBackends.ParameterNames)).Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    send(event: string, class_: string, default_: string): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("    remove(delete_: string, function_: string, connection_: string, arguments_: string): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<string>(\"Remove\", delete_, function_, connection_, arguments_);", hub, StringComparison.Ordinal);
        Assert.Contains("    onRemoved(handler: (delete_: string, function_: string, handler_: string, class_: string, wrapped: string) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("=> handler(delete_, function_, handler_, class_, wrapped);", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Calls_And_Receives_Whatever_The_Parameters_Are_Called()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.ParameterNames,
            """import { createOddHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/odd");
            const hub = createOddHubClient(connection);
            const removed = new Promise<string>(resolve => hub.onRemoved((a, b, c, d, e) => resolve([a, b, c, d, e].join(" "))));
            await connection.start();
            print(await hub.send("e", "c", "d"));
            print(await hub.remove("d", "f", "c", "a"));
            print(await hub.find("1", "2", "3", "4"));
            await hub.emit();
            print(await removed);
            """);

        Assert.Equal(["e c d", "d f c a", "1 2 3 4", "d f h c w"], lines);
    }
}
