using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #474: the promise of a hub method says where the server's result can be null
/// (<see cref="HubBackends.NullableResults"/>). The script reads the results as the types
/// have them, so it compiles only with the <c>null</c> in them.
/// </summary>
public sealed class HubNullableResultRoundTripTests
{
    [Fact]
    public void The_Types_Say_Which_Results_Can_Be_Null()
    {
        var hub = RecordedRequests.Generate(InlineBackend.Compile(HubBackends.NullableResults)).Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    latest(none: boolean): Promise<Note | null>;", hub, StringComparison.Ordinal);
        Assert.Contains("    title(none: boolean): Promise<string | null>;", hub, StringComparison.Ordinal);
        Assert.Contains("    count(none: boolean): Promise<number | null>;", hub, StringComparison.Ordinal);
        Assert.Contains("    direct(none: boolean): Promise<number | null>;", hub, StringComparison.Ordinal);
        Assert.Contains("    notes(none: boolean): Promise<(Note | null)[] | null>;", hub, StringComparison.Ordinal);
        Assert.Contains("    always(): Promise<Note>;", hub, StringComparison.Ordinal);
        Assert.Contains("    number(): Promise<number>;", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<number | null>(\"Count\", none);", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Returns_The_Null()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.NullableResults,
            """import { createDeskHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/desk");
            const hub = createDeskHubClient(connection);
            await connection.start();
            const none: null[] = [];
            for (const result of [await hub.latest(true), await hub.title(true), await hub.count(true), await hub.direct(true), await hub.notes(true)])
                if (result === null) none.push(result);
            print(String(none.length));
            print((await hub.latest(false))?.text ?? "none");
            print(String(await hub.count(false) ?? "none"));
            print((await hub.always()).text);
            """);

        Assert.Equal(["5", "n", "3", "a"], lines);
    }
}
