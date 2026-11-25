using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #69: the generated TypeScript hub client calls the methods a hub has from its base classes
/// and receives the events of the interfaces its receiver interface extends. What SignalR does
/// is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class HubInheritanceRoundTripTests
{
    [TypeScriptFact]
    public async Task The_Client_Calls_Inherited_Methods_And_Receives_Inherited_Events()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.Inheritance,
            """import { createDerivedHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/derived");
            const hub = createDerivedHubClient(connection);
            const notice = new Promise<string>(resolve => hub.onNotice(resolve));
            const tick = new Promise<number>(resolve => hub.onTick(resolve));
            await connection.start();
            print(await hub.join("g"));
            print(await hub.greet());
            print(await hub.shape());
            print(await hub.withName());
            print(await hub.ping());
            await hub.announce("hello");
            await hub.count(5);
            print("notice", await notice);
            print("tick", await tick);
            """);

        Assert.Equal(["join g", "derived greet", "derived shape", "named", "1", "notice hello", "tick 5"], lines);
    }
}
